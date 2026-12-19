using System.Net;
using System.Text;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Features.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>2026-12-19: downloading customers' files from Telegram and Messenger, and sending files back.</summary>
public sealed class ChannelPlatformFileTests
{
    private const string Token = "123456789:AAEbikeRentalTestTokenValue_123";
    private static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4];

    [Fact]
    public async Task A_telegram_file_is_found_by_its_id_then_downloaded()
    {
        var http = new StubHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/getFile", StringComparison.Ordinal)
            ? Json("""{"ok":true,"result":{"file_id":"abc","file_size":12,"file_path":"photos/file_1.png"}}""")
            : Bytes(Png, "image/png"));
        var download = await Client(http).DownloadAsync(ChannelKind.Telegram, Token,
            new(ChannelFileKinds.Photo, "abc", null, null, 12), 1_000, default);

        Assert.Equal((ChannelAttachmentStatus.Ready, "image/png"), (download.Status, download.ContentType));
        Assert.Equal(Png, download.Bytes);
        Assert.Equal($"https://api.telegram.org/file/bot{Token}/photos/file_1.png", http.Requests[^1].RequestUri!.ToString());
        Assert.Contains("\"file_id\":\"abc\"", http.Bodies[0]);
    }

    [Fact]
    public async Task Files_over_the_limit_are_not_kept()
    {
        var telegram = new StubHandler(_ => Json("""{"ok":true,"result":{"file_path":"documents/big.pdf","file_size":5000}}"""));
        Assert.Equal(ChannelAttachmentStatus.TooLarge, (await Client(telegram).DownloadAsync(ChannelKind.Telegram, Token,
            new(ChannelFileKinds.File, "big", "big.pdf", null, null), 1_000, default)).Status);
        Assert.Single(telegram.Requests);

        // A size the app did not announce is enforced while reading.
        var messenger = new StubHandler(_ => Bytes(new byte[2_000], "application/pdf", announceLength: false));
        Assert.Equal(ChannelAttachmentStatus.TooLarge, (await Client(messenger).DownloadAsync(ChannelKind.Messenger, "page-token",
            new(ChannelFileKinds.File, "https://cdn.fbsbx.com/v/t59/big.pdf", "big.pdf", null, null), 1_000, default)).Status);
    }

    [Theory]
    [InlineData("https://scontent.xx.fbcdn.net/v/t1.15752-9/photo.jpg?oh=1", true)]
    [InlineData("https://cdn.fbsbx.com/v/t59.2708-21/file.pdf", true)]
    [InlineData("http://scontent.xx.fbcdn.net/photo.jpg", false)]
    [InlineData("https://fbcdn.net.attacker.example/photo.jpg", false)]
    [InlineData("https://169.254.169.254/latest/meta-data", false)]
    [InlineData("https://scontent.xx.fbcdn.net:8443/photo.jpg", false)]
    public async Task Messenger_files_are_only_downloaded_from_meta_file_hosts(string url, bool allowed)
    {
        var http = new StubHandler(_ => Bytes(Png, "image/jpeg"));
        var download = await Client(http).DownloadAsync(ChannelKind.Messenger, "page-token",
            new(ChannelFileKinds.Photo, url, null, null, null), 1_000, default);

        Assert.Equal(allowed ? ChannelAttachmentStatus.Ready : ChannelAttachmentStatus.Failed, download.Status);
        Assert.Equal(allowed ? 1 : 0, http.Requests.Count);
        // The Page token never goes to the file host.
        Assert.All(http.Requests, request => Assert.Null(request.Headers.Authorization));
    }

    [Fact]
    public async Task A_photo_goes_to_telegram_as_a_photo_and_other_files_as_documents()
    {
        var http = new StubHandler(_ => Json("""{"ok":true}"""));
        var client = Client(http);
        Assert.True((await client.SendFileAsync(ChannelKind.Telegram, Token, "123456789", "777",
            new(Png, "map.png", "image/png"), default)).Sent);
        Assert.True((await client.SendFileAsync(ChannelKind.Telegram, Token, "123456789", "777",
            new("%PDF-1.7"u8.ToArray(), "quote.pdf", "application/pdf"), default)).Sent);

        Assert.EndsWith("/sendPhoto", http.Requests[0].RequestUri!.AbsolutePath);
        Assert.Contains("name=photo; filename=map.png", http.Bodies[0]);
        Assert.Contains("name=chat_id", http.Bodies[0]);
        Assert.EndsWith("/sendDocument", http.Requests[1].RequestUri!.AbsolutePath);
        Assert.Contains("name=document; filename=quote.pdf", http.Bodies[1]);
    }

    [Fact]
    public async Task A_messenger_file_is_marked_as_lumoras_and_a_refusal_keeps_facebooks_code()
    {
        var http = new StubHandler(_ => Json("""{"recipient_id":"555","message_id":"m1"}"""));
        Assert.True((await Client(http).SendFileAsync(ChannelKind.Messenger, "page-token", "1234567890", "555",
            new("%PDF-1.7"u8.ToArray(), "quote.pdf", "application/pdf"), default)).Sent);
        var request = http.Requests.Single();
        Assert.Equal("https://graph.facebook.com/v26.0/1234567890/messages", request.RequestUri!.ToString());
        Assert.Equal("page-token", request.Headers.Authorization!.Parameter);
        Assert.Contains("\"metadata\":\"lumora\"", http.Bodies[0]);
        Assert.Contains("\"type\":\"file\"", http.Bodies[0]);
        Assert.Contains("name=filedata; filename=quote.pdf", http.Bodies[0]);

        var refused = new StubHandler(_ => Json("""{"error":{"code":10,"error_subcode":2018278,"message":"outside window"}}""",
            HttpStatusCode.BadRequest));
        var result = await Client(refused).SendFileAsync(ChannelKind.Messenger, "page-token", "1234567890", "555",
            new(Png, "map.png", "image/png"), default);
        Assert.Equal((false, "HTTP 400, Facebook code 10/2018278"), (result.Sent, result.Error));
    }

    private static ChannelPlatformClient Client(StubHandler handler) =>
        new(new HttpClient(handler), Options.Create(new ChannelOptions()), NullLogger<ChannelPlatformClient>.Instance);

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Bytes(byte[] bytes, string type, bool announceLength = true)
    {
        HttpContent content = announceLength ? new ByteArrayContent(bytes) : new StreamContent(new UnannouncedStream(bytes));
        content.Headers.ContentType = new(type);
        return new(HttpStatusCode.OK) { Content = content };
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            return respond(request);
        }
    }

    // A response body whose length is not known in advance.
    private sealed class UnannouncedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
