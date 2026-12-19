using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Henkan.Core.Settings;

namespace Henkan.Core.Tools;

/// <summary>
/// What starting a tool to ask its version found out, kept between runs.
/// </summary>
/// <remarks>
/// Probing starts every tool once, which on a cold start took seconds before a conversion from the
/// Explorer menu could begin. A result is reused while the tool is the same file (path, size and
/// time written) and Henkan the same version; anything else, or a probe that failed, probes again.
/// </remarks>
public sealed class ProbeCache(string file, string? appVersion = null)
{
    private readonly string appVersion = appVersion ?? typeof(ProbeCache).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
    private readonly Lock gate = new();
    private ConcurrentDictionary<string, Entry>? entries;

    /// <summary>The one the backends use, in the data folder.</summary>
    public static ProbeCache Shared { get; set; } = new(Path.Combine(HenkanPaths.Root, "probe-cache.json"));

    /// <summary>The version a tool reported before, when it is still the same file.</summary>
    public bool TryGet(string backendId, string path, out string? toolVersion)
    {
        toolVersion = null;

        if (!this.Load().TryGetValue(backendId, out Entry? entry) || Stamp(path) is not { } now
            || !entry.Path.Equals(path, StringComparison.OrdinalIgnoreCase) || entry.Size != now.Size || entry.Written != now.Written
            || entry.AppVersion != this.appVersion)
        {
            return false;
        }

        toolVersion = entry.ToolVersion;
        return true;
    }

    /// <summary>Remembers a probe that worked.</summary>
    public void Put(string backendId, string path, string? toolVersion)
    {
        if (Stamp(path) is not { } now)
        {
            return;
        }

        this.Load()[backendId] = new Entry(path, now.Size, now.Written, this.appVersion, toolVersion);

        lock (this.gate)
        {
            try
            {
                AtomicFile.WriteAllText(file, JsonSerializer.Serialize(this.entries, JsonDefaults.Options));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Without the file the next start probes again, which is only slower.
            }
        }
    }

    private ConcurrentDictionary<string, Entry> Load()
    {
        lock (this.gate)
        {
            if (this.entries is not null)
            {
                return this.entries;
            }

            Dictionary<string, Entry>? read = null;

            try
            {
                if (File.Exists(file))
                {
                    read = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file), JsonDefaults.Options);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // A cache that does not read is an empty one.
            }

            return this.entries = new ConcurrentDictionary<string, Entry>(read ?? [], StringComparer.OrdinalIgnoreCase);
        }
    }

    private static (long Size, long Written)? Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private sealed record Entry(string Path, long Size, long Written, string AppVersion, string? ToolVersion);
}
