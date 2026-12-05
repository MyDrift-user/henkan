using System.Text.Json.Nodes;
using Henkan.Core.Settings;

namespace Henkan.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "henkan-settings-" + Guid.NewGuid().ToString("n"));

    public SettingsStoreTests() => Directory.CreateDirectory(this.folder);

    public void Dispose() => Directory.Delete(this.folder, recursive: true);

    private string File_ => Path.Combine(this.folder, "settings.json");

    private SettingsStore Store(Policy? policy = null) => new(this.File_, () => policy ?? Policy.None);

    private static Policy Fixed(params (string Name, object Value)[] values) =>
        Policy.Build(name => values.FirstOrDefault(v => v.Name == name).Value, _ => null);

    private static Policy Defaults(params (string Name, object Value)[] values) =>
        Policy.Build(_ => null, name => values.FirstOrDefault(v => v.Name == name).Value);

    private JsonObject OnDisk() => (JsonObject)JsonNode.Parse(File.ReadAllText(this.File_))!;

    [Fact]
    public void OnlyWhatThePersonChoseIsWritten()
    {
        SettingsStore store = this.Store();
        store.Load();
        store.Save(store.Current with { Theme = "Dark" });

        JsonObject disk = this.OnDisk();
        Assert.Equal("Dark", (string?)disk["theme"]);
        Assert.Equal(SettingsStore.SchemaVersion, (int?)disk["version"]);
        Assert.False(disk.ContainsKey("maxParallelConversions"), "an untouched setting keeps following the default");
    }

    [Fact]
    public void AFixedValueWinsAndIsNotWritten()
    {
        SettingsStore store = this.Store(Fixed(("Theme", 2), ("ProgressDisplay", 1)));
        store.Load();

        Assert.Equal("Light", store.Current.Theme);
        Assert.Equal(ProgressDisplay.Window, store.Current.ProgressDisplay);
        Assert.True(store.IsFixed("theme"));

        store.Save(store.Current with { Theme = "Dark", WriteJobLogs = true });

        Assert.Equal("Light", store.Current.Theme);
        Assert.False(this.OnDisk().ContainsKey("theme"));
        Assert.True(store.Current.WriteJobLogs);
    }

    [Fact]
    public void ADefaultAppliesUntilThePersonChooses()
    {
        SettingsStore store = this.Store(Defaults(("MaxParallelConversions", 3)));
        store.Load();
        Assert.Equal(3, store.Current.MaxParallelConversions);
        Assert.False(store.IsFixed("maxParallelConversions"));

        store.Save(store.Current with { MaxParallelConversions = 5 });
        Assert.Equal(5, this.Store(Defaults(("MaxParallelConversions", 3))).Load().MaxParallelConversions);
    }

    [Fact]
    public void ThePersonsChoiceComesBackWhenThePolicyGoes()
    {
        File.WriteAllText(this.File_, """{ "version": 2, "theme": "Dark" }""");

        Assert.Equal("Light", this.Store(Fixed(("Theme", 2))).Load().Theme);
        Assert.Equal("Dark", this.Store().Load().Theme);
    }

    [Fact]
    public void AVersionOneFileKeepsOnlyWhatDiffersFromItsDefaults()
    {
        File.WriteAllText(this.File_, $$"""
            {
              "maxParallelConversions": {{Math.Max(1, Environment.ProcessorCount / 2)}},
              "theme": "System",
              "progressDisplay": "window",
              "toolPaths": { "ffmpeg": "D:\\ffmpeg.exe" },
              "version": 1,
              "starterPresetsVersion": 2
            }
            """);

        SettingsStore store = this.Store(Defaults(("Theme", 1), ("MaxParallelConversions", 2)));
        AppSettings loaded = store.Load();

        Assert.Equal("Dark", loaded.Theme);
        Assert.Equal(2, loaded.MaxParallelConversions);
        Assert.Equal(ProgressDisplay.Window, loaded.ProgressDisplay);
        Assert.Equal("D:\\ffmpeg.exe", loaded.ToolPaths["FFMPEG"]);
        Assert.Equal(2, loaded.StarterPresetsVersion);
    }

    [Fact]
    public void ABrokenFileFallsBackToTheCopyFromBeforeTheLastChange()
    {
        SettingsStore store = this.Store();
        store.Load();
        store.Save(store.Current with { Theme = "Dark" });
        store.Save(store.Current with { WriteJobLogs = true });

        File.WriteAllText(this.File_, "{ \"theme\": ");

        SettingsStore reopened = this.Store();
        AppSettings loaded = reopened.Load();

        Assert.Equal("Dark", loaded.Theme);
        Assert.False(loaded.WriteJobLogs, "the last change is the one that is lost");
        Assert.NotNull(reopened.LastError);
        Assert.True(File.Exists(this.File_ + ".broken"));
    }

    [Fact]
    public void NothingReadableMeansDefaultsAndTheFileIsKept()
    {
        File.WriteAllText(this.File_, "not json at all");

        SettingsStore store = this.Store();
        AppSettings loaded = store.Load();

        Assert.Equal("System", loaded.Theme);
        Assert.Equal(ProgressDisplay.Toast, loaded.ProgressDisplay);
        Assert.NotNull(store.LastError);
        Assert.Equal("not json at all", File.ReadAllText(this.File_ + ".broken"));
    }

    [Fact]
    public void AValueThatMakesNoSenseIsDroppedAndTheRestKept()
    {
        File.WriteAllText(this.File_, """{ "version": 2, "progressDisplay": "hologram", "Theme": "dark", "maxParallelConversions": 900 }""");

        AppSettings loaded = this.Store().Load();

        Assert.Equal(ProgressDisplay.Toast, loaded.ProgressDisplay);
        Assert.Equal("Dark", loaded.Theme);
        Assert.Equal(64, loaded.MaxParallelConversions);
    }

    [Fact]
    public void ValuesFromANewerVersionSurviveASave()
    {
        File.WriteAllText(this.File_, """{ "version": 7, "somethingNew": { "a": 1 } }""");

        SettingsStore store = this.Store();
        store.Load();
        store.Save(store.Current with { WriteJobLogs = true });

        JsonObject disk = this.OnDisk();
        Assert.Equal(7, (int?)disk["version"]);
        Assert.Equal(1, (int?)disk["somethingNew"]!["a"]);
    }

    [Fact]
    public void TwoProcessesSavingDifferentSettingsKeepBoth()
    {
        SettingsStore first = this.Store();
        SettingsStore second = this.Store();
        first.Load();
        second.Load();

        first.Save(first.Current with { Theme = "Dark" });
        second.Save(second.Current with { WriteJobLogs = true });

        AppSettings both = this.Store().Load();
        Assert.Equal("Dark", both.Theme);
        Assert.True(both.WriteJobLogs);
    }

    [Fact]
    public void AFixedToolPathLeavesThePersonsOtherPathsAlone()
    {
        SettingsStore store = this.Store(Fixed(("ToolPaths", new[] { "libreoffice=C:\\LO\\soffice.exe" })));
        store.Load();

        var paths = new Dictionary<string, string>(store.Current.ToolPaths, StringComparer.OrdinalIgnoreCase) { ["ffmpeg"] = "D:\\ff.exe" };
        store.Save(store.Current with { ToolPaths = paths });

        JsonObject saved = (JsonObject)this.OnDisk()["toolPaths"]!;
        Assert.Equal("D:\\ff.exe", (string?)saved["ffmpeg"]);
        Assert.False(saved.ContainsKey("libreoffice"));
        Assert.True(store.Policy.IsToolPathFixed("LibreOffice"));
        Assert.Equal("C:\\LO\\soffice.exe", store.Current.ToolPaths["libreoffice"]);
    }

    [Fact]
    public void RefreshNoticesAPolicyChange()
    {
        Policy policy = Policy.None;
        var store = new SettingsStore(this.File_, () => policy);
        store.Load();
        int raised = 0;
        store.Changed += (_, _) => raised++;

        Assert.False(store.Refresh());

        policy = Fixed(("WriteJobLogs", 1));
        Assert.True(store.Refresh());
        Assert.True(store.Current.WriteJobLogs);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void RefreshNoticesTheFileChangingOnDisk()
    {
        SettingsStore store = this.Store();
        store.Load();
        store.Save(store.Current with { Theme = "Dark" });

        SettingsStore other = this.Store();
        other.Load();

        // Make sure the write time moves even on a coarse clock.
        File.SetLastWriteTimeUtc(this.File_, DateTime.UtcNow.AddSeconds(-10));
        other.Save(other.Current with { Theme = "Light" });

        Assert.True(store.Refresh());
        Assert.Equal("Light", store.Current.Theme);
    }
}
