using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Features.Agents.Plugins;

namespace Lumora.Core.Infrastructure.Features.Agents.Plugins;

// Phase 21 (P21-D3): skill folders from a public GitHub repository. Only api.github.com (the repository and its tree) and
// raw.githubusercontent.com (file contents) are called, so an address cannot point Lumora anywhere else. Only folders that
// hold a SKILL.md are downloaded, text-like files only, within the package limits.
public sealed partial class GitHubSkillPackageFetcher(IHttpClientFactory httpClients) : ISkillPackageFetcher
{
    private const int MaxDownloads = 600;

    public async Task<SkillPackageSource> FetchGitHubAsync(string url, CancellationToken cancellationToken)
    {
        var match = GitHubAddress().Match(url.Trim());
        if (!match.Success)
            throw new SkillPackageException("SKILL_GITHUB_ADDRESS_INVALID", "Use a GitHub address such as https://github.com/owner/repository/tree/main/skills/name.");
        var owner = match.Groups["owner"].Value;
        var repository = match.Groups["repo"].Value.EndsWith(".git", StringComparison.Ordinal) ? match.Groups["repo"].Value[..^4] : match.Groups["repo"].Value;
        var reference = match.Groups["ref"].Success ? match.Groups["ref"].Value : null;
        var folder = match.Groups["path"].Success ? Uri.UnescapeDataString(match.Groups["path"].Value).Trim('/') : "";
        if (folder.EndsWith("SKILL.md", StringComparison.OrdinalIgnoreCase)) folder = folder.Contains('/') ? folder[..folder.LastIndexOf('/')] : "";

        reference ??= await DefaultBranchAsync(owner, repository, cancellationToken);
        using var tree = await JsonAsync($"https://api.github.com/repos/{owner}/{repository}/git/trees/{Uri.EscapeDataString(reference)}?recursive=1",
            cancellationToken);
        if (!tree.RootElement.TryGetProperty("tree", out var entries) || entries.ValueKind != JsonValueKind.Array)
            throw new SkillPackageException("SKILL_GITHUB_LIST_FAILED", "The repository's files could not be listed.");
        var prefix = folder.Length == 0 ? "" : folder + "/";
        var blobs = entries.EnumerateArray()
            .Where(entry => entry.GetProperty("type").GetString() == "blob")
            .Select(entry => (Path: entry.GetProperty("path").GetString() ?? "",
                Size: entry.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes) ? bytes : 0))
            .Where(entry => entry.Path == folder || entry.Path.StartsWith(prefix, StringComparison.Ordinal))
            .ToArray();
        var roots = blobs.Where(entry => string.Equals(System.IO.Path.GetFileName(entry.Path), "SKILL.md", StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Path.Contains('/') ? entry.Path[..(entry.Path.LastIndexOf('/') + 1)] : "")
            .Take(SkillPackageLimits.MaxSkillsPerImport).ToArray();
        if (roots.Length == 0) throw new SkillPackageException("SKILL_GITHUB_NOTHING_FOUND", "No folder with a SKILL.md was found there.");

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var downloads = 0;
        foreach (var blob in blobs.Where(entry => roots.Any(root => entry.Path.StartsWith(root, StringComparison.Ordinal))))
        {
            var relative = folder.Length == 0 ? blob.Path : blob.Path[prefix.Length..];
            var isSkillFile = string.Equals(System.IO.Path.GetFileName(blob.Path), "SKILL.md", StringComparison.OrdinalIgnoreCase);
            // Binary or oversized files are listed as skipped without downloading them.
            if (!isSkillFile && (!SkillPackageParser.LooksLikeText(blob.Path) || blob.Size > SkillPackageLimits.MaxFileBytes))
            {
                files[relative] = [0];
                continue;
            }
            if (++downloads > MaxDownloads) throw new SkillPackageException("SKILL_GITHUB_TOO_MANY_FILES", "The folder has too many files; choose one skill's folder.");
            var path = string.Join("/", blob.Path.Split('/').Select(Uri.EscapeDataString));
            files[relative] = await BytesAsync($"https://raw.githubusercontent.com/{owner}/{repository}/{Uri.EscapeDataString(reference)}/{path}",
                cancellationToken);
        }
        return new(owner, files);
    }

    private async Task<string> DefaultBranchAsync(string owner, string repository, CancellationToken cancellationToken)
    {
        using var repo = await JsonAsync($"https://api.github.com/repos/{owner}/{repository}", cancellationToken);
        return repo.RootElement.TryGetProperty("default_branch", out var branch) && branch.GetString() is { Length: > 0 } name
            ? name : "main";
    }

    private async Task<JsonDocument> JsonAsync(string url, CancellationToken cancellationToken)
    {
        var bytes = await BytesAsync(url, cancellationToken, json: true);
        try { return JsonDocument.Parse(bytes); }
        catch (JsonException) { throw new SkillPackageException("SKILL_GITHUB_BAD_RESPONSE", "GitHub answered with something other than JSON."); }
    }

    private async Task<byte[]> BytesAsync(string url, CancellationToken cancellationToken, bool json = false)
    {
        using var client = httpClients.CreateClient(McpOAuthHttpClient.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Lumora", "1.0"));
        if (json) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        HttpResponseMessage response;
        try { response = await client.SendAsync(request, cancellationToken); }
        catch (HttpRequestException) { throw new SkillPackageException("SKILL_GITHUB_UNREACHABLE", "GitHub could not be reached."); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new SkillPackageException("SKILL_GITHUB_TIMEOUT", "GitHub did not answer in time."); }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound) throw new SkillPackageException("SKILL_GITHUB_NOT_FOUND", "That repository, branch or folder was not found (or it is private).");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new SkillPackageException("SKILL_GITHUB_RATE_LIMITED", "GitHub limits how often it can be read without signing in. Try again in an hour, or upload a .zip.");
            if (!response.IsSuccessStatusCode) throw new SkillPackageException("SKILL_GITHUB_REFUSED", $"GitHub refused the request ({(int)response.StatusCode}).",
                ("status", (int)response.StatusCode));
            if (response.Content.Headers.ContentLength > SkillPackageLimits.MaxArchiveBytes) throw new SkillPackageException("SKILL_GITHUB_FILE_TOO_LARGE", "A file is too large.");
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
    }

    // https://github.com/{owner}/{repo}[/tree|blob/{ref}[/{path}]]
    [GeneratedRegex(@"^https://github\.com/(?<owner>[A-Za-z0-9-]{1,39})/(?<repo>[A-Za-z0-9._-]{1,100})(?:/(?:tree|blob)/(?<ref>[A-Za-z0-9._-]{1,100})(?:/(?<path>[^?#]*))?)?/?(?:[?#].*)?$")]
    private static partial Regex GitHubAddress();
}
