using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace Henkan.App.Services;

/// <summary>
/// What the process was asked to do on startup.
/// </summary>
/// <remarks>
/// Command line shape, produced by the shell extension and usable by hand:
/// <code>Henkan.exe [--preset &lt;id&gt;] [--run] file1 file2 ...</code>
/// <c>--preset</c> picks the preset, <c>--run</c> starts converting without
/// waiting for the user to click. Files alone open the Convert page with them
/// listed.
/// </remarks>
public sealed record LaunchArguments(IReadOnlyList<string> Files, string? PresetId, bool Run)
{
    public static LaunchArguments Empty { get; } = new([], null, false);

    private static string? ExecutableName { get; } =
        Environment.ProcessPath is { } path ? Path.GetFileName(path) : null;

    public bool HasWork => this.Files.Count > 0;

    public static LaunchArguments Parse(IEnumerable<string> args)
    {
        var files = new List<string>();
        string? presetId = null;
        bool run = false;

        using IEnumerator<string> cursor = args.GetEnumerator();
        while (cursor.MoveNext())
        {
            string arg = cursor.Current;

            if (arg.Equals("--preset", StringComparison.OrdinalIgnoreCase) && cursor.MoveNext())
            {
                presetId = cursor.Current;
                continue;
            }

            if (arg.StartsWith("--preset=", StringComparison.OrdinalIgnoreCase))
            {
                presetId = arg["--preset=".Length..];
                continue;
            }

            if (arg.Equals("--run", StringComparison.OrdinalIgnoreCase))
            {
                run = true;
                continue;
            }

            // A selection too big for a command line, in a list the shell extension wrote.
            if (arg.Equals("--files-from", StringComparison.OrdinalIgnoreCase) && cursor.MoveNext())
            {
                files.AddRange(ReadHandOff(cursor.Current).Where(IsInput).Select(Path.GetFullPath));
                continue;
            }

            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            if (IsInput(arg))
            {
                files.Add(Path.GetFullPath(arg));
            }
        }

        return new LaunchArguments(files, presetId, run);
    }

    /// <summary>The folder the shell extension hands big selections over in.</summary>
    public static string HandOffDirectory { get; } = Path.Combine(Henkan.Core.Settings.HenkanPaths.Root, "handoff");

    /// <summary>
    /// A folder is a legitimate thing to archive, so both are accepted and the target decides
    /// which it can take. Henkan itself is not, though a file of the same name elsewhere is.
    /// </summary>
    private static bool IsInput(string path) =>
        (File.Exists(path) || Directory.Exists(path))
        && !string.Equals(Path.GetFullPath(path), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads and deletes a hand-off list. Only a file in <see cref="HandOffDirectory"/> is read,
    /// so a command line cannot make Henkan delete anything else.
    /// </summary>
    private static string[] ReadHandOff(string list)
    {
        try
        {
            string full = Path.GetFullPath(list);

            if (!string.Equals(Path.GetDirectoryName(full), HandOffDirectory, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                return [];
            }

            string[] lines = File.ReadAllLines(full);
            File.Delete(full);
            return [.. lines.Where(l => l.Length > 0)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    public static LaunchArguments FromActivation(AppActivationArguments activation)
    {
        return activation.Kind switch
        {
            ExtendedActivationKind.Launch when activation.Data is ILaunchActivatedEventArgs launch =>
                Parse(StripExecutable(Henkan.Core.Conversion.CommandLineText.Split(launch.Arguments))),

            ExtendedActivationKind.File when activation.Data is IFileActivatedEventArgs files =>
                new LaunchArguments([.. files.Files.Select(f => f.Path)], null, false),

            _ => Empty,
        };
    }

    /// <summary>
    /// Drops a leading argv[0].
    /// </summary>
    /// <remarks>
    /// A packaged activation hands over the whole command line, executable and
    /// all, while <see cref="Environment.GetCommandLineArgs"/> is skipped past it
    /// by the caller. Without this the executable itself is a path that exists,
    /// so it gets queued as a file to convert alongside the real selection.
    /// </remarks>
    public static IReadOnlyList<string> StripExecutable(IReadOnlyList<string> tokens) =>
        tokens.Count > 0 && IsSelf(tokens[0]) ? [.. tokens.Skip(1)] : tokens;

    /// <summary>
    /// True for the running executable. The path is compared by file name as well,
    /// because the execution alias and the package install directory are two
    /// different paths to the same program.
    /// </summary>
    private static bool IsSelf(string path)
    {
        if (ExecutableName is null)
        {
            return false;
        }

        return Path.GetFileName(path).Equals(ExecutableName, StringComparison.OrdinalIgnoreCase);
    }

}
