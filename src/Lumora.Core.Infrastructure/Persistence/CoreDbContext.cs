using Microsoft.EntityFrameworkCore;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Infrastructure.Persistence;

/// <summary>
/// The Lumora Core model: identity, tenants, access control, billing, agents, ontology, files,
/// notifications, help center and audit. A product's context inherits it and adds its own tables
/// (for example <c>AppDBContext : CoreDbContext</c>); the product owns the migrations, so one
/// product database holds the Core tables next to the product tables.
/// </summary>
public class CoreDbContext : DbContext
{
    public CoreDbContext(DbContextOptions<CoreDbContext> options) : base(options)
    {
    }

    /// <summary>For product contexts: pass the product's own <c>DbContextOptions&lt;TContext&gt;</c>.</summary>
    protected CoreDbContext(DbContextOptions options) : base(options)
    {
    }

    public DbSet<UserEntity> User { get; set; }
    public DbSet<UserInvitationEntity> UserInvitation { get; set; }
    public DbSet<UserProviderEntity> UserProvider { get; set; }
    public DbSet<RefreshTokenEntity> RefreshToken { get; set; }
    public DbSet<DeviceSessionEntity> DeviceSession { get; set; }
    public DbSet<AgentEntity> Agent { get; set; }
    public DbSet<AgentRetentionSettingsEntity> AgentRetentionSettings { get; set; }
    public DbSet<AgentDeploymentModelEntity> AgentDeploymentModel { get; set; }
    public DbSet<AgentKnowledgeFileEntity> AgentKnowledgeFile { get; set; }
    public DbSet<IngestionJobEntity> IngestionJob { get; set; }
    public DbSet<AgentProviderBindingEntity> AgentProviderBinding { get; set; }
    public DbSet<AgentChatSessionEntity> AgentChatSession { get; set; }
    public DbSet<AgentSessionEventEntity> AgentSessionEvent { get; set; }
    public DbSet<AgentVersionEntity> AgentVersion { get; set; }
    public DbSet<AgentChatMessageEntity> AgentChatMessage { get; set; }
    public DbSet<AgentChatAttachmentEntity> AgentChatAttachment { get; set; }
    public DbSet<AgentRunEntity> AgentRun { get; set; }
    public DbSet<AgentOntologyFunctionEntity> AgentOntologyFunction { get; set; }
    public DbSet<AgentOntologyPackEntity> AgentOntologyPack { get; set; }
    public DbSet<AgentRunStepEntity> AgentRunStep { get; set; }
    public DbSet<AiUsageRecordEntity> AiUsageRecord { get; set; }
    public DbSet<OntologyPackEntity> OntologyPack { get; set; }
    public DbSet<OntologyPackShareEntity> OntologyPackShare { get; set; }
    public DbSet<OntologyPackDepartmentShareEntity> OntologyPackDepartmentShare { get; set; }
    public DbSet<OntologyPackVersionEntity> OntologyPackVersion { get; set; }
    public DbSet<OntologyDefinitionEntity> OntologyDefinition { get; set; }
    public DbSet<OntologySourceFileEntity> OntologySourceFile { get; set; }
    public DbSet<OntologyObjectEntity> OntologyObject { get; set; }
    public DbSet<OntologyActionProposalEntity> OntologyActionProposal { get; set; }
    public DbSet<OntologyActionLogEntryEntity> OntologyActionLogEntry { get; set; }
    public DbSet<OntologyObjectEditEntity> OntologyObjectEdit { get; set; }
    public DbSet<OntologyAutomationRunEntity> OntologyAutomationRun { get; set; }
    public DbSet<OntologyOutboundHostEntity> OntologyOutboundHost { get; set; }
    public DbSet<OntologyWebhookEntity> OntologyWebhook { get; set; }
    public DbSet<OntologyConnectorEntity> OntologyConnector { get; set; }
    public DbSet<OntologyConnectorSyncEntity> OntologyConnectorSync { get; set; }
    public DbSet<AgentEvaluationSuiteEntity> AgentEvaluationSuite { get; set; }
    public DbSet<AgentEvaluationCaseEntity> AgentEvaluationCase { get; set; }
    public DbSet<AgentEvaluationRunEntity> AgentEvaluationRun { get; set; }
    public DbSet<AgentEvaluationResultEntity> AgentEvaluationResult { get; set; }
    public DbSet<FileEntity> File { get; set; }
    public DbSet<FileDerivedArtifactEntity> FileDerivedArtifact { get; set; }
    public DbSet<AiModelDeploymentEntity> AiModelDeployment { get; set; }
    public DbSet<AgentGroupEntity> AgentGroup { get; set; }
    public DbSet<AgentGroupMemberEntity> AgentGroupMember { get; set; }
    public DbSet<AgentGroupConversationEntity> AgentGroupConversation { get; set; }
    public DbSet<AgentGroupMessageEntity> AgentGroupMessage { get; set; }
    public DbSet<AgentGroupRunEntity> AgentGroupRun { get; set; }
    public DbSet<AgentGroupParticipantEntity> AgentGroupParticipant { get; set; }
    public DbSet<AgentGroupAttachmentEntity> AgentGroupAttachment { get; set; }
    public DbSet<RoleEntity> Role { get; set; }
    public DbSet<PermissionEntity> Permission { get; set; }
    public DbSet<UserRoleEntity> UserRole { get; set; }
    public DbSet<RolePermissionEntity> RolePermission { get; set; }
    public DbSet<TenantUserRoleEntity> TenantUserRole { get; set; }
    public DbSet<SubscriptionEntity> Subscription { get; set; }
    public DbSet<PaymentEntity> Payment { get; set; }
    public DbSet<PaymentAuditLogEntity> PaymentAuditLog { get; set; }
    public DbSet<TenantEntity> Tenant { get; set; }
    public DbSet<TenantDomainEntity> TenantDomain { get; set; }
    public DbSet<TenantUserEntity> TenantUser { get; set; }
    public DbSet<AuditLogEntity> AuditLog { get; set; }
    public DbSet<RetentionSettingEntity> RetentionSetting { get; set; }
    public DbSet<DataPurgeRequestEntity> DataPurgeRequest { get; set; }
    public DbSet<NotificationEntity> Notification { get; set; }
    public DbSet<NotificationPreferenceEntity> NotificationPreference { get; set; }
    public DbSet<EmailVerificationCodeEntity> EmailVerificationCode { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CoreDbContext).Assembly);
        // In the trash (deletion and retention): hidden everywhere; the deletion handlers, the audit log and the
        // duplicate-email check read past these filters.
        modelBuilder.Entity<UserEntity>().HasQueryFilter(user => user.DeletedAt == null);
        modelBuilder.Entity<TenantEntity>().HasQueryFilter(tenant => tenant.DeletedAt == null);
        modelBuilder.Entity<AiModelDeploymentEntity>().HasQueryFilter(model => model.DeletedAt == null);

        // Hide soft-deleted chat records by default; cleanup and retention checks opt out explicitly.
        modelBuilder.Entity<AgentChatSessionEntity>()
            .HasQueryFilter(session => session.DeletedAt == null &&
                session.Status != AgentChatSessionStatus.Deleted);
        modelBuilder.Entity<AgentChatMessageEntity>()
            .HasQueryFilter(message => message.DeletedAt == null);
        modelBuilder.Entity<AgentChatAttachmentEntity>()
            .HasQueryFilter(attachment => attachment.DeletedAt == null);
        modelBuilder.Entity<AgentRunEntity>()
            .HasQueryFilter(run => run.DeletedAt == null);
        modelBuilder.Entity<AgentRunStepEntity>()
            .HasQueryFilter(step => step.Run.DeletedAt == null);
        modelBuilder.Entity<AgentGroupEntity>()
            .HasQueryFilter(group => group.DeletedAt == null);
        modelBuilder.Entity<AgentGroupConversationEntity>()
            .HasQueryFilter(conversation => conversation.DeletedAt == null);
        modelBuilder.Entity<AgentGroupMessageEntity>()
            .HasQueryFilter(message => message.DeletedAt == null);
        modelBuilder.Entity<AgentGroupAttachmentEntity>()
            .HasQueryFilter(attachment => attachment.DeletedAt == null);

        base.OnModelCreating(modelBuilder);
    }
}
