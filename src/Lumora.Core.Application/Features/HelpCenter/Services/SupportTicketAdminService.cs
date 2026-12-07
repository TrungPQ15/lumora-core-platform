using System.Text.Json;
using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.HelpCenter.Contracts;
using Lumora.Core.Application.Features.HelpCenter.Errors;
using Lumora.Core.Application.Features.HelpCenter.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.HelpCenter.Services;

public sealed class SupportTicketAdminService(
    ISupportTicketRepository repository, INotificationRepository notifications, HelpCenterAccess access,
    ISupportDirectory directory, ISupportNotifier notifier,
    IAdminActionAuditor auditor, IValidator<SupportTicketMessageRequest> messageValidator,
    IValidator<SupportTicketListQuery> listValidator, TimeProvider timeProvider) : ISupportTicketAdminService
{
    public const string NotificationTitle = "Support replied to your request";

    public async Task<Result<SupportTicketListResponse>> ListAsync(SupportTicketListQuery query,
        CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketListResponse>.Failure(HelpCenterErrors.AccessDenied);
        var tenantId = caller.TenantId;
        var validation = await listValidator.ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
            return Result<SupportTicketListResponse>.Failure(HelpCenterAccess.Invalid(validation));
        var myDepartment = await directory.DepartmentOfAsync(tenantId, caller.UserId, cancellationToken);
        SupportOwnerFilter? owner = query.Owner switch
        {
            "mine" => new(false, caller.UserId, myDepartment),
            "unassigned" => new(true),
            _ => null
        };
        var (items, total) = await repository.ListAsync(tenantId, null, query.Status, query.Page, query.PageSize,
            cancellationToken, owner);
        var counts = await repository.CountByStatusAsync(tenantId, cancellationToken);
        var (mine, unassigned) = await repository.CountOpenByOwnerAsync(tenantId, caller.UserId, myDepartment, cancellationToken);
        return Result<SupportTicketListResponse>.Success(new(
            items.Select(ticket => SupportTicketMapper.Summary(ticket, true)).ToList(), query.Page, query.PageSize,
            total, Enum.GetValues<SupportTicketStatus>().ToDictionary(status => status,
                status => counts.GetValueOrDefault(status)), new SupportAttentionResponse(mine, unassigned)));
    }

    public async Task<Result<SupportAttentionResponse>> AttentionAsync(CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportAttentionResponse>.Failure(HelpCenterErrors.AccessDenied);
        var department = await directory.DepartmentOfAsync(caller.TenantId, caller.UserId, cancellationToken);
        var (mine, unassigned) = await repository.CountOpenByOwnerAsync(caller.TenantId, caller.UserId, department, cancellationToken);
        return Result<SupportAttentionResponse>.Success(new(mine, unassigned));
    }

    public async Task<Result<SupportAssigneesResponse>> AssigneesAsync(CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportAssigneesResponse>.Failure(HelpCenterErrors.AccessDenied);
        var people = await directory.ListWithPermissionAsync(caller.TenantId, Domain.Constants.Permissions.HelpCenter.Manage, cancellationToken);
        var departments = await directory.ListDepartmentsAsync(caller.TenantId, cancellationToken);
        return Result<SupportAssigneesResponse>.Success(new(
            people.Select(person => new SupportPersonResponse(person.UserId, person.FullName ?? person.Email, person.Email,
                Branding.BrandingImages.UserAvatarUrl(person.UserId, person.AvatarBlobName))).ToList(),
            departments.Select(department => new SupportDepartmentResponse(department.Id, department.Name)).ToList()));
    }

    public async Task<Result<SupportTicketResponse>> AssignAsync(Guid ticketId, AssignSupportTicketRequest request,
        CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        if (await ValidateOwnerAsync(tenantId, request.UserId, request.DepartmentId, cancellationToken) is { } invalid)
            return Result<SupportTicketResponse>.Failure(invalid);
        var ticket = await repository.GetAsync(tenantId, ticketId, cancellationToken);
        if (ticket is null) return Result<SupportTicketResponse>.Failure(HelpCenterErrors.TicketNotFound);
        if (ticket.AssigneeUserId == request.UserId && ticket.AssigneeDepartmentId == request.DepartmentId)
            return Result<SupportTicketResponse>.Success(SupportTicketMapper.Detail(ticket, userId, true));

        var now = timeProvider.GetUtcNow();
        ticket.AssigneeUserId = request.UserId;
        ticket.AssigneeDepartmentId = request.DepartmentId;
        ticket.AssignedAt = request.UserId is null && request.DepartmentId is null ? null : now;
        ticket.AssignedByUserId = userId;
        ticket.UpdatedAt = now;
        await repository.SaveChangesAsync(cancellationToken);
        await auditor.RecordAsync(AuditActions.SupportTicketAssigned, AuditEntityTypes.SupportTicket, ticket.Id,
            new { userId = request.UserId, departmentId = request.DepartmentId }, cancellationToken);
        var reloaded = await repository.GetAsync(tenantId, ticket.Id, cancellationToken) ?? ticket;
        await notifier.AssignedAsync(reloaded, userId, cancellationToken);
        return Result<SupportTicketResponse>.Success(SupportTicketMapper.Detail(reloaded, userId, true));
    }

    public async Task<Result<SupportRoutingResponse>> GetRoutingAsync(CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportRoutingResponse>.Failure(HelpCenterErrors.AccessDenied);
        var rules = await directory.ListRulesAsync(caller.TenantId, cancellationToken);
        return Result<SupportRoutingResponse>.Success(new(
            rules.Select(rule => new SupportRoutingRuleDto(rule.Category, rule.AssigneeUserId, rule.AssigneeDepartmentId)).ToList()));
    }

    public async Task<Result<SupportRoutingResponse>> UpdateRoutingAsync(UpdateSupportRoutingRequest request,
        CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportRoutingResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        var rules = request.Rules ?? [];
        if (rules.Select(rule => rule.Category).Distinct().Count() != rules.Count)
            return Result<SupportRoutingResponse>.Failure(HelpCenterErrors.Invalid("SUPPORT_ROUTING_DUPLICATE_TOPIC", "Each topic can have one rule."));
        foreach (var rule in rules)
        {
            if (!Enum.IsDefined(rule.Category)) return Result<SupportRoutingResponse>.Failure(HelpCenterErrors.Invalid("SUPPORT_ROUTING_UNKNOWN_TOPIC", "Unknown topic."));
            if (rule.UserId is null && rule.DepartmentId is null)
                return Result<SupportRoutingResponse>.Failure(HelpCenterErrors.Invalid("SUPPORT_ROUTING_HANDLER_REQUIRED", "A rule needs a person or a department."));
            if (await ValidateOwnerAsync(tenantId, rule.UserId, rule.DepartmentId, cancellationToken) is { } invalid)
                return Result<SupportRoutingResponse>.Failure(invalid);
        }
        var now = timeProvider.GetUtcNow();
        await directory.ReplaceRulesAsync(tenantId, rules.Select(rule => new SupportRoutingRuleEntity
        {
            TenantId = tenantId,
            Category = rule.Category,
            AssigneeUserId = rule.UserId,
            AssigneeDepartmentId = rule.DepartmentId,
            UpdatedAt = now,
            UpdatedByUserId = userId
        }).ToList(), cancellationToken);
        await directory.SaveChangesAsync(cancellationToken);
        await auditor.RecordAsync(AuditActions.SupportRoutingUpdated, AuditEntityTypes.SupportTicket, null,
            new { rules = rules.Count }, cancellationToken);
        return await GetRoutingAsync(cancellationToken);
    }

    // SR-D2: one person who handles support, or one department of the workspace, or nobody.
    private async Task<Common.AppError?> ValidateOwnerAsync(Guid tenantId, Guid? userId, Guid? departmentId, CancellationToken cancellationToken)
    {
        if (userId is not null && departmentId is not null) return HelpCenterErrors.Invalid("SUPPORT_ASSIGN_ONE_HANDLER", "Choose a person or a department, not both.");
        if (userId is Guid person && !(await directory.ListWithPermissionAsync(tenantId, Domain.Constants.Permissions.HelpCenter.Manage, cancellationToken))
                .Any(candidate => candidate.UserId == person))
            return HelpCenterErrors.Invalid("SUPPORT_ASSIGNEE_NOT_HANDLER", "This person does not handle support in this workspace.");
        if (departmentId is Guid department && !(await directory.ListDepartmentsAsync(tenantId, cancellationToken)).Any(candidate => candidate.Id == department))
            return HelpCenterErrors.Invalid("SUPPORT_DEPARTMENT_NOT_FOUND", "This department is not in this workspace.");
        return null;
    }

    public async Task<Result<SupportTicketResponse>> GetAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        return await repository.GetAsync(tenantId, ticketId, cancellationToken) is { } ticket
            ? Result<SupportTicketResponse>.Success(SupportTicketMapper.Detail(ticket, userId, true))
            : Result<SupportTicketResponse>.Failure(HelpCenterErrors.TicketNotFound);
    }

    public async Task<Result<SupportTicketResponse>> ReplyAsync(Guid ticketId, SupportTicketMessageRequest request,
        CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        var validation = await messageValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result<SupportTicketResponse>.Failure(HelpCenterAccess.Invalid(validation));
        var ticket = await repository.GetAsync(tenantId, ticketId, cancellationToken);
        if (ticket is null) return Result<SupportTicketResponse>.Failure(HelpCenterErrors.TicketNotFound);
        if (ticket.Status == SupportTicketStatus.Closed)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.TicketClosed);

        var now = timeProvider.GetUtcNow();
        ticket.Status = SupportTicketStatus.Answered;
        ticket.UpdatedAt = now;
        ticket.LastMessageAt = now;
        await repository.AddMessageAsync(new SupportTicketMessageEntity
        {
            TicketId = ticket.Id,
            AuthorUserId = userId,
            IsFromSupport = true,
            Body = request.Body.Trim(),
            CreatedAt = now
        }, cancellationToken);
        if (ticket.RequesterUserId != userId)
        {
            await notifications.AddAsync(new NotificationEntity
            {
                UserId = ticket.RequesterUserId,
                TenantId = tenantId,
                Type = NotificationType.Support,
                Title = NotificationTitle,
                // The subject is the learner's own text; the reply itself stays in the request.
                Body = ticket.Subject,
                Metadata = JsonSerializer.SerializeToDocument(new { ticketId = ticket.Id }),
                CreatedAt = now.UtcDateTime
            }, cancellationToken);
        }
        await repository.SaveChangesAsync(cancellationToken);
        await auditor.RecordAsync(AuditActions.SupportTicketAnswered, AuditEntityTypes.SupportTicket, ticket.Id,
            null, cancellationToken);
        return await GetAsync(ticket.Id, cancellationToken);
    }

    public async Task<Result<SupportTicketResponse>> CloseAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || await access.ResolveAsync(cancellationToken) is not { } caller)
            return Result<SupportTicketResponse>.Failure(HelpCenterErrors.AccessDenied);
        var (userId, tenantId) = caller;
        var ticket = await repository.GetAsync(tenantId, ticketId, cancellationToken);
        if (ticket is null) return Result<SupportTicketResponse>.Failure(HelpCenterErrors.TicketNotFound);
        if (ticket.Status != SupportTicketStatus.Closed)
        {
            var now = timeProvider.GetUtcNow();
            ticket.Status = SupportTicketStatus.Closed;
            ticket.ClosedAt = now;
            ticket.UpdatedAt = now;
            await repository.SaveChangesAsync(cancellationToken);
            await auditor.RecordAsync(AuditActions.SupportTicketClosed, AuditEntityTypes.SupportTicket, ticket.Id,
                null, cancellationToken);
        }
        return Result<SupportTicketResponse>.Success(SupportTicketMapper.Detail(ticket, userId, true));
    }
}
