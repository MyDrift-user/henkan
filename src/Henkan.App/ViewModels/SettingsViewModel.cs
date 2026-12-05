using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Henkan.App.Services;
using Henkan.Core.Backends;
using Henkan.Core.Settings;

namespace Henkan.App.ViewModels;

/// <summary>
/// The Settings page. Every change is saved the moment it is made, and the page
/// follows the settings when they change underneath it: another window, a hand
/// edit of the file, or a policy arriving.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private bool loading;

    public SettingsViewModel()
    {
        this.Load();
        AppServices.SettingsChanged += (_, _) => this.Load();
    }

    [ObservableProperty]
    public partial double MaxParallelConversions { get; set; }

    [ObservableProperty]
    public partial string DefaultOutputPathTemplate { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int DefaultConflictPolicyIndex { get; set; }

    [ObservableProperty]
    public partial int ThemeIndex { get; set; }

    [ObservableProperty]
    public partial bool StayOpenWhenFinished { get; set; }

    [ObservableProperty]
    public partial bool WriteJobLogs { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsToasts))]
    public partial int ProgressDisplayIndex { get; set; }

    [ObservableProperty]
    public partial int ToastCornerIndex { get; set; }

    [ObservableProperty]
    public partial double ProgressDelaySeconds { get; set; }

    [ObservableProperty]
    public partial double ToastLingerSeconds { get; set; }

    // A policy fixes these. Each is the settings file property it locks.
    public bool MaxParallelLocked => Locked("maxParallelConversions");

    public bool OutputPathLocked => Locked("defaultOutputPathTemplate");

    public bool ConflictLocked => Locked("defaultConflictPolicy");

    public bool JobLogsLocked => Locked("writeJobLogs");

    public bool ProgressDisplayLocked => Locked("progressDisplay");

    public bool ToastCornerLocked => Locked("toastCorner");

    public bool ProgressDelayLocked => Locked("progressDelayMilliseconds");

    public bool ToastLingerLocked => Locked("toastLingerMilliseconds");

    public bool StayOpenLocked => Locked("stayOpenWhenFinished");

    public bool ThemeLocked => Locked("theme");

    /// <summary>True when an administrator manages anything at all, so the page says so once.</summary>
    public bool AnyManaged => AppServices.Settings.Policy.AnyFixed;

    public static IReadOnlyList<string> ProgressDisplayLabels { get; } =
    [
        "Stacked cards in a screen corner",
        "A floating window",
        "A Windows notification",
        "Nothing, unless it fails",
    ];

    public static IReadOnlyList<string> ToastCornerLabels { get; } =
    [
        "Top left",
        "Top right",
        "Bottom left",
        "Bottom right",
    ];

    /// <summary>The corner and linger settings only mean anything for the cards.</summary>
    public bool ShowsToasts => this.ProgressDisplayIndex == (int)ProgressDisplay.Toast;

    public static IReadOnlyList<string> ThemeLabels { get; } = ["Follow Windows", "Light", "Dark"];

    private static readonly string[] ThemeValues = ["System", "Light", "Dark"];

    public static IReadOnlyList<string> ConflictPolicyLabels => ConversionsViewModel.ConflictPolicyLabels;

    public string Version
    {
        get
        {
            string? informational = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return informational?.Split('+')[0] ?? "0.0.0";
        }
    }

    public string DataFolder => HenkanPaths.Root;

    /// <summary>Every tool Henkan can use, and whether this computer has it.</summary>
    public IReadOnlyList<ToolStatus> Tools => [.. AppServices.Registry.Backends
        .Where(b => b.Definition.Kind != BackendKind.Pipeline)
        .OrderBy(b => b.Definition.Name, StringComparer.CurrentCultureIgnoreCase)
        .Select(b => new ToolStatus(b))];

    public string ParallelDescription =>
        $"This PC has {Environment.ProcessorCount} logical processors. FFmpeg and the other tools already use several threads each, so half that number is a sensible ceiling.";

    private static bool Locked(string property) => AppServices.Settings.IsFixed(property);

    /// <summary>Reads the settings in use into the page, without saving anything back.</summary>
    private void Load()
    {
        this.loading = true;

        try
        {
            AppSettings current = AppServices.Settings.Current;
            this.MaxParallelConversions = current.MaxParallelConversions;
            this.DefaultOutputPathTemplate = current.DefaultOutputPathTemplate;
            this.DefaultConflictPolicyIndex = (int)current.DefaultConflictPolicy;
            this.ThemeIndex = Math.Max(0, Array.FindIndex(ThemeValues, t => t.Equals(current.Theme, StringComparison.OrdinalIgnoreCase)));
            this.StayOpenWhenFinished = current.StayOpenWhenFinished;
            this.WriteJobLogs = current.WriteJobLogs;
            this.ProgressDisplayIndex = (int)current.ProgressDisplay;
            this.ToastCornerIndex = (int)current.ToastCorner;
            this.ProgressDelaySeconds = current.ProgressDelayMilliseconds / 1000d;
            this.ToastLingerSeconds = current.ToastLingerMilliseconds / 1000d;
        }
        finally
        {
            this.loading = false;
        }

        // Every lock and the tool list, which a policy or a reload may have changed.
        this.OnPropertyChanged(string.Empty);
    }

    partial void OnMaxParallelConversionsChanged(double value) => this.Save();

    partial void OnDefaultOutputPathTemplateChanged(string value) => this.Save();

    partial void OnDefaultConflictPolicyIndexChanged(int value) => this.Save();

    partial void OnThemeIndexChanged(int value) => this.Save();

    partial void OnStayOpenWhenFinishedChanged(bool value) => this.Save();

    partial void OnWriteJobLogsChanged(bool value) => this.Save();

    partial void OnProgressDisplayIndexChanged(int value) => this.Save();

    partial void OnToastCornerIndexChanged(int value) => this.Save();

    partial void OnProgressDelaySecondsChanged(double value) => this.Save();

    partial void OnToastLingerSecondsChanged(double value) => this.Save();

    private void Save()
    {
        // A NumberBox that is cleared reports NaN; a combo box being rebuilt, -1.
        if (this.loading
            || double.IsNaN(this.MaxParallelConversions) || double.IsNaN(this.ProgressDelaySeconds) || double.IsNaN(this.ToastLingerSeconds)
            || this.ThemeIndex < 0 || this.ProgressDisplayIndex < 0 || this.ToastCornerIndex < 0 || this.DefaultConflictPolicyIndex < 0)
        {
            return;
        }

        AppSettings updated = AppServices.Settings.Current with
        {
            MaxParallelConversions = (int)Math.Round(this.MaxParallelConversions),
            DefaultOutputPathTemplate = this.DefaultOutputPathTemplate.Trim(),
            DefaultConflictPolicy = (FileConflictPolicy)this.DefaultConflictPolicyIndex,
            Theme = ThemeValues[Math.Clamp(this.ThemeIndex, 0, ThemeValues.Length - 1)],
            StayOpenWhenFinished = this.StayOpenWhenFinished,
            WriteJobLogs = this.WriteJobLogs,
            ProgressDisplay = (ProgressDisplay)Math.Clamp(this.ProgressDisplayIndex, 0, ProgressDisplayLabels.Count - 1),
            ToastCorner = (ScreenCorner)Math.Clamp(this.ToastCornerIndex, 0, ToastCornerLabels.Count - 1),
            ProgressDelayMilliseconds = (int)Math.Round(this.ProgressDelaySeconds * 1000),
            ToastLingerMilliseconds = (int)Math.Round(this.ToastLingerSeconds * 1000),
        };

        try
        {
            AppServices.SaveSettings(updated.Normalized());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorReport.Show(App.Current.Window, "Settings not saved", "The settings file could not be written.", ex);
            this.Load();
        }
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{HenkanPaths.Root}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ErrorReport.Show(App.Current.Window, "Could not open the folder", HenkanPaths.Root, ex);
        }
    }

    [RelayCommand]
    private void OpenRepository() =>
        Process.Start(new ProcessStartInfo("https://github.com/MyDrift-user/henkan") { UseShellExecute = true })?.Dispose();
}
