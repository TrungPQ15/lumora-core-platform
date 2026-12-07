using Lumora.Core.Application.Common;
using System.IO.Compression;
using System.Text;
using Lumora.Core.Application.Features.Agents.Sessions;

namespace Lumora.Core.Application.Features.Agents.Plugins;

// Phase 21 (P21-D1, D3): skill packages in the open Agent Skills layout: a folder with SKILL.md (YAML front matter with name and
// description, then the instructions) and any other files the instructions refer to.

/// <summary>One skill found in a source. Error is set when it cannot be imported (the preview shows why).</summary>
public sealed record SkillPackage(
    string Name,
    string Description,
    string Content,
    string? License,
    string Root,
    IReadOnlyList<SkillPackageFile> Files,
    IReadOnlyList<string> Skipped,
    string? Error);

public sealed record SkillPackageFile(string Path, string Content);

/// <summary>Where skills come from: the files (path with '/', bytes) and who publishes them.</summary>
public sealed record SkillPackageSource(string Publisher, IReadOnlyDictionary<string, byte[]> Files);

/// <summary>Why a skill package could not be read: a coded error (SKILL_PACKAGE_*) the web words in the reader's language.</summary>
public sealed class SkillPackageException(string code, string message, params (string Name, object? Value)[] values)
    : Exception(message)
{
    public AppError Error { get; } = AppError.Validation(code, message, values);
}

/// <summary>Reads skill folders from a public GitHub address (Infrastructure).</summary>
public interface ISkillPackageFetcher
{
    Task<SkillPackageSource> FetchGitHubAsync(string url, CancellationToken cancellationToken);
}

public static class SkillPackageLimits
{
    public const int MaxSkillsPerImport = 20;
    public const int MaxFilesPerSkill = 200;
    public const int MaxFileBytes = 256 * 1024;
    public const int MaxSkillBytes = 3 * 1024 * 1024;
    public const int MaxArchiveBytes = 10 * 1024 * 1024;
    public const int MaxArchiveEntries = 2_000;
    public const long MaxUnpackedBytes = 40L * 1024 * 1024;
    public const int MaxPathLength = 300;
}

public static class SkillPackageParser
{
    // Files a skill commonly bundles as text; anything else is checked for text before it is kept.
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".txt", ".py", ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx", ".json", ".yaml", ".yml", ".toml", ".ini",
        ".cfg", ".html", ".htm", ".css", ".csv", ".tsv", ".xml", ".xsd", ".xsl", ".xslt", ".dtd", ".sh", ".bash", ".ps1", ".sql", ".r",
        ".rb", ".go", ".java", ".cs", ".svg", ".tex", ".rst", ".env.example"
    };

    /// <summary>Whether a file with this name is worth downloading as text (or has no extension, like LICENSE).</summary>
    public static bool LooksLikeText(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Length == 0 || TextExtensions.Contains(extension);
    }

    /// <summary>Every folder with a SKILL.md becomes a package; its other files are bundled (text only).</summary>
    public static IReadOnlyList<SkillPackage> Parse(IReadOnlyDictionary<string, byte[]> files)
    {
        var skillFiles = files.Keys.Where(path => string.Equals(Path.GetFileName(path), "SKILL.md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal).ToArray();
        var packages = new List<SkillPackage>();
        foreach (var skillFile in skillFiles.Take(SkillPackageLimits.MaxSkillsPerImport))
        {
            var root = skillFile.Contains('/') ? skillFile[..skillFile.LastIndexOf('/')] : "";
            var prefix = root.Length == 0 ? "" : root + "/";
            // A nested skill folder belongs to its own package, not to this one.
            var nestedRoots = skillFiles.Where(other => other != skillFile && other.StartsWith(prefix, StringComparison.Ordinal))
                .Select(other => other[..other.LastIndexOf('/')] + "/").ToArray();
            packages.Add(Read(skillFile, root, files[skillFile], files
                .Where(entry => entry.Key != skillFile && entry.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                    !nestedRoots.Any(nested => entry.Key.StartsWith(nested, StringComparison.Ordinal)))
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => (entry.Key[prefix.Length..], entry.Value)).ToArray()));
        }
        return packages;
    }

    private static SkillPackage Read(string skillFile, string root, byte[] skillBytes, IReadOnlyList<(string Path, byte[] Bytes)> others)
    {
        var text = Decode(skillBytes);
        if (text is null) return Failed(root, "SKILL.md is not UTF-8 text.");
        var (fields, body) = FrontMatter(text);
        var name = fields.GetValueOrDefault("name")?.Trim() ?? "";
        var description = fields.GetValueOrDefault("description")?.Trim() ?? "";
        var license = fields.GetValueOrDefault("license")?.Trim();
        string? error = null;
        if (!AgentSessionSetupRules.IsSkillName(name))
            error = $"The name '{name}' must use lowercase letters, digits and '-' (at most {AgentSkillDefinition.MaxNameLength}).";
        else if (description.Length is 0 or > AgentSkillDefinition.MaxPackageDescriptionLength)
            error = $"The description must have 1 to {AgentSkillDefinition.MaxPackageDescriptionLength} characters.";
        else if (body.Trim().Length is 0 or > AgentSkillDefinition.MaxPackageContentLength)
            error = $"The instructions must have 1 to {AgentSkillDefinition.MaxPackageContentLength} characters.";

        var kept = new List<SkillPackageFile>();
        var skipped = new List<string>();
        long total = skillBytes.Length;
        foreach (var (path, bytes) in others)
        {
            if (path.Length > SkillPackageLimits.MaxPathLength || bytes.Length > SkillPackageLimits.MaxFileBytes ||
                kept.Count >= SkillPackageLimits.MaxFilesPerSkill || total + bytes.Length > SkillPackageLimits.MaxSkillBytes ||
                Decode(bytes) is not { } content)
            {
                skipped.Add(path);
                continue;
            }
            total += bytes.Length;
            kept.Add(new(path, content));
        }
        return new(name, description, body.Trim(), license is { Length: > 0 } ? license[..Math.Min(license.Length, AgentSkillDefinition.MaxLicenseLength)] : null,
            root, kept, skipped, error);
    }

    private static SkillPackage Failed(string root, string error) => new("", "", "", null, root, [], [], error);

    /// <summary>The YAML front matter's top-level fields (plain, quoted and folded or literal blocks) and the text after it.</summary>
    public static (Dictionary<string, string> Fields, string Body) FrontMatter(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var normalized = text.Replace("\r\n", "\n").TrimStart('﻿');
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal)) return (fields, normalized);
        var end = normalized.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0) return (fields, normalized);
        var lines = normalized[4..end].Split('\n');
        var bodyStart = normalized.IndexOf('\n', end + 4);
        var body = bodyStart < 0 ? "" : normalized[(bodyStart + 1)..];
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line.StartsWith('#')) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (value is ">" or "|" or ">-" or "|-" or ">+" or "|+")
            {
                var block = new List<string>();
                while (index + 1 < lines.Length && (lines[index + 1].Length == 0 || char.IsWhiteSpace(lines[index + 1][0])))
                    block.Add(lines[++index].Trim());
                value = value.StartsWith('>') ? string.Join(" ", block.Where(item => item.Length > 0)) : string.Join("\n", block).Trim();
            }
            else if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\''))
            {
                value = value[0] == '"' ? value[1..^1].Replace("\\\"", "\"").Replace("\\n", "\n") : value[1..^1].Replace("''", "'");
            }
            fields[key] = value;
        }
        return (fields, body);
    }

    /// <summary>UTF-8 text without NUL characters, or null for binary content.</summary>
    public static string? Decode(byte[] bytes)
    {
        if (Array.IndexOf(bytes, (byte)0) >= 0) return null;
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return null; }
    }

    /// <summary>The files of a .zip or .skill archive, refusing unsafe paths and archives that unpack too large.</summary>
    public static IReadOnlyDictionary<string, byte[]> ReadArchive(Stream archive)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        ZipArchive zip;
        try { zip = new ZipArchive(archive, ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw new SkillPackageException("SKILL_PACKAGE_NOT_ZIP", "The file is not a zip archive."); }
        using (zip)
        {
            if (zip.Entries.Count > SkillPackageLimits.MaxArchiveEntries) throw new SkillPackageException("SKILL_PACKAGE_TOO_MANY_FILES", "The archive has too many files.");
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith('/') || entry.Length == 0 && entry.Name.Length == 0) continue;
                var path = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (path.Split('/').Any(part => part is ".." or ".") || path.StartsWith("__MACOSX/", StringComparison.Ordinal) ||
                    Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal))
                    continue;
                // Too large to keep: a NUL byte marks it as not text, so the parser lists it as skipped.
                if (entry.Length > SkillPackageLimits.MaxFileBytes) { files[path] = [0]; continue; }
                total += entry.Length;
                if (total > SkillPackageLimits.MaxUnpackedBytes) throw new SkillPackageException("SKILL_PACKAGE_TOO_LARGE", "The archive unpacks to more than 40 MB.");
                using var stream = entry.Open();
                // The declared size can lie (zip bomb): never read more than it says.
                files[path] = ReadAtMost(stream, entry.Length)
                    ?? throw new SkillPackageException("SKILL_PACKAGE_DAMAGED", "The archive is damaged: a file unpacks larger than it says.");
            }
        }
        return files;
    }

    /// <summary>The stream's bytes when there are at most <paramref name="limit"/>; null when there are more.</summary>
    public static byte[]? ReadAtMost(Stream stream, long limit)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > limit) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
