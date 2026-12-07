using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class EmailTemplateRepository(CoreDbContext context) : IEmailTemplateRepository
{
    private DbSet<EmailTemplateContentEntity> Contents => context.Set<EmailTemplateContentEntity>();
    private DbSet<EmailTemplateVersionEntity> Versions => context.Set<EmailTemplateVersionEntity>();

    public Task<List<EmailTemplateContentEntity>> ListAsync(Guid? tenantId, CancellationToken cancellationToken) =>
        Contents.AsNoTracking().Where(content => content.TenantId == null || content.TenantId == tenantId)
            .ToListAsync(cancellationToken);

    public Task<EmailTemplateContentEntity?> GetAsync(Guid? tenantId, string eventKey, string language,
        CancellationToken cancellationToken) =>
        Contents.AsTracking().SingleOrDefaultAsync(content => content.TenantId == tenantId &&
            content.EventKey == eventKey && content.Language == language, cancellationToken);

    public Task<List<EmailCustomTemplateEntity>> ListCustomAsync(Guid tenantId, CancellationToken cancellationToken) =>
        context.Set<EmailCustomTemplateEntity>().AsNoTracking().Where(template => template.TenantId == tenantId && template.DeletedAt == null)
            .OrderBy(template => template.Name).ToListAsync(cancellationToken);

    public Task<EmailCustomTemplateEntity?> GetCustomAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        context.Set<EmailCustomTemplateEntity>().AsTracking()
            .FirstOrDefaultAsync(template => template.Id == id && template.TenantId == tenantId && template.DeletedAt == null, cancellationToken);

    public async Task AddCustomAsync(EmailCustomTemplateEntity template, CancellationToken cancellationToken) =>
        await context.Set<EmailCustomTemplateEntity>().AddAsync(template, cancellationToken);

    public async Task AddAsync(EmailTemplateContentEntity content, CancellationToken cancellationToken) =>
        await Contents.AddAsync(content, cancellationToken);

    public async Task RemoveAsync(EmailTemplateContentEntity content, CancellationToken cancellationToken)
    {
        Versions.RemoveRange(await Versions.AsTracking().Where(version => version.ContentId == content.Id)
            .ToListAsync(cancellationToken));
        Contents.Remove(content);
    }

    public async Task AddVersionAsync(EmailTemplateVersionEntity version, CancellationToken cancellationToken) =>
        await Versions.AddAsync(version, cancellationToken);

    public async Task<IReadOnlyList<EmailTemplateVersionEntity>> ListVersionsAsync(Guid contentId,
        CancellationToken cancellationToken) =>
        await Versions.AsNoTracking().Where(version => version.ContentId == contentId)
            .OrderByDescending(version => version.Version).ToListAsync(cancellationToken);

    public Task<EmailTemplateVersionEntity?> GetVersionAsync(Guid contentId, int version, CancellationToken cancellationToken) =>
        Versions.AsNoTracking().SingleOrDefaultAsync(item => item.ContentId == contentId && item.Version == version,
            cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> UserEmailsAsync(IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken) =>
        await context.User.AsNoTracking().Where(user => userIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Email, cancellationToken);
}
