using System.Reflection;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Controllers;
using Lumora.Core.Application.Configurations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class AuthOriginHeaderTests
{
    [Theory]
    [InlineData("http://localhost:3000")]
    [InlineData("https://tenant.example.com")]
    [InlineData("")]
    [InlineData("not a valid host")]
    public void Explicit_origin_url_is_passed_to_tenant_validation_without_fallback(string originUrl)
    {
        var controller = CreateController();
        controller.Request.Headers[ApiHeaderNames.OriginUrl] = originUrl;
        controller.Request.Headers.Origin = "https://legacy.example.com";

        Assert.Equal(originUrl, GetHost(controller));
    }

    [Fact]
    public void Missing_header_preserves_origin_then_request_host_fallback()
    {
        var controller = CreateController();
        controller.Request.Headers.Origin = "https://legacy.example.com";
        Assert.Equal("https://legacy.example.com", GetHost(controller));
        controller.Request.Headers.Remove("Origin");
        Assert.Equal("api.example.com", GetHost(controller));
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

    private static string GetHost(AuthController controller) =>
        (string)typeof(AuthController)
            .GetMethod("GetAuthenticationHost", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(controller, null)!;
}
