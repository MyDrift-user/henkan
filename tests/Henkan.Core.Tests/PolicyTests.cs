using System.Text.Json;
using System.Text.RegularExpressions;
using Henkan.Core.Presets;
using Henkan.Core.Settings;

namespace Henkan.Core.Tests;

public sealed partial class PolicyTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "henkan-policy-" + Guid.NewGuid().ToString("n"));

    public PolicyTests() => Directory.CreateDirectory(this.folder);

    public void Dispose() => Directory.Delete(this.folder, recursive: true);

    private static string Definitions(string file)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);

        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "PolicyDefinitions")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir.FullName, "PolicyDefinitions", file));
    }

    private static IEnumerable<string> AllNames =>
        Policy.Values.Select(v => v.Name).Concat(Policy.Locks).Append(Policy.MenuEntriesValue);

    [Fact]
    public void TheTemplatesOfferEveryValueAsFixedAndAsDefault()
    {
        string admx = Definitions("Henkan.admx");

        foreach (string name in Policy.Values.Select(v => v.Name).Append(Policy.MenuEntriesValue))
        {
            Assert.True(admx.Contains($"name=\"Fixed_{name}\"", StringComparison.Ordinal), $"no fixed policy for {name}");
            Assert.True(admx.Contains($"name=\"Rec_{name}\"", StringComparison.Ordinal), $"no default policy for {name}");
        }

        foreach (string name in Policy.Locks)
        {
            Assert.True(admx.Contains($"<policy name=\"{name}\"", StringComparison.Ordinal), $"no policy for {name}");
        }
    }

    [Fact]
    public void TheTemplatesNameEverythingTheyUseInEveryLanguage()
    {
        string admx = Definitions("Henkan.admx");

        foreach (string language in new[] { "en-US", "de-DE", "it-IT" })
        {
            string adml = Definitions(Path.Combine(language, "Henkan.adml"));

            foreach (Match used in UsedResource().Matches(admx))
            {
                string kind = used.Groups[1].Value;
                string id = used.Groups[2].Value;
                Assert.True(adml.Contains($"<{kind} id=\"{id}\"", StringComparison.Ordinal), $"{language} has no {kind} {id}");
            }
        }
    }

    [Fact]
    public void TheAdminGuideListsEveryValue()
    {
        string guide = Definitions("README.txt");

        foreach (string name in AllNames)
        {
            Assert.True(guide.Contains(name, StringComparison.Ordinal), $"PolicyDefinitions/README.txt does not mention {name}");
        }
    }

    [Fact]
    public void ValuesThatMakeNoSenseAreIgnored()
    {
        Policy policy = Policy.Build(
            name => name switch
            {
                "Theme" => 9,
                "MaxParallelConversions" => 0,
                "ProgressDelay" => "250",
                "WriteJobLogs" => 5,
                "DefaultOutputPath" => "   ",
                _ => null,
            },
            _ => null);

        Assert.False(policy.IsFixed("theme"));
        Assert.False(policy.IsFixed("maxParallelConversions"));
        Assert.False(policy.IsFixed("defaultOutputPathTemplate"));
        Assert.Equal(250, (int?)policy.Fixed["progressDelayMilliseconds"]);
        Assert.True((bool?)policy.Fixed["writeJobLogs"]);
    }

    [Fact]
    public void ToolPathsReadFromLinesOrPipes()
    {
        Policy policy = Policy.Build(name => name == "ToolPaths" ? "ffmpeg=C:\\a.exe | nonsense | gs = C:\\b.exe" : null, _ => null);

        Assert.True(policy.IsToolPathFixed("ffmpeg"));
        Assert.True(policy.IsToolPathFixed("gs"));
        Assert.Equal("C:\\b.exe", (string?)policy.Fixed["toolPaths"]!["gs"]);
    }

    private string WriteEntries(string name, params Preset[] entries)
    {
        string file = Path.Combine(this.folder, name);
        File.WriteAllText(file, JsonSerializer.Serialize(entries, JsonDefaults.Options));
        return file;
    }

    [Fact]
    public void ManagedEntriesAreShownLockedAndNeverSaved()
    {
        string file = this.WriteEntries("managed.json", Preset.Create("Company PDF", "pipeline/text-pdf"));
        Policy policy = Policy.Build(name => name == Policy.MenuEntriesValue ? file : null, _ => null);

        var store = new PresetStore(Path.Combine(this.folder, "presets.json"), () => policy);
        store.Load();

        Preset managed = Assert.Single(store.Presets, p => p.IsManaged);
        Assert.Equal("Company PDF", managed.Name);
        Assert.StartsWith(PresetStore.ManagedIdPrefix, managed.Id);
        Assert.Same(managed, store.Find(managed.Id));

        store.Save(store.Presets);

        string saved = File.ReadAllText(Path.Combine(this.folder, "presets.json"));
        Assert.DoesNotContain("Company PDF", saved);
    }

    [Fact]
    public void WithOwnEntriesLockedOnlyTheManagedOnesAreUsedAndTheOwnFileIsLeftAlone()
    {
        string file = this.WriteEntries("managed.json", Preset.Create("Company PDF", "pipeline/text-pdf"));
        Policy policy = Policy.Build(name => name switch { "MenuEntries" => file, "DisableOwnMenuEntries" => 1, _ => null }, _ => null);
        string own = Path.Combine(this.folder, "presets.json");

        var store = new PresetStore(own, () => policy);
        store.Load();
        string before = File.ReadAllText(own);

        Assert.True(store.OwnLocked);
        Assert.All(store.Presets, p => Assert.True(p.IsManaged));

        store.Save([]);
        Assert.Equal(before, File.ReadAllText(own));
    }

    [Fact]
    public void DefaultEntriesAreAddedOnceAndStayDeletedWhenDeleted()
    {
        string file = this.WriteEntries("defaults.json", Preset.Create("Scan to PDF", "imagemagick/pdf-combined"));
        Policy policy = Policy.Build(_ => null, name => name == Policy.MenuEntriesValue ? file : null);
        var store = new PresetStore(Path.Combine(this.folder, "presets.json"), () => policy);
        store.Load();

        IReadOnlyList<string> seen = store.AddDefaults(policy, []);
        Preset added = Assert.Single(store.Presets, p => p.Name == "Scan to PDF");
        Assert.False(added.IsManaged);

        store.Save(store.Presets.Where(p => p.Id != added.Id));
        store.AddDefaults(policy, seen);

        Assert.DoesNotContain(store.Presets, p => p.Name == "Scan to PDF");
    }

    [GeneratedRegex(@"\$\((string|presentation)\.([A-Za-z0-9_]+)\)")]
    private static partial Regex UsedResource();
}
