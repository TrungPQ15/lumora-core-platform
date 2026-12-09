using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Lumora.Core.Api.Controllers;
using Lumora.Core.Api.Features.Auth.ExternalSignIn;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Configurations;
using Lumora.Core.Application.Features.Auth.Contracts;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Services;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>
/// The whole browser round trip through the real Google handler, with Google's token and user-info
/// endpoints answered locally: start → provider → callback → complete → ticket exchange.
/// </summary>
public sealed class ExternalSignInHttpTests
{
    private const string WebOrigin = "http://localhost:3000";
    private const string Verifier = "synthetic-verifier-0123456789-abcdefghijklmnopqrstuvwxyz";

    [Fact]
    public async Task Only_configured_providers_are_listed_and_started()
    {
        using var host = await Server(_ => { });
        using var client = host.GetTestClient();

        var providers = await client.GetFromJsonAsync<ExternalProvidersResponse>("/api/auth/external/providers");
        Assert.Equal(["google"], providers!.Providers);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Start("facebook", $"{WebOrigin}/login"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Start("google", "https://evil.example.com/login"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Start("google", $"{WebOrigin}/login", challenge: "short"))).StatusCode);
    }

    [Fact]
    public async Task Google_round_trip_returns_a_ticket_that_only_the_verifier_can_exchange()
    {
        ExternalLoginInfo? resolved = null;
        using var host = await Server(login => resolved = login);
        using var client = host.GetTestClient();

        var start = await client.GetAsync(Start("google", $"{WebOrigin}/login?next=%2Fdashboard"));
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var authorize = start.Headers.Location!;
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth", authorize.ToString());
        var authorizeQuery = QueryHelpers.ParseQuery(authorize.Query);
        Assert.Equal("http://localhost/api/auth/external/callback/google", authorizeQuery["redirect_uri"].ToString());
        Assert.Equal("S256", authorizeQuery["code_challenge_method"].ToString());

        var callback = new HttpRequestMessage(HttpMethod.Get,
            $"/api/auth/external/callback/google?code=synthetic-code&state={Uri.EscapeDataString(authorizeQuery["state"]!)}");
        ForwardCookies(start, callback);
        var callbackResponse = await client.SendAsync(callback);
        Assert.Equal(HttpStatusCode.Redirect, callbackResponse.StatusCode);
        Assert.Equal("/api/auth/external/google/complete", callbackResponse.Headers.Location!.OriginalString);

        var complete = new HttpRequestMessage(HttpMethod.Get, "/api/auth/external/google/complete");
        ForwardCookies(callbackResponse, complete);
        var completeResponse = await client.SendAsync(complete);
        Assert.Equal(HttpStatusCode.Redirect, completeResponse.StatusCode);
        var back = completeResponse.Headers.Location!.ToString();
        Assert.StartsWith($"{WebOrigin}/login?next=%2Fdashboard#ticket=", back);
        var ticket = Uri.UnescapeDataString(back[(back.IndexOf("#ticket=", StringComparison.Ordinal) + 8)..]);

        var stolen = await client.PostAsJsonAsync("/api/auth/external/exchange",
            new ExternalTicketRequest(ticket, Verifier.Replace('a', 'b')));
        Assert.Equal(HttpStatusCode.Unauthorized, stolen.StatusCode);
        Assert.Null(resolved);

        var exchange = await client.PostAsJsonAsync("/api/auth/external/exchange", new ExternalTicketRequest(ticket, Verifier));
        Assert.Equal(HttpStatusCode.OK, exchange.StatusCode);
        var body = await exchange.Content.ReadFromJsonAsync<ExternalEmailVerificationResponse>();
        Assert.Equal(new ExternalEmailVerificationResponse(true, "person@example.com"), body);
        Assert.Equal(new ExternalLoginInfo("google", "google-subject", "person@example.com", true, "Synthetic", "Person", "Synthetic Person"), resolved);

        var replay = await client.PostAsJsonAsync("/api/auth/external/exchange", new ExternalTicketRequest(ticket, Verifier));
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
    }

    [Fact]
    public async Task Cancelling_at_the_provider_returns_to_the_client_with_an_error()
    {
        using var host = await Server(_ => { });
        using var client = host.GetTestClient();
        var start = await client.GetAsync(Start("google", $"{WebOrigin}/login"));
        var state = QueryHelpers.ParseQuery(start.Headers.Location!.Query)["state"].ToString();

        var callback = new HttpRequestMessage(HttpMethod.Get,
            $"/api/auth/external/callback/google?error=access_denied&state={Uri.EscapeDataString(state)}");
        ForwardCookies(start, callback);
        var response = await client.SendAsync(callback);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"{WebOrigin}/login#externalError=cancelled", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Through_the_web_host_the_provider_calls_back_to_the_web_host_and_other_hosts_are_ignored()
    {
        using var host = await Server(_ => { });
        using var client = host.GetTestClient();

        string CallbackOf(HttpResponseMessage response) =>
            QueryHelpers.ParseQuery(response.Headers.Location!.Query)["redirect_uri"].ToString();

        var direct = await client.GetAsync(Start("google", $"{WebOrigin}/login"));
        Assert.Equal("http://localhost/api/auth/external/callback/google", CallbackOf(direct));

        using var viaWeb = new HttpRequestMessage(HttpMethod.Get, Start("google", $"{WebOrigin}/login"));
        viaWeb.Headers.Add("X-Forwarded-Host", "localhost:3000");
        Assert.Equal("http://localhost:3000/api/auth/external/callback/google", CallbackOf(await client.SendAsync(viaWeb)));

        using var spoofed = new HttpRequestMessage(HttpMethod.Get, Start("google", $"{WebOrigin}/login"));
        spoofed.Headers.Add("X-Forwarded-Host", "evil.example.com");
        Assert.Equal("http://localhost/api/auth/external/callback/google", CallbackOf(await client.SendAsync(spoofed)));
    }

    private static string Start(string provider, string returnUrl, string? challenge = null) =>
        $"/api/auth/external/{provider}/start?mode=signin&returnUrl={Uri.EscapeDataString(returnUrl)}" +
        $"&codeChallenge={challenge ?? ExternalSignInTicketProtector.ChallengeFor(Verifier)}";

    private static void ForwardCookies(HttpResponseMessage from, HttpRequestMessage to)
    {
        if (!from.Headers.TryGetValues("Set-Cookie", out var cookies)) return;
        to.Headers.Add("Cookie", string.Join("; ", cookies.Select(cookie => cookie.Split(';')[0])));
    }

    private static Task<IHost> Server(Action<ExternalLoginInfo> onResolve) =>
        new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices((context, services) =>
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cors:AllowedOrigins:0"] = WebOrigin,
                ["ExternalAuth:Google:ClientId"] = "synthetic-client",
                ["ExternalAuth:Google:ClientSecret"] = "synthetic-secret",
            }).Build();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddLogging();
            services.AddDataProtection();
            services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly);
            services.AddAuthorization();
            services.AddLumoraExternalSignIn(configuration);
            services.PostConfigure<GoogleOptions>(GoogleDefaults.AuthenticationScheme,
                // The handler's HttpClient already exists by now, so replace it: nothing leaves the test.
                options => options.Backchannel = new HttpClient(new FakeGoogle()));

            services.AddSingleton(Stub<IExternalLoginService>((method, args) =>
            {
                Assert.Equal(nameof(IExternalLoginService.SignInAsync), method.Name);
                var login = (ExternalLoginInfo)args![0]!;
                onResolve(login);
                return Task.FromResult(Result<ExternalSignInResolution>.Success(ExternalSignInResolution.VerifyEmail(login.Email!)));
            }));
            services.AddSingleton(Stub<ICurrentUser>((method, _) => method.Name == "get_UserId" ? null : throw new NotSupportedException(method.Name)));
            foreach (var unused in new[]
            {
                typeof(IUserService), typeof(IRefreshTokenService), typeof(IJwtTokenService), typeof(IUserAccessService),
                typeof(IUserQueryService), typeof(ITenantMembershipService), typeof(ITenantAuthenticationService),
                typeof(IPublicTenantSignupService), typeof(ITwoFactorService), typeof(IDeviceSessionService),
                typeof(IUserInvitationService)
            })
                services.AddSingleton(unused, _ => Unused(unused));
            services.AddSingleton(Options.Create(new JwtOptions()));
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseMiddleware<ExternalSignInPublicHostMiddleware>();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).StartAsync();

    /// <summary>Google's token and v3 user-info endpoints.</summary>
    private sealed class FakeGoogle : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Contains(request.RequestUri!.Host, new[] { "oauth2.googleapis.com", "www.googleapis.com" });
            object body = request.RequestUri!.Host == "oauth2.googleapis.com"
                ? new { access_token = "synthetic-access", token_type = "Bearer", expires_in = 3600 }
                : new
                {
                    sub = "google-subject",
                    email = "person@example.com",
                    email_verified = true,
                    name = "Synthetic Person",
                    given_name = "Synthetic",
                    family_name = "Person"
                };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            });
        }
    }

    private static object Unused(Type type) =>
        typeof(ExternalSignInHttpTests).GetMethod(nameof(Stub), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(type)
            .Invoke(null, [new Func<MethodInfo, object?[]?, object?>((method, _) => throw new NotSupportedException(method.Name))])!;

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
