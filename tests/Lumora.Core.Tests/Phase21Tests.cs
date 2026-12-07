using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Features.Agents.Plugins;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

// Phase 21: skill packages (SKILL.md folders) imported from GitHub or an archive.
public sealed class Phase21Tests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private const string SkillMd = """
        ---
        name: bike-report
        description: >
          Writes the weekly bike rental report.
          Use when asked for rental figures.
        license: "Apache-2.0"
        ---
        # Bike report

        Read references/columns.md, then run scripts/total.py.
        """;

    private static Dictionary<string, byte[]> Files(params (string Path, string Text)[] files) =>
        files.ToDictionary(file => file.Path, file => Encoding.UTF8.GetBytes(file.Text));

    [Fact]
    public void A_folder_with_skill_md_becomes_a_package_with_its_text_files()
    {
        var files = Files(("skills/bike-report/SKILL.md", SkillMd), ("skills/bike-report/references/columns.md", "Date, bikes"),
            ("skills/bike-report/scripts/total.py", "print(1)"), ("skills/bike-report/nested/SKILL.md", "---\nname: nested-one\ndescription: Nested.\n---\nBody"),
            ("skills/bike-report/nested/notes.md", "Nested notes"), ("README.md", "Not a skill"));
        files["skills/bike-report/assets/logo.png"] = [0x89, 0x50, 0x4E, 0x47, 0, 1];

        var packages = SkillPackageParser.Parse(files);

        var report = Assert.Single(packages, package => package.Name == "bike-report");
        Assert.Equal("Writes the weekly bike rental report. Use when asked for rental figures.", report.Description);
        Assert.Equal("Apache-2.0", report.License);
        Assert.StartsWith("# Bike report", report.Content);
        Assert.Equal(["references/columns.md", "scripts/total.py"], report.Files.Select(file => file.Path));
        Assert.Equal(["assets/logo.png"], report.Skipped);
        var nested = Assert.Single(packages, package => package.Name == "nested-one");
        Assert.Equal(["notes.md"], nested.Files.Select(file => file.Path));
        Assert.Null(report.Error);
    }

    [Fact]
    public void Packages_with_bad_names_or_empty_instructions_are_reported_not_imported()
    {
        var bad = SkillPackageParser.Parse(Files(("a/SKILL.md", "---\nname: Bad Name\ndescription: x\n---\nBody")))[0];
        Assert.Contains("lowercase", bad.Error);
        var empty = SkillPackageParser.Parse(Files(("b/SKILL.md", "---\nname: empty\ndescription: x\n---\n  ")))[0];
        Assert.Contains("instructions", empty.Error);
        Assert.Equal(("x", "y z"), (SkillPackageParser.FrontMatter("---\nname: 'x'\ndescription: |\n  y\n  z\n---\n").Fields["name"],
            SkillPackageParser.FrontMatter("---\nname: x\ndescription: >-\n  y\n  z\n---\n").Fields["description"]));
    }

    [Fact]
    public void Archives_skip_unsafe_paths_and_mark_large_files_as_skipped()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, byte[] bytes) { using var entry = zip.CreateEntry(path).Open(); entry.Write(bytes); }
            Add("bike-report/SKILL.md", Encoding.UTF8.GetBytes(SkillMd));
            Add("../evil.md", Encoding.UTF8.GetBytes("x"));
            Add("__MACOSX/bike-report/._SKILL.md", [1]);
            Add("bike-report/big.md", new byte[SkillPackageLimits.MaxFileBytes + 1]);
        }
        buffer.Position = 0;

        var files = SkillPackageParser.ReadArchive(buffer);

        Assert.Equal(["bike-report/SKILL.md", "bike-report/big.md"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["big.md"], SkillPackageParser.Parse(files)[0].Skipped);
        Assert.Throws<SkillPackageException>(() => SkillPackageParser.ReadArchive(new MemoryStream(Encoding.UTF8.GetBytes("not a zip"))));
    }

    [Fact]
    public async Task Importing_creates_a_skills_plugin_and_importing_again_replaces_its_files()
    {
        using var db = InMemoryAppDb.Create();
        var service = Importer(db, new FakeFetcher(Files(("skills/bike-report/SKILL.md", SkillMd), ("skills/bike-report/references/columns.md", "v1"))));

        var preview = (await service.PreviewAsync(TenantId, "https://github.com/acme/skills/tree/main/skills", null, default)).Value!;
        Assert.Equal(("acme", "bike-report", 1, false), (preview.Publisher, preview.Skills[0].Name, preview.Skills[0].FileCount, preview.Skills[0].Exists));

        var imported = Assert.Single((await service.ImportAsync(TenantId, "https://github.com/acme/skills", null, null, default)).Value!);
        Assert.Equal(("bike_report", "acme", "Skills", ""), (imported.Label, imported.Publisher, imported.Category, imported.ServerUrl));
        Assert.Equal("Apache-2.0", Assert.Single(imported.Skills!).License);

        var again = Importer(db, new FakeFetcher(Files(("skills/bike-report/SKILL.md", SkillMd), ("skills/bike-report/references/table.md", "v2"))));
        Assert.True((await again.PreviewAsync(TenantId, "https://github.com/acme/skills", null, default)).Value!.Skills[0].Exists);
        Assert.True((await again.ImportAsync(TenantId, "https://github.com/acme/skills", null, ["bike-report"], default)).IsSuccess);
        Assert.Equal(1, await db.Set<AgentConnectorEntity>().CountAsync());
        Assert.Equal(["references/table.md"], await db.Set<AgentSkillFileEntity>().Select(file => file.Path).ToArrayAsync());

        Assert.False((await again.ImportAsync(TenantId, "https://github.com/acme/skills", null, ["other"], default)).IsSuccess);
        Assert.False((await again.PreviewAsync(TenantId, null, null, default)).IsSuccess);
    }

    [Fact]
    public async Task A_skill_named_like_a_server_plugin_gets_its_own_label()
    {
        using var db = InMemoryAppDb.Create();
        db.Add(new AgentConnectorEntity { TenantId = TenantId, Name = "Bike report API", Label = "bike_report", ServerUrl = "https://bike.example/mcp" });
        await db.SaveChangesAsync();
        var imported = await Importer(db, new FakeFetcher(Files(("SKILL.md", SkillMd)))).ImportAsync(TenantId, "https://github.com/acme/one", null, null, default);
        Assert.Equal("bike_report_skill", Assert.Single(imported.Value!).Label);
    }

    [Fact]
    public async Task Runs_list_a_packages_files_and_the_model_reads_them_with_skills_read_file()
    {
        using var db = InMemoryAppDb.Create();
        await Importer(db, new FakeFetcher(Files(("SKILL.md", SkillMd), ("references/columns.md", "Date, bikes"))))
            .ImportAsync(TenantId, "https://github.com/acme/one", null, null, default);
        var plugin = await db.Set<AgentConnectorEntity>().SingleAsync();
        var set = await AgentChatCommandServiceFactory.Connectors(db).ResolvePluginsAsync(TenantId, [plugin.Id], default);
        var skill = Assert.Single(set.Skills);
        Assert.Equal((plugin.Id, "references/columns.md"), (skill.PluginId, Assert.Single(skill.Files!)));

        var context = new OntologyFunctionContext(TenantId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new(), Skills: set.Skills);
        JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);
        var loaded = await new SkillsLoadFunction().ExecuteAsync(context, Args(new { name = "bike-report" }), default);
        Assert.Contains("- references/columns.md", loaded.ModelContent);

        var reader = new SkillsReadFileFunction(new AgentConnectorRepository(db));
        Assert.True(await reader.IsAvailableAsync(context, default));
        Assert.False(await reader.IsAvailableAsync(context with { Skills = [new("own", "Own.", "Text.")] }, default));
        var read = await reader.ExecuteAsync(context, Args(new { skill = "bike-report", path = "references/columns.md" }), default);
        Assert.Contains("Date, bikes", read.ModelContent);
        Assert.False((await reader.ExecuteAsync(context, Args(new { skill = "bike-report", path = "../../secrets" }), default)).Succeeded);

        var tools = new[]
        {
            new OntologyFunctionTool("skills_load", OntologyFunctionApiNames.SkillsLoad, "Load skill", "", "{}"),
            new OntologyFunctionTool("skills_read_file", OntologyFunctionApiNames.SkillsReadFile, "Read skill file", "", "{}")
        };
        var instructions = AgentRunInstructions.Compose(null, tools)!;
        Assert.Contains("read one with skills_read_file", instructions);
        Assert.Contains("cannot run bundled scripts", instructions);
    }

    [Fact]
    public void Plugin_skills_allow_long_packages_but_agent_skills_keep_their_limits()
    {
        var long_ = new AgentSkillDefinition("big-skill", new string('d', 900), new string('c', 50_000), "MIT");
        Assert.Null(PluginSkillRules.Check([long_]));
        Assert.NotNull(AgentSessionSetupRules.Check(new AgentSessionSetup(Skills: [long_])));
        Assert.NotNull(PluginSkillRules.Check([long_ with { Content = new string('c', AgentSkillDefinition.MaxPackageContentLength + 1) }]));
    }

    private static SkillImportService Importer(CoreTestDbContext db, ISkillPackageFetcher fetcher) =>
        new(new AgentConnectorRepository(db), AgentChatCommandServiceFactory.Connectors(db), new NoUser(), NullLogger<SkillImportService>.Instance, fetcher);

    private sealed class FakeFetcher(Dictionary<string, byte[]> files) : ISkillPackageFetcher
    {
        public Task<SkillPackageSource> FetchGitHubAsync(string url, CancellationToken cancellationToken) =>
            Task.FromResult(new SkillPackageSource(new Uri(url).Segments[1].Trim('/'), files));
    }

    private sealed class NoUser : Lumora.Core.Application.Interfaces.ICurrentUser
    {
        public Lumora.Identity.Platform.Abstractions.Contracts.CurrentUserDescriptor Current => new(false, null, null, null, []);
        public Guid? UserId => null;
        public Guid? TenantId => null;
        public bool IsAuthenticated => false;
        public string? Email => null;
        public IReadOnlyCollection<string> Permissions => [];
    }
}
