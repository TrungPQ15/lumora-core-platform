using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>2026-12-10: a customer connects their own Facebook Page to an agent through a link an admin sent.</summary>
public sealed class ChannelConnectLinkTests
{
    private const string UserToken = "EAAuserLongLivedTokenForBikeRental";
    private const string ShopPage = "1000000001";
    private const string CafePage = "1000000002";

    [Fact]
    public async Task A_link_is_kept_as_a_hash_shown_once_and_a_new_link_revokes_the_old_one()
    {
        using var fixture = new Fixture();
        var first = await fixture.CreateLinkAsync();
        Assert.StartsWith("https://app.bikerental.example/connect/messenger?token=", first.Url);
        var token = TokenOf(first.Url);
        Assert.Equal(43, token.Length);

        var stored = await fixture.Db.Set<ChannelConnectLinkEntity>().AsNoTracking().SingleAsync();
        Assert.Equal(Sha256(token), stored.TokenHash);
        Assert.DoesNotContain(token, JsonSerializer.Serialize(stored));
        var listed = Assert.Single((await fixture.Service.ListLinksAsync(fixture.TenantId, fixture.AgentId, default)).Value!);
        Assert.Equal(first.Id, listed.Id);
        Assert.DoesNotContain(token, JsonSerializer.Serialize(listed));

        var second = await fixture.CreateLinkAsync();
        Assert.Equal(ChannelErrors.LinkInvalid, (await fixture.Service.DescribeLinkAsync(new(token), default)).Error);
        var described = await fixture.Service.DescribeLinkAsync(new(TokenOf(second.Url)), default);
        Assert.True(described.IsSuccess, described.Error?.Message);
        Assert.Equal(("Bike Rental Co", "Rental desk", (string?)null),
            (described.Value!.WorkspaceName, described.Value.AgentName, described.Value.ReconnectPageName));
        Assert.Equal(second.Id, Assert.Single((await fixture.Service.ListLinksAsync(fixture.TenantId, fixture.AgentId, default)).Value!).Id);

        // The revoked link is cleaned when the next one is made.
        await fixture.CreateLinkAsync();
        Assert.Equal(2, await fixture.Db.Set<ChannelConnectLinkEntity>().CountAsync());
        Assert.Contains(fixture.Audit.Entries, entry => entry.Action == "ChannelConnectLinkCreated");
    }

    [Fact]
    public async Task Every_unusable_link_gets_the_same_answer()
    {
        using var fixture = new Fixture();
        Assert.Equal(ChannelErrors.LinkInvalid, (await fixture.Service.DescribeLinkAsync(new("not-a-real-link-token-at-all-123456"), default)).Error);
        Assert.Equal(ChannelErrors.LinkInvalid, (await fixture.Service.DescribeLinkAsync(new(null), default)).Error);

        var revoked = await fixture.CreateLinkAsync();
        Assert.True((await fixture.Service.RevokeLinkAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId, revoked.Id, default)).IsSuccess);
        Assert.Equal(ChannelErrors.LinkInvalid, (await fixture.Service.StartLinkAsync(new(TokenOf(revoked.Url)), default)).Error);
        Assert.Contains(fixture.Audit.Entries, entry => entry.Action == "ChannelConnectLinkRevoked");

        var expired = await fixture.CreateLinkAsync();
        fixture.Time.Advance(TimeSpan.FromHours(73));
        Assert.Equal(ChannelErrors.LinkInvalid, (await fixture.Service.DescribeLinkAsync(new(TokenOf(expired.Url)), default)).Error);

        // The creator is no longer allowed to manage channels (or left the workspace).
        var orphan = await fixture.CreateLinkAsync();
        fixture.Directory.Handlers.Clear();
        Assert.Equal(ChannelErrors.LinkInvalid, (await fixture.Service.DescribeLinkAsync(new(TokenOf(orphan.Url)), default)).Error);
        fixture.Directory.Handlers.Add(new SupportPerson(fixture.OwnerId, "owner@bikerental.example", "Lan"));

        // The agent was archived.
        var archived = await fixture.CreateLinkAsync();
        var agent = await fixture.Db.Agent.AsTracking().SingleAsync();
        agent.ArchivedAt = DateTime.UtcNow;
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(ChannelErrors.LinkInvalid, (await fixture.Service.DescribeLinkAsync(new(TokenOf(archived.Url)), default)).Error);
    }

    [Fact]
    public async Task Links_belong_to_their_workspace()
    {
        using var fixture = new Fixture();
        var link = await fixture.CreateLinkAsync();
        var otherTenant = Guid.NewGuid();
        Assert.Equal(ChannelErrors.LinkInvalid,
            (await fixture.Service.RevokeLinkAsync(otherTenant, fixture.OwnerId, fixture.AgentId, link.Id, default)).Error);
        Assert.Equal(ChannelErrors.AgentNotFound, (await fixture.Service.ListLinksAsync(otherTenant, fixture.AgentId, default)).Error);
        Assert.Equal(ChannelErrors.AgentNotFound, (await fixture.Service.CreateLinkAsync(otherTenant, fixture.OwnerId, fixture.AgentId, default)).Error);
        Assert.True((await fixture.Service.DescribeLinkAsync(new(TokenOf(link.Url)), default)).IsSuccess);
    }

    [Fact]
    public async Task Links_need_the_facebook_app_and_the_web_address()
    {
        using var noApp = new Fixture(appId: null);
        Assert.Equal(ChannelErrors.LinkNotConfigured,
            (await noApp.Service.CreateLinkAsync(noApp.TenantId, noApp.OwnerId, noApp.AgentId, default)).Error);
        var setup = (await noApp.Service.GetSetupAsync(default)).Value!;
        Assert.False(setup.MessengerConnectLinkAvailable);
        Assert.Equal("https://app.bikerental.example/connect/messenger/callback", setup.MessengerRedirectUri);

        using var noWeb = new Fixture(webUrl: null);
        Assert.Equal(ChannelErrors.LinkNotConfigured,
            (await noWeb.Service.CreateLinkAsync(noWeb.TenantId, noWeb.OwnerId, noWeb.AgentId, default)).Error);

        using var ready = new Fixture();
        Assert.True((await ready.Service.GetSetupAsync(default)).Value!.MessengerConnectLinkAvailable);
    }

    [Fact]
    public async Task The_sign_in_address_uses_the_fixed_redirect_and_the_login_configuration()
    {
        using var fixture = new Fixture(configId: "778899");
        var token = TokenOf((await fixture.CreateLinkAsync()).Url);
        var url = new Uri((await fixture.Service.StartLinkAsync(new(token), default)).Value!.AuthorizeUrl);
        Assert.Equal("https://www.facebook.example/v26.0/dialog/oauth", url.GetLeftPart(UriPartial.Path));
        var query = Query(url);
        Assert.Equal("4455", query["client_id"]);
        Assert.Equal("https://app.bikerental.example/connect/messenger/callback", query["redirect_uri"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("778899", query["config_id"]);
        Assert.False(query.ContainsKey("scope"));
        Assert.DoesNotContain(token, url.ToString());

        using var scoped = new Fixture();
        var scopedUrl = new Uri((await scoped.Service.StartLinkAsync(new(TokenOf((await scoped.CreateLinkAsync()).Url)), default)).Value!.AuthorizeUrl);
        Assert.Equal("pages_show_list,pages_manage_metadata,pages_messaging", Query(scopedUrl)["scope"]);
    }

    [Fact]
    public async Task A_customer_signs_in_picks_a_page_and_it_answers_for_the_agent()
    {
        using var fixture = new Fixture();
        fixture.Facebook.Pages.Add(new(ShopPage, "Saigon Bike Rental", ["MANAGE", "MESSAGING", "MODERATE"], "page-token-shop"));
        fixture.Facebook.Pages.Add(new(CafePage, "Bike Cafe", ["ANALYZE"], "page-token-cafe"));
        var token = TokenOf((await fixture.CreateLinkAsync()).Url);

        var pages = await fixture.CompleteAsync(token);
        Assert.Equal("fb-code", fixture.Facebook.Codes.Single().Code);
        Assert.Equal("https://app.bikerental.example/connect/messenger/callback", fixture.Facebook.Codes.Single().RedirectUri);
        Assert.Equal(new[] { (ShopPage, true, (string?)null), (CafePage, false, (string?)ChannelConnectReasons.MissingTasks) },
            pages.Pages.Select(page => (page.Id, page.Available, page.ReasonCode)).ToArray());
        // The browser never gets a readable Facebook token.
        var json = JsonSerializer.Serialize(pages);
        Assert.DoesNotContain("page-token", json);
        Assert.Equal(ChannelErrors.PageNotAllowed,
            (await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, CafePage), default)).Error);
        Assert.Equal(ChannelErrors.PageNotAllowed,
            (await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, "1999999999"), default)).Error);

        var connected = await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, ShopPage), default);
        Assert.True(connected.IsSuccess, connected.Error?.Message);
        Assert.Equal(("Saigon Bike Rental", "Rental desk", false),
            (connected.Value!.PageName, connected.Value.AgentName, connected.Value.Reconnected));
        Assert.DoesNotContain("page-token", JsonSerializer.Serialize(connected.Value));

        var channel = await fixture.Db.Set<AgentChannelEntity>().AsNoTracking().SingleAsync();
        Assert.Equal((ShopPage, "p:page-token-shop", fixture.OwnerId), (channel.ExternalId, channel.ProtectedToken, channel.OwnerUserId));
        Assert.Equal(ShopPage, Assert.Single(fixture.Facebook.Registrations));
        var link = await fixture.Db.Set<ChannelConnectLinkEntity>().AsNoTracking().SingleAsync();
        Assert.NotNull(link.UsedAt);
        Assert.Equal(channel.Id, link.ChannelId);

        var notification = await fixture.Db.Set<NotificationEntity>().AsNoTracking().SingleAsync();
        Assert.Equal(fixture.OwnerId, notification.UserId);
        var metadata = notification.Metadata!.RootElement.ToString();
        Assert.Contains("channelConnected", metadata);
        Assert.Contains($"/agents/{fixture.AgentId}?tab=channels", metadata);
        var audited = Assert.Single(fixture.Audit.Entries, entry => entry.Action == "ChannelConnectedByLink");
        Assert.DoesNotContain("token", audited.Metadata!.RootElement.ToString(), StringComparison.OrdinalIgnoreCase);

        // Used once.
        Assert.Equal(ChannelErrors.LinkInvalid, (await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, ShopPage), default)).Error);
        Assert.Empty((await fixture.Service.ListLinksAsync(fixture.TenantId, fixture.AgentId, default)).Value!);
    }

    [Fact]
    public async Task A_sealed_state_or_selection_only_works_for_its_own_link_and_not_after_it_expires()
    {
        using var fixture = new Fixture();
        fixture.Facebook.Pages.Add(new(ShopPage, "Saigon Bike Rental", ["MESSAGING", "MODERATE"], "page-token-shop"));
        var first = TokenOf((await fixture.CreateLinkAsync()).Url);
        var state = await fixture.StateAsync(first);

        Assert.Equal(ChannelErrors.ConnectExpired, (await fixture.Service.CompleteLinkAsync(new(first, "fb-code", state + "x"), default)).Error);
        Assert.Equal(ChannelErrors.ConnectExpired, (await fixture.Service.CompleteLinkAsync(new(first, "fb-code", state[2..]), default)).Error);
        Assert.Equal(ChannelErrors.ConnectExpired, (await fixture.Service.CompleteLinkAsync(new(first, "fb-code", null), default)).Error);
        var pages = await fixture.CompleteAsync(first);
        // The selection is not a state, and the other way round.
        Assert.Equal(ChannelErrors.ConnectExpired, (await fixture.Service.CompleteLinkAsync(new(first, "fb-code", pages.Selection), default)).Error);
        Assert.Equal(ChannelErrors.ConnectExpired, (await fixture.Service.SelectLinkPageAsync(new(first, state, ShopPage), default)).Error);

        // Sealed for another link (an agent in the same workspace).
        var other = new AgentEntity { TenantId = fixture.TenantId, Name = "Repairs desk" };
        fixture.Db.Add(other);
        await fixture.Db.SaveChangesAsync();
        var second = TokenOf((await fixture.Service.CreateLinkAsync(fixture.TenantId, fixture.OwnerId, other.Id, default)).Value!.Url);
        Assert.Equal(ChannelErrors.ConnectExpired, (await fixture.Service.CompleteLinkAsync(new(second, "fb-code", state), default)).Error);
        Assert.Equal(ChannelErrors.ConnectExpired, (await fixture.Service.SelectLinkPageAsync(new(second, pages.Selection, ShopPage), default)).Error);

        fixture.Time.Advance(TimeSpan.FromMinutes(16));
        Assert.Equal(ChannelErrors.ConnectExpired, (await fixture.Service.CompleteLinkAsync(new(first, "fb-code", state), default)).Error);
        Assert.Equal(ChannelErrors.ConnectExpired, (await fixture.Service.SelectLinkPageAsync(new(first, pages.Selection, ShopPage), default)).Error);
        Assert.Empty(await fixture.Db.Set<AgentChannelEntity>().ToListAsync());
    }

    [Fact]
    public async Task A_facebook_error_or_a_cancelled_sign_in_leaves_the_link_usable()
    {
        using var fixture = new Fixture();
        var token = TokenOf((await fixture.CreateLinkAsync()).Url);
        fixture.Facebook.AcceptCode = false;
        Assert.Equal(ChannelErrors.FacebookFailed, (await fixture.Service.CompleteLinkAsync(new(token, "fb-code", await fixture.StateAsync(token)), default)).Error);
        fixture.Facebook.AcceptCode = true;
        Assert.Equal(ChannelErrors.NoPages, (await fixture.Service.CompleteLinkAsync(new(token, "fb-code", await fixture.StateAsync(token)), default)).Error);

        fixture.Facebook.Pages.Add(new(ShopPage, "Saigon Bike Rental", ["MESSAGING", "MODERATE"], "page-token-shop"));
        var pages = await fixture.CompleteAsync(token);
        fixture.Facebook.FailRegister = true;
        Assert.Equal(ChannelErrors.WebhookFailed, (await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, ShopPage), default)).Error);
        fixture.Facebook.FailRegister = false;
        fixture.Facebook.FailPages = true;
        Assert.Equal(ChannelErrors.FacebookFailed, (await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, ShopPage), default)).Error);
        fixture.Facebook.FailPages = false;

        Assert.True((await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, ShopPage), default)).IsSuccess);
    }

    [Fact]
    public async Task A_page_answering_for_another_agent_is_refused_without_saying_which()
    {
        using var fixture = new Fixture();
        var elsewhere = new AgentEntity { TenantId = Guid.NewGuid(), Name = "Someone else" };
        fixture.Db.Add(elsewhere);
        fixture.Db.Add(new AgentChannelEntity
        {
            TenantId = elsewhere.TenantId,
            AgentId = elsewhere.Id,
            Kind = ChannelKind.Messenger,
            Name = "Saigon Bike Rental",
            ExternalId = ShopPage,
            ProtectedToken = "p:old",
            WebhookSecret = "s",
            OwnerUserId = Guid.NewGuid()
        });
        await fixture.Db.SaveChangesAsync();
        fixture.Facebook.Pages.Add(new(ShopPage, "Saigon Bike Rental", ["MESSAGING", "MODERATE"], "page-token-shop"));
        var token = TokenOf((await fixture.CreateLinkAsync()).Url);

        var pages = await fixture.CompleteAsync(token);
        Assert.Equal(ChannelConnectReasons.AlreadyConnected, Assert.Single(pages.Pages).ReasonCode);
        var refused = await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, ShopPage), default);
        Assert.Equal(ChannelErrors.AlreadyConnected, refused.Error);
        Assert.DoesNotContain("Someone else", refused.Error!.Message);
        Assert.Empty(fixture.Facebook.Unregistered);
        Assert.Null((await fixture.Db.Set<ChannelConnectLinkEntity>().AsNoTracking().SingleAsync()).UsedAt);
    }

    [Fact]
    public async Task A_reconnect_link_only_takes_the_agents_own_page_and_only_swaps_its_token()
    {
        using var fixture = new Fixture();
        var department = new DepartmentEntity { TenantId = fixture.TenantId, Name = "Front desk" };
        fixture.Db.Add(department);
        await fixture.Db.SaveChangesAsync();
        var pasted = await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("messenger", "old-page-token", ShopPage, department.Id), default);
        Assert.True(pasted.IsSuccess, pasted.Error?.Message);
        await fixture.Service.UpdateAsync(fixture.TenantId, fixture.AgentId, pasted.Value!.Id, new(false, null), default);
        fixture.Db.Add(new ChannelConversationEntity
        {
            TenantId = fixture.TenantId,
            ChannelId = pasted.Value.Id,
            AgentId = fixture.AgentId,
            ExternalUserId = "555",
            LastMessagePreview = "Hi"
        });
        await fixture.Db.SaveChangesAsync();

        fixture.Facebook.Pages.Add(new(ShopPage, "Saigon Bike Rental 2", ["MESSAGING", "MODERATE"], "new-page-token"));
        fixture.Facebook.Pages.Add(new(CafePage, "Bike Cafe", ["MESSAGING", "MODERATE"], "page-token-cafe"));
        var token = TokenOf((await fixture.CreateLinkAsync()).Url);
        Assert.Equal("Bike Rental Page", (await fixture.Service.DescribeLinkAsync(new(token), default)).Value!.ReconnectPageName);

        var pages = await fixture.CompleteAsync(token);
        Assert.Equal(ChannelConnectReasons.NotReconnectPage, pages.Pages.Single(page => page.Id == CafePage).ReasonCode);
        Assert.True(pages.Pages.Single(page => page.Id == ShopPage).Available);
        Assert.Equal(ChannelErrors.PageNotAllowed, (await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, "1999999999"), default)).Error);
        // A Page that passes Facebook's checks but is not this agent's Page.
        Assert.Equal(ChannelErrors.PageMismatch, (await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, CafePage), default)).Error);

        var reconnected = await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, ShopPage), default);
        Assert.True(reconnected.IsSuccess, reconnected.Error?.Message);
        Assert.True(reconnected.Value!.Reconnected);
        var channel = await fixture.Db.Set<AgentChannelEntity>().AsNoTracking().SingleAsync();
        Assert.Equal((pasted.Value.Id, "p:new-page-token", "Saigon Bike Rental 2", false, (Guid?)department.Id),
            (channel.Id, channel.ProtectedToken, channel.Name, channel.IsEnabled, channel.HandoffDepartmentId));
        Assert.Single(await fixture.Db.Set<ChannelConversationEntity>().ToListAsync());
        Assert.Empty(fixture.Facebook.Unregistered);
    }

    [Fact]
    public async Task One_page_per_agent_whether_pasted_or_linked()
    {
        using var fixture = new Fixture();
        var first = await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("messenger", "page-token-1", ShopPage), default);
        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.Equal(ChannelErrors.AgentHasPage, (await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("messenger", "page-token-2", CafePage), default)).Error);

        // The same Page again replaces its token on the same channel.
        var again = await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("messenger", "page-token-3", ShopPage), default);
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Equal(first.Value!.Id, again.Value!.Id);
        Assert.Equal("p:page-token-3", (await fixture.Db.Set<AgentChannelEntity>().AsNoTracking().SingleAsync()).ProtectedToken);

        // Another agent cannot take the Page; a Telegram bot is not limited.
        var other = new AgentEntity { TenantId = fixture.TenantId, Name = "Repairs desk" };
        fixture.Db.Add(other);
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(ChannelErrors.AlreadyConnected, (await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, other.Id,
            new("messenger", "page-token-4", ShopPage), default)).Error);
        Assert.True((await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("telegram", "123456789:AAEbikeRentalTestTokenValue_123", null), default)).IsSuccess);
    }

    [Fact]
    public async Task Two_people_finishing_the_same_link_at_once_connect_one_page()
    {
        var name = Guid.NewGuid().ToString();
        using var fixture = new Fixture(databaseName: name);
        fixture.Facebook.Pages.Add(new(ShopPage, "Saigon Bike Rental", ["MESSAGING", "MODERATE"], "page-token-shop"));
        var token = TokenOf((await fixture.CreateLinkAsync()).Url);
        var pages = await fixture.CompleteAsync(token);

        // While the first request registers the webhook, a second one (its own request scope) finishes.
        using var otherDb = InMemoryAppDb.Create(name);
        var other = fixture.NewService(otherDb);
        Result<ChannelConnectResult>? second = null;
        fixture.Facebook.OnRegister = async () =>
        {
            fixture.Facebook.OnRegister = null;
            second = await other.SelectLinkPageAsync(new(token, pages.Selection, ShopPage), default);
        };
        var first = await fixture.Service.SelectLinkPageAsync(new(token, pages.Selection, ShopPage), default);

        Assert.True(second!.IsSuccess, second.Error?.Message);
        Assert.Equal(ChannelErrors.LinkInvalid, first.Error);
        Assert.Single(await otherDb.Set<AgentChannelEntity>().ToListAsync());
        Assert.Single(await otherDb.Set<NotificationEntity>().ToListAsync());
        // The Page answers for the agent, so it was not unsubscribed.
        Assert.Empty(fixture.Facebook.Unregistered);
    }

    // ---- The Graph API client, against a fake handler ----

    [Fact]
    public async Task The_client_exchanges_the_code_for_a_long_lived_token()
    {
        var handler = new FakeGraph(request =>
        {
            var query = Query(request.RequestUri!);
            return query.ContainsKey("code")
                ? Json(new { access_token = "short-lived" })
                : query["fb_exchange_token"] == "short-lived" && query["grant_type"] == "fb_exchange_token"
                    ? Json(new { access_token = "long-lived" })
                    : new HttpResponseMessage(HttpStatusCode.BadRequest);
        });
        var client = Client(handler);
        Assert.Equal("long-lived", await client.ExchangeFacebookCodeAsync("fb-code", "https://app.bikerental.example/cb", default));
        Assert.All(handler.Seen, uri => Assert.Equal("graph.bikerental.example", uri.Host));
        Assert.Equal("https://app.bikerental.example/cb", Query(handler.Seen[0])["redirect_uri"]);

        var refusing = Client(new FakeGraph(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":{"code":100,"message":"Invalid verification code"}}""")
        }));
        Assert.Null(await refusing.ExchangeFacebookCodeAsync("fb-code", "https://app.bikerental.example/cb", default));
    }

    [Fact]
    public async Task A_refused_send_keeps_the_platform_error_code_but_not_its_message()
    {
        var facebook = Client(new FakeGraph(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":{"code":100,"error_subcode":2018001,"message":"No matching user found for Ana"}}""")
        }));
        var refused = await facebook.SendTextAsync(ChannelKind.Messenger, "page-token", "1234567", "98765", "Hello", default);
        Assert.False(refused.Sent);
        Assert.Equal("HTTP 400, Facebook code 100/2018001", refused.Error);

        var telegram = Client(new FakeGraph(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("""{"ok":false,"error_code":403,"description":"Forbidden: bot was blocked by the user"}""")
        }));
        var blocked = await telegram.SendTextAsync(ChannelKind.Telegram, "123456:" + new string('a', 35), "bot", "42", "Hello", default);
        Assert.Equal("HTTP 403, Telegram code 403", blocked.Error);

        var unreadable = Client(new FakeGraph(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>") }));
        Assert.Equal("HTTP 502", (await unreadable.SendTextAsync(ChannelKind.Messenger, "page-token", "1234567", "98765", "Hello", default)).Error);
    }

    [Fact]
    public async Task The_client_reads_every_page_of_accounts_up_to_the_maximum_and_builds_each_address_itself()
    {
        var all = Enumerable.Range(0, 250).Select(index => new
        {
            id = (2000000000L + index).ToString(),
            name = $"Bike shop {index}",
            tasks = new[] { "MESSAGING", "MODERATE" },
            access_token = $"page-token-{index}"
        }).ToArray();
        var handler = new FakeGraph(request =>
        {
            var query = Query(request.RequestUri!);
            var start = query.TryGetValue("after", out var after) ? int.Parse(after[1..]) : 0;
            var slice = all.Skip(start).Take(100).ToArray();
            var end = start + slice.Length;
            return Json(new
            {
                data = slice,
                // Facebook's own "next" link is never followed.
                paging = end < all.Length
                    ? new { cursors = new { after = $"c{end}" }, next = "https://evil.example/next" }
                    : (object)new { cursors = new { after = "cEnd" } }
            });
        });
        var client = Client(handler);

        var list = await client.ListFacebookPagesAsync("user-token", 500, withTokens: true, default);
        Assert.Equal(250, list!.Pages.Count);
        Assert.False(list.Truncated);
        Assert.Equal(3, handler.Seen.Count);
        Assert.All(handler.Seen, uri => Assert.Equal("graph.bikerental.example", uri.Host));
        Assert.Equal("page-token-249", list.Pages[^1].AccessToken);
        Assert.Equal("Bearer", handler.Authorization[0]!.Scheme);

        var capped = await Client(handler).ListFacebookPagesAsync("user-token", 120, withTokens: false, default);
        Assert.Equal(120, capped!.Pages.Count);
        Assert.True(capped.Truncated);
        Assert.Contains("fields=id,name,tasks&", handler.Seen[^1].ToString());
        Assert.DoesNotContain("access_token", handler.Seen[^1].ToString());
    }

    // ---- Helpers ----

    private static string TokenOf(string url) => Query(new Uri(url))["token"];

    private static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair.Length > 1 ? pair[1] : string.Empty));

    private static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static ChannelPlatformClient Client(FakeGraph handler) =>
        new(new HttpClient(handler), Options.Create(new ChannelOptions
        {
            GraphApiBaseUrl = "https://graph.bikerental.example",
            MessengerAppId = "4455",
            MessengerAppSecret = "app-secret"
        }), NullLogger<ChannelPlatformClient>.Instance);

    private sealed class FakeGraph(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Seen { get; } = [];
        public List<System.Net.Http.Headers.AuthenticationHeaderValue?> Authorization { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request.RequestUri!);
            Authorization.Add(request.Headers.Authorization);
            return Task.FromResult(answer(request));
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ChannelOptions _settings;

        public CoreTestDbContext Db { get; }
        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid OwnerId { get; } = Guid.NewGuid();
        public Guid AgentId { get; }
        public FakeFacebook Facebook { get; } = new();
        public HelpCenterTests.FakeDirectory Directory { get; } = new();
        public RecordingAudit Audit { get; } = new();
        public ManualTime Time { get; } = new();
        public ChannelService Service { get; }

        public Fixture(string? appId = "4455", string? webUrl = "https://app.bikerental.example/", string? configId = null,
            string? databaseName = null)
        {
            Db = InMemoryAppDb.Create(databaseName ?? Guid.NewGuid().ToString());
            Db.Add(new TenantEntity { Id = TenantId, Name = "Bike Rental Co", Slug = "bike-rental" });
            var agent = new AgentEntity { TenantId = TenantId, Name = "Rental desk" };
            AgentId = agent.Id;
            Db.Add(agent);
            Db.Add(new UserEntity { Id = OwnerId, Email = "owner@bikerental.example", FirstName = "Lan" });
            Db.SaveChanges();
            Directory.Handlers.Add(new SupportPerson(OwnerId, "owner@bikerental.example", "Lan"));
            _settings = new ChannelOptions
            {
                PublicApiBaseUrl = "https://api.bikerental.example/",
                PublicWebBaseUrl = webUrl,
                MessengerAppSecret = "messenger-app-secret",
                MessengerVerifyToken = "verify-me",
                MessengerAppId = appId,
                MessengerLoginConfigId = configId,
                FacebookDialogBaseUrl = "https://www.facebook.example/"
            };
            Service = NewService(Db);
        }

        public ChannelService NewService(CoreTestDbContext db) =>
            new(db, Facebook, new AgentChatCommandServiceFactory.TestSecrets(), Options.Create(_settings), new NoResponder(), Directory,
                Audit, Time, NullLogger<ChannelService>.Instance);

        public async Task<ChannelConnectLinkCreated> CreateLinkAsync()
        {
            var result = await Service.CreateLinkAsync(TenantId, OwnerId, AgentId, default);
            Assert.True(result.IsSuccess, result.Error?.Message);
            return result.Value!;
        }

        public async Task<string> StateAsync(string token)
        {
            var start = await Service.StartLinkAsync(new(token), default);
            Assert.True(start.IsSuccess, start.Error?.Message);
            return Query(new Uri(start.Value!.AuthorizeUrl))["state"];
        }

        public async Task<ChannelConnectPages> CompleteAsync(string token)
        {
            var result = await Service.CompleteLinkAsync(new(token, "fb-code", await StateAsync(token)), default);
            Assert.True(result.IsSuccess, result.Error?.Message);
            return result.Value!;
        }

        public void Dispose() => Db.Dispose();
    }

    private sealed class FakeFacebook : IChannelPlatformClient
    {
        public bool AcceptCode { get; set; } = true;
        public bool FailPages { get; set; }
        public bool FailRegister { get; set; }
        public Func<Task>? OnRegister { get; set; }
        public List<FacebookPage> Pages { get; } = [];
        public List<(string Code, string RedirectUri)> Codes { get; } = [];
        public List<string> Registrations { get; } = [];
        public List<string> Unregistered { get; } = [];

        public Task<ChannelAccount?> IdentifyAsync(ChannelKind kind, string token, string? pageId, CancellationToken cancellationToken) =>
            Task.FromResult<ChannelAccount?>(kind == ChannelKind.Telegram ? new("123456789", "@bike_rental_bot") : new(pageId!, "Bike Rental Page"));

        public async Task<string?> RegisterAsync(ChannelKind kind, string token, string externalId, string webhookUrl, string secret,
            CancellationToken cancellationToken)
        {
            if (OnRegister is { } hook) await hook();
            if (FailRegister) return "HTTP 400";
            Registrations.Add(externalId);
            return null;
        }

        public Task UnregisterAsync(ChannelKind kind, string token, string externalId, CancellationToken cancellationToken)
        {
            Unregistered.Add(externalId);
            return Task.CompletedTask;
        }

        public Task<ChannelSendResult> SendTextAsync(ChannelKind kind, string token, string externalId, string recipientId, string text,
            CancellationToken cancellationToken) => Task.FromResult(new ChannelSendResult(true));

        public Task<ChannelDownload> DownloadAsync(ChannelKind kind, string token, ChannelInboundFile file, long maxBytes,
            CancellationToken cancellationToken) => Task.FromResult(ChannelDownload.Failed);

        public Task<ChannelSendResult> SendFileAsync(ChannelKind kind, string token, string externalId, string recipientId,
            ChannelOutboundFile file, CancellationToken cancellationToken) => Task.FromResult(new ChannelSendResult(true));

        public Task<string?> ExchangeFacebookCodeAsync(string code, string redirectUri, CancellationToken cancellationToken)
        {
            Codes.Add((code, redirectUri));
            return Task.FromResult(AcceptCode ? UserToken : null);
        }

        public Task<FacebookPageList?> ListFacebookPagesAsync(string userToken, int max, bool withTokens, CancellationToken cancellationToken) =>
            Task.FromResult(FailPages || userToken != UserToken ? null
                : new FacebookPageList(Pages.Take(max).Select(page => withTokens ? page : page with { AccessToken = null }).ToArray(),
                    Pages.Count > max));
    }

    private sealed class NoResponder : IChannelAgentResponder
    {
        public Task<ChannelAgentReply> ReplyAsync(AgentEntity agent, ChannelReplyContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new ChannelAgentReply("Hello!", false, null));
    }

    private sealed class RecordingAudit : IAuditLogWriter
    {
        public List<AuditLogEntry> Entries { get; } = [];

        public Task WriteAsync(AuditLogEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
