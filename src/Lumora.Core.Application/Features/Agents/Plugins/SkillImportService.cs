using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Plugins;

public interface ISkillImportService
{
    Task<Result<SkillPreviewResponse>> PreviewAsync(Guid tenantId, string? gitHubUrl, Stream? archive, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<AgentConnectorResponse>>> ImportAsync(Guid tenantId, string? gitHubUrl, Stream? archive,
        IReadOnlyList<string>? names, CancellationToken cancellationToken);
}

public static class SkillImportErrors
{
    public static readonly AppError SourceRequired = new("SKILL_IMPORT_SOURCE_REQUIRED",
        "Give a GitHub folder address or upload a .zip or .skill file.", ErrorType.Validation);
    public static readonly AppError NothingFound = new("SKILL_IMPORT_NOTHING_FOUND",
        "No folder with a SKILL.md was found there.", ErrorType.Validation);
    public static readonly AppError NothingSelected = new("SKILL_IMPORT_NOTHING_SELECTED",
        "Choose at least one skill that can be imported.", ErrorType.Validation);
    public static AppError Source(string message) => new(ErrorCode.BAD_REQUEST, message, ErrorType.Validation);
}

// Phase 21 (P21-D3): each imported skill becomes a skills-only plugin labelled after it; importing it again replaces its
// instructions and bundled files. Sources: a public GitHub folder (ISkillPackageFetcher) or an uploaded archive.
public sealed class SkillImportService(
    IAgentConnectorRepository connectors,
    IAgentConnectorService plugins,
    ICurrentUser currentUser,
    ILogger<SkillImportService> logger,
    ISkillPackageFetcher? fetcher = null) : ISkillImportService
{
    public const string SkillsCategory = "Skills";
    public const string UploadedPublisher = "Uploaded";

    public async Task<Result<SkillPreviewResponse>> PreviewAsync(Guid tenantId, string? gitHubUrl, Stream? archive,
        CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(gitHubUrl, archive, cancellationToken);
        if (!loaded.IsSuccess) return Result<SkillPreviewResponse>.Failure(loaded.Error!);
        var (publisher, packages) = loaded.Value;
        var existing = await connectors.ListAsync(tenantId, cancellationToken);
        return Result<SkillPreviewResponse>.Success(new(publisher, packages.Select(package => new SkillPreviewItem(
            package.Name.Length > 0 ? package.Name : package.Root, package.Description, package.License, package.Files.Count, package.Skipped,
            package.Error, existing.Any(item => item.Label == Label(package.Name) && item.ServerUrl.Length == 0))).ToArray()));
    }

    public async Task<Result<IReadOnlyList<AgentConnectorResponse>>> ImportAsync(Guid tenantId, string? gitHubUrl, Stream? archive,
        IReadOnlyList<string>? names, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(gitHubUrl, archive, cancellationToken);
        if (!loaded.IsSuccess) return Result<IReadOnlyList<AgentConnectorResponse>>.Failure(loaded.Error!);
        var (publisher, packages) = loaded.Value;
        var chosen = packages.Where(package => package.Error is null && (names is null || names.Contains(package.Name))).ToArray();
        if (chosen.Length == 0) return Result<IReadOnlyList<AgentConnectorResponse>>.Failure(SkillImportErrors.NothingSelected);

        var existing = (await connectors.ListAsync(tenantId, cancellationToken)).ToList();
        var count = existing.Count;
        var imported = new List<Guid>();
        foreach (var package in chosen)
        {
            var label = Label(package.Name);
            var current = existing.FirstOrDefault(item => item.Label == label);
            if (current is not null && current.ServerUrl.Length > 0)
            {
                // The label belongs to a plugin with a server: keep it and give the skill its own.
                label = Free($"{label}_skill", existing.Select(item => item.Label).ToHashSet(StringComparer.Ordinal));
                current = null;
            }
            AgentConnectorEntity plugin;
            if (current is not null)
            {
                plugin = (await connectors.GetAsync(tenantId, current.Id, cancellationToken))!;
            }
            else
            {
                if (count >= AgentConnectorLimits.MaxPerTenant)
                    return Result<IReadOnlyList<AgentConnectorResponse>>.Failure(Lumora.Core.Application.Features.Agents.Errors.AgentConnectorErrors.TooMany);
                plugin = new AgentConnectorEntity { TenantId = tenantId, Label = label, CreatedByUserId = currentUser.UserId, IsEnabled = true };
                await connectors.AddAsync(plugin, cancellationToken);
                existing.Add(plugin);
                count++;
            }
            plugin.Name = package.Name;
            plugin.Description = package.Description.Length > AgentConnectorLimits.MaxDescriptionLength
                ? package.Description[..(AgentConnectorLimits.MaxDescriptionLength - 1)] + "…" : package.Description;
            plugin.Publisher = publisher.Length > 100 ? publisher[..100] : publisher;
            plugin.Category = SkillsCategory;
            plugin.ServerUrl = "";
            plugin.AuthMode = AgentConnectorAuthMode.Shared;
            plugin.Skills = JsonSerializer.SerializeToDocument(
                new[] { new AgentSkillDefinition(package.Name, package.Description, package.Content, package.License) }, AgentSessionSetupJson.Options);
            plugin.UpdatedAt = DateTime.UtcNow;
            await connectors.ReplaceSkillFilesAsync(tenantId, plugin.Id, package.Files.Select(file => new AgentSkillFileEntity
            {
                TenantId = tenantId,
                ConnectorId = plugin.Id,
                SkillName = package.Name,
                Path = file.Path,
                Content = file.Content
            }).ToArray(), cancellationToken);
            imported.Add(plugin.Id);
        }
        await connectors.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Imported {Count} skill packages for tenant {TenantId}.", imported.Count, tenantId);
        var listed = await plugins.ListAsync(tenantId, cancellationToken);
        return Result<IReadOnlyList<AgentConnectorResponse>>.Success(listed.Where(item => imported.Contains(item.Id)).ToArray());
    }

    private async Task<Result<(string Publisher, IReadOnlyList<SkillPackage> Packages)>> LoadAsync(string? gitHubUrl, Stream? archive,
        CancellationToken cancellationToken)
    {
        SkillPackageSource source;
        try
        {
            if (archive is not null) source = new(UploadedPublisher, SkillPackageParser.ReadArchive(archive));
            else if (!string.IsNullOrWhiteSpace(gitHubUrl) && fetcher is not null) source = await fetcher.FetchGitHubAsync(gitHubUrl.Trim(), cancellationToken);
            else return Result<(string, IReadOnlyList<SkillPackage>)>.Failure(SkillImportErrors.SourceRequired);
        }
        catch (SkillPackageException exception)
        {
            return Result<(string, IReadOnlyList<SkillPackage>)>.Failure(exception.Error);
        }
        var packages = SkillPackageParser.Parse(source.Files);
        return packages.Count == 0
            ? Result<(string, IReadOnlyList<SkillPackage>)>.Failure(SkillImportErrors.NothingFound)
            : Result<(string, IReadOnlyList<SkillPackage>)>.Success((source.Publisher, packages));
    }

    /// <summary>A plugin label for a skill name: '-' becomes '_', and it starts with a letter.</summary>
    public static string Label(string skillName)
    {
        var label = skillName.Replace('-', '_');
        if (label.Length == 0 || !char.IsAsciiLetterLower(label[0])) label = "skill_" + label;
        return label.Length > AgentConnectorLimits.MaxLabelLength ? label[..AgentConnectorLimits.MaxLabelLength] : label;
    }

    private static string Free(string label, IReadOnlySet<string> taken)
    {
        var candidate = label.Length > AgentConnectorLimits.MaxLabelLength ? label[..AgentConnectorLimits.MaxLabelLength] : label;
        for (var index = 2; taken.Contains(candidate); index++)
            candidate = $"{label[..Math.Min(label.Length, AgentConnectorLimits.MaxLabelLength - 4)]}_{index}";
        return candidate;
    }
}
