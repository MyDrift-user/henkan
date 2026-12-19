using Henkan.Core.Backends;
using Henkan.Core.Conversion;
using Henkan.Core.Presets;
using Henkan.Core.Settings;
using Henkan.Core.Tools;
using Henkan.Core.Updates;
using System.Reflection;
using Microsoft.Extensions.Logging;

namespace Henkan.App.Services;

/// <summary>
/// The application's long-lived objects. Deliberately a static composition root
/// rather than a container: there are five services and one lifetime.
/// </summary>
public static class AppServices
{
    // A conversion started from the Explorer menu has no console and, when it
    // works, no window either. The file is the only place a diagnosis can land.
    private static readonly ILoggerFactory LoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(builder =>
        builder.AddDebug().AddProvider(new FileLoggerProvider()).SetMinimumLevel(LogLevel.Debug));

    public static ILogger Log { get; } = LoggerFactory.CreateLogger("Henkan");

    public static SettingsStore Settings { get; } = new();

    public static PresetStore Presets { get; } = new();

    public static ToolLocator Locator { get; } = new(backendId =>
        Settings.Current.ToolPaths.TryGetValue(backendId, out string? path) ? path : null);

    public static BackendRegistry Registry { get; } = new(Locator, HenkanPaths.BackendsDirectory);

    public static ConversionQueue Queue { get; private set; } = null!;

    /// <summary>Looks for and installs new versions of Henkan.</summary>
    public static Updater Updater { get; private set; } = null!;

    /// <summary>The version this copy is, from the assembly.</summary>
    public static VersionNumber CurrentVersion { get; } =
        VersionNumber.TryParse(
            Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            out VersionNumber version)
            ? version
            : VersionNumber.Parse("0.0");

    /// <summary>Raised on the UI thread after backends were (re)loaded and probed.</summary>
    public static event EventHandler? BackendsChanged;

    public static bool IsReady { get; private set; }

    /// <summary>
    /// Raised on the UI thread when the settings in use changed: saved here, saved
    /// by another Henkan, edited by hand, or set by a policy.
    /// </summary>
    public static event EventHandler? SettingsChanged;

    public static void Initialize()
    {
        try
        {
            if (PackagedData.MoveToRealFolder() is { } from)
            {
                Log.LogInformation("Moved the earlier settings and menu entries from the package's private copy {From} to {To}.", from, HenkanPaths.Root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.LogWarning(ex, "Could not copy the earlier settings from the package's private copy");
        }

        HenkanPaths.EnsureCreated();
        HenkanPaths.CleanTemporaryDirectory();

        Settings.Load();
        FileLoggerProvider.Verbose = Settings.Current.VerboseLogging;
        if (Settings.LastError is not null)
        {
            Log.LogWarning("{Error}", Settings.LastError);
        }

        if (Settings.Policy.AnyFixed || Settings.Policy.Recommended.Count > 0 || Settings.Policy.DefaultMenuEntriesFile is not null)
        {
            Log.LogInformation("Policy in effect: {Policy}", Settings.Policy.Signature);
        }

        Presets.Load();
        if (Presets.LastError is not null)
        {
            Log.LogWarning("{Error}", Presets.LastError);
        }
        else
        {
            if (Settings.Current.StarterPresetsVersion < PresetStore.StarterVersion)
            {
                // New conversions are offered in the menu once, when the version that
                // brings them first starts.
                int added = Presets.AddNewStarters(Settings.Current.StarterPresetsVersion);
                Settings.Save(Settings.Current with { StarterPresetsVersion = PresetStore.StarterVersion });
                Log.LogInformation("Added {Count} new menu entries from starter set {Version}", added, PresetStore.StarterVersion);
            }

            AddPolicyDefaults();
        }

        if (Presets.PolicyError is not null)
        {
            Log.LogWarning("{Error}", Presets.PolicyError);
        }

        Queue = new ConversionQueue(Registry, Settings.Current.MaxParallelConversions);
        Queue.JobFinished += (_, job) => RecordJob(job);

        Updater = new Updater(
            CurrentVersion,
            InstallKinds.Detect(),
            () => UpdateRules.Resolve(Settings.Current, Settings.Policy),
            () => Queue.HasActiveJobs,
            UpdateVerifier.Default(),
            Updater.CreateClient(CurrentVersion),
            Path.Combine(HenkanPaths.Root, "updates"),
            log: message => Log.LogInformation("Update: {Message}", message));
        Updater.CleanFolder();

        Registry.BuiltInOnly = Settings.Policy.DisableCustomTools;

        // The tools are loaded and probed without holding up the window: it shows at once and the
        // pages fill in on BackendsChanged. A conversion waits for BackendsLoaded instead.
        BackendsLoaded = LoadBackendsAsync();
    }

    /// <summary>Done once the tools have been loaded and probed for the first time.</summary>
    public static Task BackendsLoaded { get; private set; } = Task.CompletedTask;

    private static async Task LoadBackendsAsync()
    {
        try
        {
            await ReloadBackendsAsync();
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Could not load the tools");
        }

        IsReady = true;

        Log.LogInformation(
            "Ready after {Elapsed} ms. {Presets} presets, {Backends} backends, arguments: {Arguments}",
            (int)(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds,
            Presets.Presets.Count,
            Registry.Backends.Count,
            string.Join(" ", Environment.GetCommandLineArgs().Skip(1)));
    }

    /// <summary>
    /// Starts looking for updates, and installing them when that is on. Only a copy Setup installed
    /// does either by itself; any other is left to whoever deployed it.
    /// </summary>
    public static void StartUpdates(Func<bool> windowOpen)
    {
        if (Updater.CanInstall)
        {
            _ = Task.Run(() => Updater.RunAsync(windowOpen, CancellationToken.None));
        }
    }

    public static async Task ReloadBackendsAsync()
    {
        await Registry.ReloadAsync();

        foreach (BackendLoadProblem problem in Registry.Problems)
        {
            Log.LogWarning("{Source}: {Message}", problem.Source, problem.Message);
        }

        foreach (IConversionBackend backend in Registry.Backends)
        {
            Log.LogInformation(
                "{Backend}: {State} {Detail}",
                backend.Definition.Name,
                backend.Availability.IsAvailable ? "available" : "unavailable",
                backend.Availability.IsAvailable ? backend.Availability.Version : backend.Availability.Reason);
        }

        // The context menu reads its entries from a file the app maintains, and
        // what belongs in it depends on which backends just probed successfully.
        // Republishing after every reload keeps it right after an upgrade, a hand
        // edit of presets.json, or a tool appearing or disappearing.
        ShellIntegration.PublishPresets(Presets.Presets, Registry);

        BackendsChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Records how a job ended, and its tool output when the setting asks for it.
    /// </summary>
    /// <remarks>
    /// The outcome line is always written: a conversion that quietly produced
    /// nothing is the failure that is hardest to report and hardest to diagnose,
    /// and one line per job is a small price for being able to answer it.
    /// </remarks>
    private static void RecordJob(ConversionJob job)
    {
        Log.LogInformation(
            "{State}: {Input} -> {Target} {Output} {Message}",
            job.State,
            job.InputPath,
            job.Target.Key,
            job.OutputPath ?? "(no output path)",
            job.Message ?? string.Empty);

        if (!Settings.Current.WriteJobLogs)
        {
            return;
        }

        try
        {
            string directory = Path.Combine(HenkanPaths.LogsDirectory, "jobs");
            Directory.CreateDirectory(directory);

            string name = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Path.GetFileNameWithoutExtension(job.InputPath)}.log";
            File.WriteAllLines(
                Path.Combine(directory, SanitiseFileName(name)),
                [
                    $"{job.InputPath} -> {job.Target.Key}",
                    $"output: {job.OutputPath ?? "(none)"}",
                    $"state:  {job.State} {job.Message}",
                    string.Empty,
                    .. job.Log,
                ]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.LogWarning(ex, "Could not write the job log");
        }
    }

    private static string SanitiseFileName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    public static void SaveSettings(AppSettings settings)
    {
        Settings.Save(settings);
        OnSettingsChanged();
    }

    private static void OnSettingsChanged()
    {
        Queue.SetParallelism(Settings.Current.MaxParallelConversions);
        FileLoggerProvider.Verbose = Settings.Current.VerboseLogging;
        SettingsChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Copies the entries of a policy's default file into the user's own, once each.</summary>
    private static void AddPolicyDefaults()
    {
        IReadOnlyList<string> seen = Presets.AddDefaults(Settings.Policy, Settings.Current.AddedDefaultMenuEntries);

        if (seen.Count != Settings.Current.AddedDefaultMenuEntries.Count)
        {
            Settings.Save(Settings.Current with { AddedDefaultMenuEntries = [.. seen] });
            Log.LogInformation("Added menu entries from the policy's defaults; {Count} known now.", seen.Count);
        }
    }

    /// <summary>
    /// Follows changes made while Henkan runs: a policy that arrives or goes, the
    /// settings file saved by another Henkan or by hand, and the managed menu
    /// entries file. Checked every 15 seconds, which is how quickly a
    /// <c>gpupdate</c> shows, and cheap: a few registry reads and a file time.
    /// </summary>
    public static void StartWatching(Microsoft.UI.Dispatching.DispatcherQueue ui)
    {
        ArgumentNullException.ThrowIfNull(ui);

        int every = int.TryParse(Environment.GetEnvironmentVariable("HENKAN_POLICY_POLL_MS"), out int ms) && ms > 0 ? ms : 15_000;

        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(every));
            string managed = ManagedSignature();

            while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                try
                {
                    string policyBefore = Settings.Policy.Signature;
                    bool changed = Settings.Refresh();
                    bool policyChanged = Settings.Policy.Signature != policyBefore;

                    // The file a policy names can change without the policy changing.
                    Presets.LoadPolicy(Settings.Policy);
                    string managedNow = ManagedSignature();
                    bool entriesChanged = managedNow != managed;
                    managed = managedNow;

                    if (!changed && !entriesChanged)
                    {
                        continue;
                    }

                    ui.TryEnqueue(async () =>
                    {
                        // This runs on the UI thread as async void, where an exception would
                        // reach the app's last-chance handler instead of this loop's.
                        try
                        {
                            Log.LogInformation("Settings or policy changed while running; applying.");

                            if (policyChanged)
                            {
                                AddPolicyDefaults();
                            }

                            if (policyChanged && Registry.BuiltInOnly != Settings.Policy.DisableCustomTools)
                            {
                                Registry.BuiltInOnly = Settings.Policy.DisableCustomTools;
                                await ReloadBackendsAsync();
                            }
                            else if (policyChanged || entriesChanged)
                            {
                                ShellIntegration.PublishPresets(Presets.Presets, Registry);
                                BackendsChanged?.Invoke(null, EventArgs.Empty);
                            }

                            OnSettingsChanged();
                        }
                        catch (Exception ex)
                        {
                            Log.LogWarning(ex, "Could not apply a change of the settings or policy");
                        }
                    });
                }
                catch (Exception ex)
                {
                    // Watching is a convenience; a failure here must never end the app.
                    Log.LogWarning(ex, "Could not check the settings and policy for changes");
                }
            }
        });
    }

    private static string ManagedSignature() =>
        string.Join("|", Presets.Presets.Where(p => p.IsManaged).Select(p => System.Text.Json.JsonSerializer.Serialize(p, JsonDefaults.Options)))
        + Presets.OwnLocked;
}
