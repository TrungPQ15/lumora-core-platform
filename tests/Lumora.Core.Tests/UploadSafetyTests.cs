using System.Net;
using System.Text;
using Lumora.Core.Application.Features.Agents.Plugins;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Shared.Network;
using Lumora.Core.Infrastructure.Features.Shared.Network;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Upload and outbound-call hardening (2026-12-06 audit).</summary>
public sealed class UploadSafetyTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.20.0.1")]
    [InlineData("192.168.1.10")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:10.0.0.1")]
    public void Private_and_special_addresses_are_not_public(string address) =>
        Assert.False(NetworkAddresses.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("20.42.65.92")]
    [InlineData("2606:4700:4700::1111")]
    public void Internet_addresses_are_public(string address) =>
        Assert.True(NetworkAddresses.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("https://169.254.169.254/latest/meta-data", false)]
    [InlineData("https://[::ffff:192.168.0.1]/mcp", false)]
    [InlineData("https://mcp.example.com/mcp", true)]
    public void Plugin_addresses_use_the_same_rule(string url, bool expected) =>
        Assert.Equal(expected, AgentConnectorService.IsPublicHttpsUrl(url));

    [Fact]
    public async Task Outbound_client_refuses_a_private_address_before_connecting()
    {
        using var client = new HttpClient(PublicNetworkHandler.Create(allowPrivateNetworks: false));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://127.0.0.1:9/"));
        Assert.Contains(PublicNetworkHandler.RefusedMessage, error.Message + error.InnerException?.Message);
    }

    [Fact]
    public void Archive_entry_larger_than_it_says_is_refused()
    {
        var bytes = new byte[1000];
        Assert.Null(SkillPackageParser.ReadAtMost(new MemoryStream(bytes), 999));
        Assert.Equal(1000, SkillPackageParser.ReadAtMost(new MemoryStream(bytes), 1000)!.Length);
    }

    [Theory]
    [InlineData("notes.txt", "text/plain", "hello", true)]
    [InlineData("guide.md", "text/markdown", "# Bikes", true)]
    [InlineData("page.html", "text/plain", "<script>alert(1)</script>", false)]   // wrong extension for the type
    [InlineData("fake.pdf", "application/pdf", "not a pdf", false)]              // bytes are not a PDF
    [InlineData("real.pdf", "application/pdf", "%PDF-1.7 body", true)]
    [InlineData("doc.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "plain text", false)]
    [InlineData("menu.csv", "text/csv", "Dish,Price", true)]
    [InlineData("menu.json", "application/json", "{\"dish\":\"pho\"}", true)]
    [InlineData("guide.markdown", "text/markdown", "# Bikes", true)]
    [InlineData("menu.jpg", "image/jpeg", "not an image", false)]                 // bytes are not a JPEG
    [InlineData("slides.pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation", "plain text", false)]
    public void Knowledge_files_must_be_what_they_say(string name, string type, string content, bool expected) =>
        Assert.Equal(expected, AgentKnowledgeFileCommandService.MatchesContent(name, type, Encoding.UTF8.GetBytes(content)));

    [Theory]
    [InlineData("guide.md", "", "text/markdown")]                          // Safari on iPhone sends no type
    [InlineData("guide.md", "application/octet-stream", "text/markdown")]
    [InlineData("Guide.MD", "text/x-markdown", "text/markdown")]
    [InlineData("notes.txt", "text/plain; charset=utf-8", "text/plain")]
    [InlineData("report.pdf", "application/octet-stream", "application/pdf")]
    [InlineData("page.html", "text/html; charset=utf-8", "text/html")]     // not a knowledge type: still refused
    [InlineData("archive", "application/zip", "application/zip")]
    [InlineData("menu.JPG", "", "image/jpeg")]
    [InlineData("menu.jpeg", "image/jpeg", "image/jpeg")]
    [InlineData("menu.webp", "", "image/webp")]
    [InlineData("prices.xlsx", "application/octet-stream", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("prices.csv", "application/vnd.ms-excel", "text/csv")]                     // Windows reports CSV as Excel
    [InlineData("slides.pptx", "", "application/vnd.openxmlformats-officedocument.presentationml.presentation")]
    [InlineData("data.json", "", "application/json")]
    public void Knowledge_upload_type_follows_the_extension(string name, string declared, string expected) =>
        Assert.Equal(expected, AgentKnowledgeFileCommandService.ContentTypeFor(name, declared));
}
