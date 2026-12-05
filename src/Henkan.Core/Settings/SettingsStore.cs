using System.Text.Json;
using System.Text.Json.Nodes;

namespace Henkan.Core.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/>, with what an administrator set on top.
/// </summary>
/// <remarks>
/// <para>
/// The file holds only what the person chose, not every setting. What they never
/// touched keeps following Henkan's own defaults, and an administrator's defaults,
/// even when either changes later. The settings in use are built in layers: the
/// built-in defaults, then the policy's defaults, then the file, then the values a
/// policy fixes.
/// </para>
/// <para>
/// Writes are atomic and keep the previous file as <c>.bak</c>. A file that cannot
/// be read falls back to that copy, then to the defaults, and is kept as
/// <c>.broken</c>, so nothing is thrown away silently. A value the app does not
/// know, such as one written by a newer version, is kept as it is. Another process
/// saving at the same time cannot undo a change, because a save re-reads the file
/// and changes only the settings that were changed.
/// </para>
/// </remarks>
public sealed class SettingsStore
{
    /// <summary>
    /// The settings file's schema. 1 held every setting; 2 holds only what the person chose.
    /// </summary>
    public const int SchemaVersion = 2;

    private const string VersionProperty = "version";

    private readonly string path;
    private readonly Func<Policy> readPolicy;
    private readonly Lock gate = new();
    private JsonObject user = [];
    private (DateTime Written, long Length) stamp;

    public SettingsStore(string? path = null, Func<Policy>? policy = null)
    {
        this.path = path ?? HenkanPaths.SettingsFile;
        this.readPolicy = policy ?? Policy.Read;
    }

    /// <summary>The settings in use, policy included.</summary>
    public AppSettings Current { get; private set; } = new();

    public Policy Policy { get; private set; } = Policy.None;

    public string? LastError { get; private set; }

    /// <summary>Raised after <see cref="Refresh"/> found that the file or the policy changed.</summary>
    public event EventHandler? Changed;

    /// <summary>True when a policy fixes this settings property, so the person cannot change it.</summary>
    public bool IsFixed(string property) => this.Policy.IsFixed(property);

    public AppSettings Load()
    {
        lock (this.gate)
        {
            this.LastError = null;
            this.Policy = this.readPolicy();
            this.user = this.ReadUser(reportProblems: true);
            return this.Current = this.Compose();
        }
    }

    /// <summary>
    /// Reads the policy again, and the file when it changed on disk, and raises
    /// <see cref="Changed"/> when the settings in use or the policy are different.
    /// Safe to call from a background thread.
    /// </summary>
    public bool Refresh()
    {
        lock (this.gate)
        {
            string before = this.Policy.Signature + Serialize(this.Current).ToJsonString();

            this.Policy = this.readPolicy();

            if (this.Stamp() != this.stamp)
            {
                this.user = this.ReadUser(reportProblems: false);
            }

            this.Current = this.Compose();

            if (before == this.Policy.Signature + Serialize(this.Current).ToJsonString())
            {
                return false;
            }
        }

        this.Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Saves what differs between <paramref name="settings"/> and <see cref="Current"/>
    /// as the person's own choice. Settings a policy fixes are left alone.
    /// </summary>
    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (this.gate)
        {
            this.SaveLocked(settings);
        }
    }

    private void SaveLocked(AppSettings settings)
    {
        JsonObject before = Serialize(this.Current);
        JsonObject after = Serialize(settings);

        using var mutex = new Mutex(false, @"Local\Henkan.Settings");
        bool owned = false;

        try
        {
            try
            {
                owned = mutex.WaitOne(TimeSpan.FromSeconds(5));
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }

            // Another process may have saved since this one read the file, and
            // its changes stay: only the settings changed here are written over.
            JsonObject onDisk = this.ReadUser(reportProblems: false);

            foreach ((string property, JsonNode? value) in after)
            {
                if (property == VersionProperty || this.Policy.IsFixed(property) && value is not JsonObject)
                {
                    continue;
                }

                JsonNode? old = before[property];

                if (value is JsonObject map && old is JsonObject oldMap)
                {
                    ApplyMapChanges(onDisk, property, oldMap, map, this.Policy.Fixed[property] as JsonObject);
                }
                else if (!JsonNode.DeepEquals(old, value))
                {
                    onDisk[property] = value?.DeepClone();
                }
            }

            onDisk[VersionProperty] = Math.Max(SchemaVersion, VersionOf(onDisk));
            AtomicFile.WriteAllText(this.path, onDisk.ToJsonString(JsonDefaults.Options));

            this.user = onDisk;
            this.stamp = this.Stamp();
            this.Current = this.Compose();
        }
        finally
        {
            if (owned)
            {
                mutex.ReleaseMutex();
            }
        }
    }

    /// <summary>Changes to a map such as the tool paths, entry by entry, leaving the entries a policy fixes alone.</summary>
    private static void ApplyMapChanges(JsonObject target, string property, JsonObject before, JsonObject after, JsonObject? fixedEntries)
    {
        JsonObject own = target[property] as JsonObject ?? [];

        foreach ((string key, JsonNode? value) in after)
        {
            if (fixedEntries?.ContainsKey(key) != true && !JsonNode.DeepEquals(before[key], value))
            {
                own[key] = value?.DeepClone();
            }
        }

        foreach (string key in before.Select(p => p.Key).Where(k => !after.ContainsKey(k)).ToList())
        {
            own.Remove(key);
        }

        if (own.Count > 0)
        {
            target[property] = own;
        }
        else
        {
            target.Remove(property);
        }
    }

    /// <summary>The settings in use: built-in defaults, policy defaults, the person's own, fixed values.</summary>
    private AppSettings Compose()
    {
        JsonObject merged = Serialize(new AppSettings());
        Overlay(merged, this.Policy.Recommended);
        Overlay(merged, this.user);
        Overlay(merged, this.Policy.Fixed);

        try
        {
            return (merged.Deserialize<AppSettings>(JsonDefaults.Options) ?? new AppSettings()).Normalized();
        }
        catch (JsonException)
        {
            // ReadUser already dropped what does not read on its own, so this
            // takes a policy value and a file value that disagree in shape.
            return new AppSettings().Normalized();
        }
    }

    private static void Overlay(JsonObject target, JsonObject layer)
    {
        foreach ((string property, JsonNode? value) in layer)
        {
            if (value is JsonObject map && target[property] is JsonObject existing)
            {
                foreach ((string key, JsonNode? entry) in map)
                {
                    existing[key] = entry?.DeepClone();
                }
            }
            else
            {
                target[property] = value?.DeepClone();
            }
        }
    }

    /// <summary>
    /// The person's own settings from the file, migrated to the current schema,
    /// without any value that does not read as the setting it claims to be.
    /// </summary>
    private JsonObject ReadUser(bool reportProblems)
    {
        this.stamp = this.Stamp();

        bool exists = File.Exists(this.path) || File.Exists(AtomicFile.BackupOf(this.path));
        string? text = AtomicFile.ReadAllText(this.path, IsSettingsObject, out bool usedBackup);

        if (text is null)
        {
            if (exists && reportProblems)
            {
                this.LastError = "Settings could not be read, and neither could the copy kept before the last change. Defaults are in use.";
                AtomicFile.SetAside(this.path);
            }

            return [];
        }

        if (usedBackup && reportProblems)
        {
            this.LastError = "Settings could not be read. The copy kept before the last change is in use.";
            AtomicFile.SetAside(this.path);
        }

        var values = (JsonObject)JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        })!;

        Canonicalize(values);
        Migrate(values);
        DropUnreadable(values);
        return values;
    }

    /// <summary>Spells every known property the way the app writes it, so a hand edit in another case counts once.</summary>
    private static void Canonicalize(JsonObject values)
    {
        JsonObject defaults = Serialize(new AppSettings());

        foreach (string property in values.Select(p => p.Key).ToList())
        {
            string? known = defaults.Select(p => p.Key).FirstOrDefault(k => k.Equals(property, StringComparison.OrdinalIgnoreCase));

            if (known is not null && known != property)
            {
                JsonNode? value = values[property];
                values.Remove(property);
                values[known] = value;
            }
        }
    }

    /// <summary>
    /// Brings an older file up to <see cref="SchemaVersion"/>. Version 1 wrote out
    /// every setting, so a value equal to the default it had then was never really
    /// chosen, and is dropped so that a policy's defaults can apply.
    /// </summary>
    private static void Migrate(JsonObject values)
    {
        if (VersionOf(values) < 2)
        {
            JsonObject defaults = Serialize(new AppSettings());

            foreach (string property in values.Select(p => p.Key).ToList())
            {
                if (property != VersionProperty && defaults.ContainsKey(property) && JsonNode.DeepEquals(values[property], defaults[property]))
                {
                    values.Remove(property);
                }
            }

            values[VersionProperty] = 2;
        }
    }

    /// <summary>Removes values that would stop the whole file from reading, such as a theme of 7.</summary>
    private static void DropUnreadable(JsonObject values)
    {
        foreach (string property in values.Select(p => p.Key).ToList())
        {
            JsonObject single = Serialize(new AppSettings());
            single[property] = values[property]?.DeepClone();

            try
            {
                single.Deserialize<AppSettings>(JsonDefaults.Options);
            }
            catch (JsonException)
            {
                values.Remove(property);
            }
        }
    }

    private static bool IsSettingsObject(string text)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) is JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static int VersionOf(JsonObject values) =>
        values.FirstOrDefault(p => p.Key.Equals(VersionProperty, StringComparison.OrdinalIgnoreCase)).Value is JsonValue v
        && v.TryGetValue(out int version) ? version : 1;

    private static JsonObject Serialize(AppSettings settings) =>
        (JsonObject)JsonSerializer.SerializeToNode(settings, JsonDefaults.Options)!;

    private (DateTime, long) Stamp()
    {
        try
        {
            var info = new FileInfo(this.path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }
}
