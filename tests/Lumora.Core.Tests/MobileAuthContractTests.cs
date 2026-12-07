using System.Reflection;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Controllers;
using Lumora.Core.Application.Configurations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class MobileAuthContractTests
{
    [Theory]
    [InlineData("mobile", true)]
    [InlineData("MOBILE", true)]
    [InlineData("web", false)]
    [InlineData("", false)]
    public void Mobile_mode_requires_the_platform_header(string platform, bool expected)
    {
        var controller = CreateController();
        controller.Request.Headers[ApiHeaderNames.ClientPlatform] = platform;

        Assert.Equal(expected, IsMobile(controller));
    }

    [Fact]
    public void Browser_origin_keeps_the_cookie_contract_even_with_the_mobile_header()
    {
        var controller = CreateController();
        controller.Request.Headers[ApiHeaderNames.ClientPlatform] = ApiHeaderNames.MobileClientPlatform;
        controller.Request.Headers.Origin = "https://tenant.example.com";
        controller.Request.Headers.Cookie = $"{AuthCookieNames.RefreshToken}=cookie-token";
        controller.Request.Headers[ApiHeaderNames.RefreshToken] = "header-token";

        Assert.False(IsMobile(controller));
        Assert.Equal("cookie-token", ReadRefreshToken(controller));
    }

    [Fact]
    public void Mobile_refresh_token_comes_only_from_the_header()
    {
        var controller = CreateController();
        controller.Request.Headers[ApiHeaderNames.ClientPlatform] = ApiHeaderNames.MobileClientPlatform;
        controller.Request.Headers.Cookie = $"{AuthCookieNames.RefreshToken}=cookie-token";

        Assert.Null(ReadRefreshToken(controller));

        controller.Request.Headers[ApiHeaderNames.RefreshToken] = "header-token";
        Assert.Equal("header-token", ReadRefreshToken(controller));
    }

    [Fact]
    public void Web_refresh_token_ignores_the_mobile_header()
    {
        var controller = CreateController();
        controller.Request.Headers[ApiHeaderNames.RefreshToken] = "header-token";

        Assert.Null(ReadRefreshToken(controller));
    }

    private static AuthController CreateController() => new(
        null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!,
        Options.Create(new JwtOptions()))
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                Request = { Host = new HostString("api.example.com", 5091) }
            }
        }
    };

    private static bool IsMobile(AuthController controller) =>
        (bool)Invoke(controller, "IsMobileClient")!;

    private static string? ReadRefreshToken(AuthController controller) =>
        (string?)Invoke(controller, "ReadRefreshToken");

    private static object? Invoke(AuthController controller, string method) =>
        typeof(AuthController)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(controller, null);
}
