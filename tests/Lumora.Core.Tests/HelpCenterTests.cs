using System.Reflection;
using Lumora.Identity.Platform.Abstractions.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.HelpCenter.Interfaces;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Features.HelpCenter.Contracts;
using Lumora.Core.Application.Features.HelpCenter.Errors;
using Lumora.Core.Application.Features.HelpCenter.Services;
using Lumora.Core.Application.Features.HelpCenter.Validators;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class HelpCenterTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private readonly Guid _learner = Guid.NewGuid();
    private readonly Guid _staff = Guid.NewGuid();
    private readonly FakeArticles _articles = new();
    private readonly FakeTickets _tickets = new();
    private readonly List<NotificationEntity> _notifications = [];

    private HelpCenterAccess Access(Guid userId) => new(new User(userId), Stub<ITenantMembershipService>(
        (_, _) => Task.FromResult(true)));

    private HelpArticleService Reader => new(_articles, Access(_learner));

    private HelpArticleAdminService ArticleAdmin => new(_articles, Access(_staff), new User(_staff),
        Stub<IAdminActionAuditor>((method, _) => method.Name == "get_CanAudit" ? true : Task.CompletedTask),
        new SaveHelpArticleValidator(), TimeProvider.System);

    private readonly FakeDirectory _directory = new();
    private readonly RecordingNotifier _notifier = new();

    private SupportTicketService Learner(Guid? userId = null) => new(_tickets, Access(userId ?? _learner), _directory, _notifier,
        new CreateSupportTicketValidator(), new SupportTicketMessageValidator(), new SupportTicketListQueryValidator(),
        TimeProvider.System);

    private SupportTicketAdminService Support => new(_tickets, Stub<INotificationRepository>((method, args) =>
        {
            if (method.Name == nameof(INotificationRepository.AddAsync)) _notifications.Add((NotificationEntity)args![0]!);
            return Task.CompletedTask;
        }), Access(_staff), _directory, _notifier,
        Stub<IAdminActionAuditor>((method, _) => method.Name == "get_CanAudit" ? true : Task.CompletedTask),
        new SupportTicketMessageValidator(), new SupportTicketListQueryValidator(), TimeProvider.System);

    private static SaveHelpArticleRequest Article(string slug, bool publish = true, string viTitle = "Học phí và gói",
        int version = 0) => new(HelpCategory.Billing, slug,
        new Dictionary<string, string> { ["en"] = "Fees and plans", ["vi"] = viTitle },
        new Dictionary<string, string> { ["en"] = "How billing works", ["vi"] = "Cách thanh toán" },
        new Dictionary<string, string> { ["en"] = "Pay **monthly**.", ["vi"] = "Trả theo **tháng**." },
        0, publish, version);

    [Fact]
    public async Task Readers_get_their_locale_with_english_fallback_and_only_published_articles()
    {
        await ArticleAdmin.CreateAsync(Article("fees"), default);
        await ArticleAdmin.CreateAsync(Article("draft", publish: false), default);

        var list = await Reader.ListAsync(new() { Locale = "ja" }, default);
        var vi = await Reader.GetAsync("fees", "vi", default);
        var ko = await Reader.GetAsync("fees", "ko", default);

        Assert.Equal("Fees and plans", Assert.Single(list.Value!).Title);
        Assert.Equal("Học phí và gói", vi.Value!.Title);
        Assert.Equal("vi", vi.Value.Locale);
        Assert.Equal("en", ko.Value!.Locale);
        Assert.Equal(HelpCenterErrors.ArticleNotFound, (await Reader.GetAsync("draft", "en", default)).Error);
    }

    [Theory]
    [InlineData("hoc phi")]
    [InlineData("HỌC PHÍ")]
    [InlineData("monthly")]
    public async Task Search_ignores_case_and_vietnamese_accents(string search)
    {
        await ArticleAdmin.CreateAsync(Article("fees"), default);

        Assert.Single((await Reader.ListAsync(new() { Locale = "vi", Search = search }, default)).Value!);
    }

    [Fact]
    public async Task Publishing_needs_english_and_vietnamese_and_slugs_are_unique()
    {
        var incomplete = Article("fees") with
        {
            Body = new Dictionary<string, string> { ["en"] = "Only English" }
        };

        Assert.Equal(HelpCenterErrors.PublishIncomplete, (await ArticleAdmin.CreateAsync(incomplete, default)).Error);
        Assert.True((await ArticleAdmin.CreateAsync(incomplete with { IsPublished = false }, default)).IsSuccess);
        Assert.Equal(HelpCenterErrors.SlugTaken, (await ArticleAdmin.CreateAsync(Article("fees"), default)).Error);
    }

    [Fact]
    public async Task Stale_article_update_is_rejected()
    {
        var created = (await ArticleAdmin.CreateAsync(Article("fees"), default)).Value!;
        var updated = await ArticleAdmin.UpdateAsync(created.Id, Article("fees", version: 1), default);

        Assert.True(updated.IsSuccess);
        Assert.Equal(HelpCenterErrors.VersionConflict,
            (await ArticleAdmin.UpdateAsync(created.Id, Article("fees", version: 1), default)).Error);
    }

    [Fact]
    public async Task Support_reply_answers_the_request_and_notifies_the_learner_who_can_reopen_it()
    {
        var ticket = (await Learner().CreateAsync(
            new("Cannot open lesson", HelpCategory.Learning, "The A2 lesson does not load."), default)).Value!;

        var answered = await Support.ReplyAsync(ticket.Id, new("Please reload the page."), default);

        Assert.Equal(SupportTicketStatus.Answered, answered.Value!.Status);
        var notification = Assert.Single(_notifications);
        Assert.Equal(_learner, notification.UserId);
        Assert.Equal(NotificationType.Support, notification.Type);
        var learnerView = (await Learner().GetAsync(ticket.Id, default)).Value!;
        Assert.Null(learnerView.Messages[^1].AuthorName);
        Assert.True(learnerView.Messages[^1].IsFromSupport);
        Assert.Equal(SupportTicketStatus.Open,
            (await Learner().ReplyAsync(ticket.Id, new("Still broken."), default)).Value!.Status);
    }

    [Fact]
    public async Task Learners_cannot_see_or_answer_another_learners_request()
    {
        var ticket = (await Learner().CreateAsync(new("Billing", HelpCategory.Billing, "Charged twice"), default))
            .Value!;
        var other = Learner(Guid.NewGuid());

        Assert.Equal(HelpCenterErrors.TicketNotFound, (await other.GetAsync(ticket.Id, default)).Error);
        Assert.Equal(HelpCenterErrors.TicketNotFound, (await other.ReplyAsync(ticket.Id, new("hi"), default)).Error);
        Assert.Empty((await other.ListAsync(new(), default)).Value!.Items);
    }

    [Fact]
    public async Task Closed_request_cannot_be_answered_by_support()
    {
        var ticket = (await Learner().CreateAsync(new("Done", HelpCategory.Account, "Solved"), default)).Value!;
        await Learner().CloseAsync(ticket.Id, default);

        Assert.Equal(HelpCenterErrors.TicketClosed, (await Support.ReplyAsync(ticket.Id, new("Ok"), default)).Error);
    }

    [Fact]
    public async Task Open_request_limit_protects_the_queue()
    {
        for (var index = 0; index < 20; index++)
            await Learner().CreateAsync(new($"Request {index}", HelpCategory.Account, "Help"), default);

        Assert.Equal(HelpCenterErrors.TooManyOpenTickets,
            (await Learner().CreateAsync(new("One more", HelpCategory.Account, "Help"), default)).Error);
    }

    [Fact]
    public async Task A_topic_rule_gives_a_new_request_its_owner_and_the_handlers_are_told()
    {
        var bikes = new SupportDepartment(Guid.NewGuid(), "Bike repairs");
        _directory.Departments.Add(bikes);
        await Support.UpdateRoutingAsync(new([new(HelpCategory.Billing, null, bikes.Id)]), default);

        var billing = (await Learner().CreateAsync(new("Charged twice", HelpCategory.Billing, "Two payments for one rental"), default)).Value!;
        var other = (await Learner().CreateAsync(new("Lock stuck", HelpCategory.Account, "The lock does not open"), default)).Value!;

        Assert.Equal((null, bikes.Id), (_tickets.Find(billing.Id).AssigneeUserId, _tickets.Find(billing.Id).AssigneeDepartmentId));
        Assert.Null(_tickets.Find(other.Id).AssigneeDepartmentId);
        Assert.Null(billing.Owner); // the requester does not see who handles it
        Assert.Equal([("created", billing.Id), ("created", other.Id)], _notifier.Events);
        await Learner().ReplyAsync(billing.Id, new("Any news?"), default);
        Assert.Equal(("replied", billing.Id), _notifier.Events[^1]);
    }

    [Fact]
    public async Task Assigning_takes_one_support_person_or_one_department_and_feeds_the_queue_filters()
    {
        var helper = new SupportPerson(_staff, "staff@example.test", "Rental Desk", null);
        var outsider = Guid.NewGuid();
        _directory.Handlers.Add(helper);
        var bikes = new SupportDepartment(Guid.NewGuid(), "Bike repairs");
        _directory.Departments.Add(bikes);
        var ticket = (await Learner().CreateAsync(new("Flat tyre", HelpCategory.Account, "Rear tyre is flat"), default)).Value!;

        Assert.Equal((0, 1), ((await Support.AttentionAsync(default)).Value!.Mine, (await Support.AttentionAsync(default)).Value!.Unassigned));
        Assert.False((await Support.AssignAsync(ticket.Id, new(outsider, null), default)).IsSuccess);
        Assert.False((await Support.AssignAsync(ticket.Id, new(_staff, bikes.Id), default)).IsSuccess);
        Assert.False((await Support.AssignAsync(ticket.Id, new(null, Guid.NewGuid()), default)).IsSuccess);

        Assert.True((await Support.AssignAsync(ticket.Id, new(_staff, null), default)).IsSuccess);
        Assert.Equal(_staff, _tickets.Find(ticket.Id).AssigneeUserId);
        Assert.NotNull(_tickets.Find(ticket.Id).AssignedAt);
        Assert.Equal(("assigned", ticket.Id), _notifier.Events[^1]);
        Assert.Single((await Support.ListAsync(new() { Owner = "mine" }, default)).Value!.Items);
        Assert.Empty((await Support.ListAsync(new() { Owner = "unassigned" }, default)).Value!.Items);
        Assert.Equal(1, (await Support.AttentionAsync(default)).Value!.Mine);

        // Clearing the owner puts it back in the unassigned queue; the same owner twice tells nobody again.
        var events = _notifier.Events.Count;
        await Support.AssignAsync(ticket.Id, new(null, null), default);
        await Support.AssignAsync(ticket.Id, new(null, null), default);
        Assert.Single((await Support.ListAsync(new() { Owner = "unassigned" }, default)).Value!.Items);
        Assert.Equal(events + 1, _notifier.Events.Count);
    }

    [Fact]
    public async Task Routing_rules_need_one_owner_per_topic()
    {
        var bikes = new SupportDepartment(Guid.NewGuid(), "Bike repairs");
        _directory.Departments.Add(bikes);

        Assert.False((await Support.UpdateRoutingAsync(new([new(HelpCategory.Billing, null, null)]), default)).IsSuccess);
        Assert.False((await Support.UpdateRoutingAsync(new([new(HelpCategory.Billing, null, bikes.Id),
            new(HelpCategory.Billing, null, bikes.Id)]), default)).IsSuccess);
        Assert.False((await Support.UpdateRoutingAsync(new([new(HelpCategory.Billing, Guid.NewGuid(), null)]), default)).IsSuccess);
        Assert.Single((await Support.UpdateRoutingAsync(new([new(HelpCategory.Billing, null, bikes.Id)]), default)).Value!.Rules);
        Assert.Empty((await Support.UpdateRoutingAsync(new([]), default)).Value!.Rules);
    }

    [Fact]
    public async Task Notifications_go_to_the_owner_or_the_department_or_every_handler_but_never_to_the_actor()
    {
        var desk = new SupportPerson(Guid.NewGuid(), "desk@example.test", "Rental Desk", null);
        var mechanic = new SupportPerson(Guid.NewGuid(), "mechanic@example.test", null, null);
        var bikes = Guid.NewGuid();
        _directory.Handlers.AddRange([desk, mechanic]);
        var cashier = new SupportPerson(Guid.NewGuid(), "cashier@example.test", "Cashier", null); // no support permission
        _directory.Members[bikes] = [mechanic, cashier];
        var bell = new List<NotificationEntity>();
        var emails = new List<(string Template, string To)>();
        var notifier = new SupportNotifier(_directory,
            Stub<INotificationRepository>((method, args) => { if (method.Name == "AddAsync") bell.Add((NotificationEntity)args![0]!); return Task.CompletedTask; }),
            Stub<INotificationPreferenceRepository>((_, _) => Task.FromResult<NotificationPreferenceEntity?>(null)),
            Stub<IUnitOfWork>((method, _) => Done(method)),
            Stub<ISupportEmailOutbox>((_, args) => { var email = (SupportEmail)args![0]!; emails.Add((email.Template, email.Recipient)); return true; }),
            Stub<IEmailDeliveryService>((method, _) => method.Name == "get_PublicWebBaseUrl" ? "https://rent.example.test" : null),
            NullLogger<SupportNotifier>.Instance);
        var ticket = new SupportTicketEntity { TenantId = TenantId, RequesterUserId = _learner, Subject = "Flat tyre", Category = HelpCategory.Account };

        await notifier.RequestCreatedAsync(ticket, default);
        Assert.Equal([desk.UserId, mechanic.UserId], bell.Select(item => item.UserId));
        Assert.All(emails, email => Assert.Equal(EmailTemplateCatalog.SupportRequestCreated, email.Template));

        ticket.AssigneeDepartmentId = bikes;
        bell.Clear();
        await notifier.RequesterRepliedAsync(ticket, "Any news?", default);
        Assert.Equal(mechanic.UserId, Assert.Single(bell).UserId);

        // A department where nobody handles support falls back to every support person.
        _directory.Members[bikes] = [cashier];
        bell.Clear();
        await notifier.RequesterRepliedAsync(ticket, "Hello?", default);
        Assert.Equal([desk.UserId, mechanic.UserId], bell.Select(item => item.UserId));

        ticket.AssigneeDepartmentId = null;
        ticket.AssigneeUserId = desk.UserId;
        bell.Clear();
        await notifier.AssignedAsync(ticket, desk.UserId, default);
        Assert.Empty(bell);
        await notifier.AssignedAsync(ticket, mechanic.UserId, default);
        Assert.Equal(desk.UserId, Assert.Single(bell).UserId);
        Assert.Contains($"/admin/help/requests/{ticket.Id}", Assert.Single(bell).Metadata!.RootElement.GetRawText());
        Assert.Equal(("support.request_assigned", "desk@example.test"), emails[^1]);
    }

    private static object? Done(MethodInfo method) =>
        method.ReturnType == typeof(Task<int>) ? Task.FromResult(1) : method.ReturnType == typeof(Task) ? Task.CompletedTask : null;

    private sealed class User(Guid userId) : ICurrentUser
    {
        public CurrentUserDescriptor Current => new(true, userId.ToString(), TenantId.ToString(), null, []);
        public Guid? UserId => userId;
        public Guid? TenantId => HelpCenterTests.TenantId;
        public bool IsAuthenticated => true;
        public string? Email => null;
        public IReadOnlyCollection<string> Permissions => [];
    }

    private sealed class FakeArticles : IHelpArticleRepository
    {
        private readonly List<HelpArticleEntity> _items = [];

        public Task<IReadOnlyList<HelpArticleEntity>> ListAsync(bool publishedOnly, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HelpArticleEntity>>(_items.Where(a => !publishedOnly || a.IsPublished).ToList());
        public Task<HelpArticleEntity?> GetAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Copy(_items.SingleOrDefault(a => a.Id == id)));
        public Task<HelpArticleEntity?> GetPublishedBySlugAsync(string slug, CancellationToken cancellationToken) =>
            Task.FromResult(_items.SingleOrDefault(a => a.Slug == slug && a.IsPublished));
        public Task<bool> SlugExistsAsync(string slug, Guid? exceptId, CancellationToken cancellationToken) =>
            Task.FromResult(_items.Any(a => a.Slug == slug && a.Id != exceptId));
        public Task AddAsync(HelpArticleEntity article, CancellationToken cancellationToken)
        {
            _items.Add(article);
            return Task.CompletedTask;
        }
        public Task<bool> TryUpdateAsync(HelpArticleEntity article, int expectedVersion, CancellationToken cancellationToken)
        {
            var index = _items.FindIndex(a => a.Id == article.Id && a.Version == expectedVersion);
            if (index < 0) return Task.FromResult(false);
            article.Version = expectedVersion + 1;
            _items[index] = Copy(article)!;
            return Task.FromResult(true);
        }
        public Task<bool> TryDeleteAsync(Guid id, int expectedVersion, CancellationToken cancellationToken) =>
            Task.FromResult(_items.RemoveAll(a => a.Id == id && a.Version == expectedVersion) == 1);

        private static HelpArticleEntity? Copy(HelpArticleEntity? value) => value is null ? null : new()
        {
            Id = value.Id,
            Category = value.Category,
            Slug = value.Slug,
            TitleJson = value.TitleJson,
            SummaryJson = value.SummaryJson,
            BodyJson = value.BodyJson,
            SortOrder = value.SortOrder,
            IsPublished = value.IsPublished,
            PublishedAt = value.PublishedAt,
            Version = value.Version,
            CreatedAt = value.CreatedAt,
            UpdatedAt = value.UpdatedAt,
            UpdatedByUserId = value.UpdatedByUserId
        };
    }

    private sealed class FakeTickets : ISupportTicketRepository
    {
        private readonly List<SupportTicketEntity> _tickets = [];
        private readonly List<SupportTicketMessageEntity> _pending = [];

        public SupportTicketEntity Find(Guid id) => _tickets.Single(t => t.Id == id);

        public Task<(IReadOnlyList<SupportTicketEntity> Items, int Total)> ListAsync(Guid tenantId, Guid? requesterUserId,
            SupportTicketStatus? status, int page, int pageSize, CancellationToken cancellationToken, SupportOwnerFilter? owner = null)
        {
            var items = _tickets.Where(t => t.TenantId == tenantId &&
                (requesterUserId == null || t.RequesterUserId == requesterUserId) &&
                (status == null || t.Status == status) &&
                (owner is null || (owner.Unassigned ? t.AssigneeUserId == null && t.AssigneeDepartmentId == null
                    : t.AssigneeUserId == owner.UserId || (owner.DepartmentId != null && t.AssigneeDepartmentId == owner.DepartmentId)))).ToList();
            return Task.FromResult<(IReadOnlyList<SupportTicketEntity>, int)>(
                (items.Skip((page - 1) * pageSize).Take(pageSize).ToList(), items.Count));
        }
        public Task<IReadOnlyDictionary<SupportTicketStatus, int>> CountByStatusAsync(Guid tenantId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<SupportTicketStatus, int>>(_tickets.Where(t => t.TenantId == tenantId)
                .GroupBy(t => t.Status).ToDictionary(g => g.Key, g => g.Count()));
        public Task<(int Mine, int Unassigned)> CountOpenByOwnerAsync(Guid tenantId, Guid userId, Guid? departmentId,
            CancellationToken cancellationToken)
        {
            var open = _tickets.Where(t => t.TenantId == tenantId && t.Status == SupportTicketStatus.Open).ToList();
            return Task.FromResult((open.Count(t => t.AssigneeUserId == userId || (departmentId != null && t.AssigneeDepartmentId == departmentId)),
                open.Count(t => t.AssigneeUserId == null && t.AssigneeDepartmentId == null)));
        }
        public Task<int> CountUnclosedAsync(Guid tenantId, Guid requesterUserId, CancellationToken cancellationToken) =>
            Task.FromResult(_tickets.Count(t => t.TenantId == tenantId && t.RequesterUserId == requesterUserId &&
                t.Status != SupportTicketStatus.Closed));
        public Task<SupportTicketEntity?> GetAsync(Guid tenantId, Guid ticketId, CancellationToken cancellationToken) =>
            Task.FromResult(_tickets.SingleOrDefault(t => t.TenantId == tenantId && t.Id == ticketId));
        public Task AddAsync(SupportTicketEntity ticket, CancellationToken cancellationToken)
        {
            ticket.Requester = new UserEntity { Id = ticket.RequesterUserId, Email = "learner@example.test" };
            _tickets.Add(ticket);
            return Task.CompletedTask;
        }
        public Task AddMessageAsync(SupportTicketMessageEntity message, CancellationToken cancellationToken)
        {
            message.Author = new UserEntity { Id = message.AuthorUserId ?? Guid.Empty, Email = "author@example.test" };
            _pending.Add(message);
            return Task.CompletedTask;
        }
        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            foreach (var message in _pending) _tickets.Single(t => t.Id == message.TicketId).Messages.Add(message);
            _pending.Clear();
            return Task.CompletedTask;
        }
    }

    // People who handle support, departments and routing rules for the tests.
    internal sealed class FakeDirectory : ISupportDirectory
    {
        public List<SupportPerson> Handlers { get; } = [];
        public Dictionary<Guid, List<SupportPerson>> Members { get; } = [];
        public List<SupportDepartment> Departments { get; } = [];
        public List<SupportRoutingRuleEntity> Rules { get; } = [];

        public Task<IReadOnlyList<SupportPerson>> ListWithPermissionAsync(Guid tenantId, string permissionCode, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SupportPerson>>(Handlers);
        public Task<IReadOnlyList<SupportPerson>> ListDepartmentMembersAsync(Guid tenantId, Guid departmentId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SupportPerson>>(Members.GetValueOrDefault(departmentId) ?? []);
        public Task<IReadOnlyList<SupportDepartment>> ListDepartmentsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SupportDepartment>>(Departments);
        public Task<Guid?> DepartmentOfAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Members.FirstOrDefault(pair => pair.Value.Any(person => person.UserId == userId)) is { Value: not null } found
                ? (Guid?)found.Key : null);
        public Task<IReadOnlyList<SupportRoutingRuleEntity>> ListRulesAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SupportRoutingRuleEntity>>(Rules.ToList());
        public Task ReplaceRulesAsync(Guid tenantId, IReadOnlyList<SupportRoutingRuleEntity> rules, CancellationToken cancellationToken)
        {
            Rules.Clear();
            Rules.AddRange(rules);
            return Task.CompletedTask;
        }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class RecordingNotifier : ISupportNotifier
    {
        public List<(string Event, Guid TicketId)> Events { get; } = [];
        public Task RequestCreatedAsync(SupportTicketEntity ticket, CancellationToken cancellationToken) { Events.Add(("created", ticket.Id)); return Task.CompletedTask; }
        public Task RequesterRepliedAsync(SupportTicketEntity ticket, string message, CancellationToken cancellationToken) { Events.Add(("replied", ticket.Id)); return Task.CompletedTask; }
        public Task AssignedAsync(SupportTicketEntity ticket, Guid actorUserId, CancellationToken cancellationToken) { Events.Add(("assigned", ticket.Id)); return Task.CompletedTask; }
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Handler>();
        ((Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }

    public class Handler : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> InvokeHandler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => InvokeHandler(method!, args);
    }
}
