using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Henkan.Core.Settings;

/// <summary>What an administrator manages, through Group Policy or the registry.</summary>
/// <remarks>
/// <para>
/// Fixed settings live under <c>Software\Policies\Henkan</c>, the machine's key first, then the
/// user's. They always win, and the app shows them locked. Default settings live under the
/// <c>Recommended</c> subkey below that, then under <c>Software\Henkan\Defaults</c>. They apply
/// until the person picks a value of their own.
/// </para>
/// <para>
/// Every value is turned into the JSON the settings file would hold for it, so a policy is
/// just one more layer over the file: built-in defaults, then policy defaults, then the
/// person's own choices, then fixed values. <c>PolicyDefinitions/README.txt</c> lists the
/// values for administrators, and a test keeps it, the ADMX and this table in step.
/// </para>
/// </remarks>
public sealed class Policy
{
    public const string FixedKey = @"Software\Policies\Henkan";
    public const string RecommendedKey = @"Software\Policies\Henkan\Recommended";
    public const string DefaultsKey = @"Software\Henkan\Defaults";

    /// <summary>The settings a policy can set: registry value name, settings property, and how to read it.</summary>
    public static IReadOnlyList<PolicyValue> Values { get; } =
    [
        new("MaxParallelConversions", "maxParallelConversions", PolicyKind.Number, 1, 64),
        new("DefaultOutputPath", "defaultOutputPathTemplate", PolicyKind.Text),
        new("DefaultConflict", "defaultConflictPolicy", PolicyKind.Choice, Choices: ["rename", "overwrite", "skip", "fail"]),
        new("WriteJobLogs", "writeJobLogs", PolicyKind.Bool),
        new("VerboseLogging", "verboseLogging", PolicyKind.Bool),
        new("ProgressDisplay", "progressDisplay", PolicyKind.Choice, Choices: ["toast", "window", "notification", "silent"]),
        new("ToastCorner", "toastCorner", PolicyKind.Choice, Choices: ["topLeft", "topRight", "bottomLeft", "bottomRight"]),
        new("ProgressDelay", "progressDelayMilliseconds", PolicyKind.Number, 0, 10_000),
        new("ToastLinger", "toastLingerMilliseconds", PolicyKind.Number, 500, 60_000),
        new("StayOpenWhenFinished", "stayOpenWhenFinished", PolicyKind.Bool),
        new("CheckForUpdates", "checkForUpdates", PolicyKind.Bool),
        new("AutoInstallUpdates", "autoInstallUpdates", PolicyKind.Bool),
        new("UpdatePreReleases", "updatePreReleases", PolicyKind.Bool),
        new("Theme", "theme", PolicyKind.Choice, Choices: ["System", "Dark", "Light"]),
        new("ToolPaths", "toolPaths", PolicyKind.Map),
    ];

    /// <summary>Switches that only exist as fixed values.</summary>
    public static IReadOnlyList<string> Locks { get; } = ["DisableOwnMenuEntries", "DisableCustomTools", "DisableUpdates"];

    /// <summary>The value naming a file of menu entries: fixed, they are locked; as a default, they are added once.</summary>
    public const string MenuEntriesValue = "MenuEntries";

    public static Policy None { get; } = new();

    /// <summary>Settings properties and their fixed values, as the settings file would hold them.</summary>
    public JsonObject Fixed { get; private init; } = [];

    /// <summary>Settings properties and the defaults a policy sets for them.</summary>
    public JsonObject Recommended { get; private init; } = [];

    /// <summary>The menu shows only the entries a policy deploys, and people cannot add their own.</summary>
    public bool DisableOwnMenuEntries { get; private init; }

    /// <summary>Tool definitions people wrote are not loaded, and none can be added.</summary>
    public bool DisableCustomTools { get; private init; }

    /// <summary>Henkan neither looks for updates nor installs them, not even when a person asks.</summary>
    public bool DisableUpdates { get; private init; }

    /// <summary>A file of menu entries everyone gets, locked.</summary>
    public string? MenuEntriesFile { get; private init; }

    /// <summary>A file of menu entries added once to each person's own, which they can then change.</summary>
    public string? DefaultMenuEntriesFile { get; private init; }

    /// <summary>True when anything at all is fixed, so the app has something to show as managed.</summary>
    public bool AnyFixed => this.Fixed.Count > 0 || this.DisableOwnMenuEntries || this.DisableCustomTools || this.DisableUpdates || this.MenuEntriesFile is not null;

    /// <summary>True when a policy fixes this settings property.</summary>
    public bool IsFixed(string property) => this.Fixed.ContainsKey(property);

    /// <summary>True when a policy fixes where this tool is found.</summary>
    public bool IsToolPathFixed(string backendId) =>
        this.Fixed["toolPaths"] is JsonObject paths && paths.Any(p => p.Key.Equals(backendId, StringComparison.OrdinalIgnoreCase));

    /// <summary>A text that differs whenever the policy does, to notice a change.</summary>
    public string Signature =>
        $"{this.Fixed.ToJsonString()}|{this.Recommended.ToJsonString()}|{this.DisableOwnMenuEntries}|{this.DisableCustomTools}|{this.DisableUpdates}|{this.MenuEntriesFile}|{this.DefaultMenuEntriesFile}";

    /// <summary>
    /// Builds the policy from raw values: what is fixed under a value name, and what is a default.
    /// A raw value is an <see cref="int"/> (DWORD), a <see cref="string"/> (SZ) or a
    /// <see cref="string"/>[] (MULTI_SZ). Values that make no sense are ignored.
    /// </summary>
    public static Policy Build(Func<string, object?> fixedValue, Func<string, object?> defaultValue)
    {
        ArgumentNullException.ThrowIfNull(fixedValue);
        ArgumentNullException.ThrowIfNull(defaultValue);

        JsonObject fixedSettings = [];
        JsonObject recommended = [];

        foreach (PolicyValue value in Values)
        {
            if (value.ToSetting(fixedValue(value.Name)) is { } f)
            {
                fixedSettings[value.Property] = f;
            }

            if (value.ToSetting(defaultValue(value.Name)) is { } d)
            {
                recommended[value.Property] = d;
            }
        }

        return new Policy
        {
            Fixed = fixedSettings,
            Recommended = recommended,
            DisableOwnMenuEntries = IsOn(fixedValue("DisableOwnMenuEntries")),
            DisableCustomTools = IsOn(fixedValue("DisableCustomTools")),
            DisableUpdates = IsOn(fixedValue("DisableUpdates")),
            MenuEntriesFile = PathValue(fixedValue(MenuEntriesValue)),
            DefaultMenuEntriesFile = PathValue(defaultValue(MenuEntriesValue)),
        };
    }

    /// <summary>Reads the policy from the registry. Never throws: an unreadable key is no policy.</summary>
    public static Policy Read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return None;
        }

        (RegistryKey Root, string Key)[] fixedAt = [(Registry.LocalMachine, FixedKey), (Registry.CurrentUser, FixedKey)];
        (RegistryKey Root, string Key)[] defaultAt =
        [
            (Registry.LocalMachine, RecommendedKey),
            (Registry.CurrentUser, RecommendedKey),
            (Registry.LocalMachine, DefaultsKey),
            (Registry.CurrentUser, DefaultsKey),
        ];

        // Each key is opened once rather than once per value.
        Dictionary<string, object>[] fixedValues = [.. fixedAt.Select(k => ReadKey(k.Root, k.Key))];
        Dictionary<string, object>[] defaultValues = [.. defaultAt.Select(k => ReadKey(k.Root, k.Key))];

        static object? First(Dictionary<string, object>[] keys, string name) =>
            keys.Select(k => k.GetValueOrDefault(name)).FirstOrDefault(v => v is not null);

        return Build(name => First(fixedValues, name), name => First(defaultValues, name));
    }

    private static Dictionary<string, object> ReadKey(RegistryKey root, string path)
    {
        var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        if (!OperatingSystem.IsWindows())
        {
            return values;
        }

        try
        {
            using RegistryKey? key = root.OpenSubKey(path);

            if (key is null)
            {
                return values;
            }

            foreach (string name in key.GetValueNames())
            {
                if (key.GetValue(name) is { } value)
                {
                    values[name] = value;
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // A key nobody may read sets nothing.
        }

        return values;
    }

    private static bool IsOn(object? raw) => raw switch
    {
        int n => n != 0,
        string s => int.TryParse(s.Trim(), out int n) && n != 0,
        _ => false,
    };

    private static string? PathValue(object? raw) =>
        raw is string s && !string.IsNullOrWhiteSpace(s) ? Environment.ExpandEnvironmentVariables(s.Trim()) : null;
}

/// <summary>How a policy value is written in the registry.</summary>
public enum PolicyKind
{
    /// <summary>DWORD, 0 off and anything else on.</summary>
    Bool,

    /// <summary>DWORD within a range.</summary>
    Number,

    /// <summary>SZ or EXPAND_SZ.</summary>
    Text,

    /// <summary>DWORD, the position in a list of choices.</summary>
    Choice,

    /// <summary>MULTI_SZ of <c>name=value</c> lines, or SZ with them separated by <c>|</c>.</summary>
    Map,
}

/// <summary>One setting a policy can set.</summary>
/// <param name="Name">The registry value name.</param>
/// <param name="Property">The settings file property it sets.</param>
public sealed record PolicyValue(string Name, string Property, PolicyKind Kind, int Minimum = 0, int Maximum = int.MaxValue, string[]? Choices = null)
{
    /// <summary>The raw registry value as settings file JSON, or null when it is missing or makes no sense.</summary>
    public JsonNode? ToSetting(object? raw)
    {
        if (raw is null)
        {
            return null;
        }

        int? number = raw switch
        {
            int n => n,
            string s when int.TryParse(s.Trim(), out int n) => n,
            _ => null,
        };

        return this.Kind switch
        {
            PolicyKind.Bool => number is { } b ? JsonValue.Create(b != 0) : null,
            PolicyKind.Number => number is { } n && n >= this.Minimum && n <= this.Maximum ? JsonValue.Create(n) : null,
            PolicyKind.Choice => number is { } c && c >= 0 && c < this.Choices!.Length ? JsonValue.Create(this.Choices[c]) : null,
            PolicyKind.Text => raw is string t && !string.IsNullOrWhiteSpace(t) ? JsonValue.Create(t.Trim()) : null,
            PolicyKind.Map => ToMap(raw),
            _ => null,
        };
    }

    private static JsonObject? ToMap(object raw)
    {
        IEnumerable<string> lines = raw switch
        {
            string[] many => many,
            string one => one.Split(['|', '\n']),
            _ => [],
        };

        JsonObject map = [];

        foreach (string line in lines)
        {
            int at = line.IndexOf('=', StringComparison.Ordinal);

            if (at > 0 && line[(at + 1)..].Trim() is { Length: > 0 } value)
            {
                map[line[..at].Trim()] = Environment.ExpandEnvironmentVariables(value);
            }
        }

        return map.Count > 0 ? map : null;
    }
}
