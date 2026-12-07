using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IEmailTemplateRepository
{
    /// <summary>The platform defaults and, when a tenant is given, that tenant's overrides.</summary>
    Task<List<EmailTemplateContentEntity>> ListAsync(Guid? tenantId, CancellationToken cancellationToken);
    /// <summary>One scope's content for an event and language, tracked for update.</summary>
    Task<EmailTemplateContentEntity?> GetAsync(Guid? tenantId, string eventKey, string language, CancellationToken cancellationToken);
    Task AddAsync(EmailTemplateContentEntity content, CancellationToken cancellationToken);
    /// <summary>Removes a tenant override and its versions.</summary>
    Task RemoveAsync(EmailTemplateContentEntity content, CancellationToken cancellationToken);
    Task AddVersionAsync(EmailTemplateVersionEntity version, CancellationToken cancellationToken);
    Task<IReadOnlyList<EmailTemplateVersionEntity>> ListVersionsAsync(Guid contentId, CancellationToken cancellationToken);
    Task<EmailTemplateVersionEntity?> GetVersionAsync(Guid contentId, int version, CancellationToken cancellationToken);
    /// <summary>A workspace's own templates (not in the trash).</summary>
    Task<List<EmailCustomTemplateEntity>> ListCustomAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<EmailCustomTemplateEntity?> GetCustomAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    Task AddCustomAsync(EmailCustomTemplateEntity template, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, string>> UserEmailsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}
