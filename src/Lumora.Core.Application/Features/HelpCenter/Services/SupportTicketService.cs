using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.HelpCenter.Contracts;
using Lumora.Core.Application.Features.HelpCenter.Errors;
using Lumora.Core.Application.Features.HelpCenter.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Features.HelpCenter;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.HelpCenter.Services;

public sealed class SupportTicketService(
    ISupportTicketRepository repository, HelpCenterAccess access, ISupportDirectory directory, ISupportNotifier notifier,
    IValidator<CreateSupportTicketRequest> createValidator, IValidator<SupportTicketMessageRequest> messageValidator,
    IValidator<SupportTicketListQuery> listValidator, TimeProvider timeProvider) : ISupportTicketService
{
    public async Task<Result<SupportTicketListResponse>> ListAsync(SupportTicketListQuery query,
        CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketListResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        var validation = await listValidator.ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
            return Result<SupportTicketListResponse>.Failure(HelpCenterAccess.Invalid(validation));
        var (items, total) = await repository.ListAsync(tenantId, userId, query.Status, query.Page, query.PageSize,
            cancellationToken);
        return Result<SupportTicketListResponse>.Success(new(
            items.Select(ticket => SupportTicketMapper.Summary(ticket, false)).ToList(), query.Page, query.PageSize,
            total, null));
    }

    public async Task<Result<SupportTicketResponse>> GetAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        var ticket = await repository.GetAsync(tenantId, ticketId, cancellationToken);
        // Another learner's request is reported as missing rather than forbidden.
        return ticket is null || ticket.RequesterUserId != userId
            ? Result<SupportTicketResponse>.Failure(HelpCenterErrors.TicketNotFound)
            : Result<SupportTicketResponse>.Success(SupportTicketMapper.Detail(ticket, userId, false));
    }

    public async Task<Result<SupportTicketResponse>> CreateAsync(CreateSupportTicketRequest request,
        CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        var validation = await createValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result<SupportTicketResponse>.Failure(HelpCenterAccess.Invalid(validation));
        if (await repository.CountUnclosedAsync(tenantId, userId, cancellationToken) >=
            HelpCenterRules.MaximumOpenTicketsPerUser)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.TooManyOpenTickets);

        var now = timeProvider.GetUtcNow();
        var ticket = new SupportTicketEntity
        {
            TenantId = tenantId,
            RequesterUserId = userId,
            Subject = request.Subject.Trim(),
            Category = request.Category,
            CreatedAt = now,
            UpdatedAt = now,
            LastMessageAt = now
        };
        // SR-D4: the topic's routing rule gives the request its first owner.
        if ((await directory.ListRulesAsync(tenantId, cancellationToken)).FirstOrDefault(rule => rule.Category == ticket.Category) is { } rule)
        {
            ticket.AssigneeUserId = rule.AssigneeUserId;
            ticket.AssigneeDepartmentId = rule.AssigneeDepartmentId;
            ticket.AssignedAt = now;
        }
        await repository.AddAsync(ticket, cancellationToken);
        await repository.AddMessageAsync(new SupportTicketMessageEntity
        {
            TicketId = ticket.Id,
            AuthorUserId = userId,
            Body = request.Body.Trim(),
            CreatedAt = now
        }, cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);
        var created = await repository.GetAsync(tenantId, ticket.Id, cancellationToken);
        if (created is not null) await notifier.RequestCreatedAsync(created, cancellationToken);
        return await GetAsync(ticket.Id, cancellationToken);
    }

    public async Task<Result<SupportTicketResponse>> ReplyAsync(Guid ticketId, SupportTicketMessageRequest request,
        CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        var validation = await messageValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result<SupportTicketResponse>.Failure(HelpCenterAccess.Invalid(validation));
        var ticket = await repository.GetAsync(tenantId, ticketId, cancellationToken);
        if (ticket is null || ticket.RequesterUserId != userId)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.TicketNotFound);

        var now = timeProvider.GetUtcNow();
        // Writing again reopens the request for the support team.
        ticket.Status = SupportTicketStatus.Open;
        ticket.ClosedAt = null;
        ticket.UpdatedAt = now;
        ticket.LastMessageAt = now;
        await repository.AddMessageAsync(new SupportTicketMessageEntity
        {
            TicketId = ticket.Id,
            AuthorUserId = userId,
            Body = request.Body.Trim(),
            CreatedAt = now
        }, cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);
        await notifier.RequesterRepliedAsync(ticket, request.Body.Trim(), cancellationToken);
        return await GetAsync(ticket.Id, cancellationToken);
    }

    public async Task<Result<SupportTicketResponse>> CloseAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        var ticket = await repository.GetAsync(tenantId, ticketId, cancellationToken);
        if (ticket is null || ticket.RequesterUserId != userId)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.TicketNotFound);
        if (ticket.Status != SupportTicketStatus.Closed)
        {
            var now = timeProvider.GetUtcNow();
            ticket.Status = SupportTicketStatus.Closed;
            ticket.ClosedAt = now;
            ticket.UpdatedAt = now;
            await repository.SaveChangesAsync(cancellationToken);
        }
        return Result<SupportTicketResponse>.Success(SupportTicketMapper.Detail(ticket, userId, false));
    }
}
