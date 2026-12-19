using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Henkan.App.Services;
using Henkan.Core.Settings;
using Henkan.Core.Updates;
using Microsoft.UI.Dispatching;

namespace Henkan.App.ViewModels;

/// <summary>
/// The About and updates page: which version this is, and what there is to do about a newer one.
/// Like the Settings page, every switch is saved the moment it is changed and the page follows the
/// settings underneath it, including a policy that locks them.
/// </summary>
public sealed partial class AboutViewModel : ObservableObject
{
    private readonly DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
    private bool loading;

    public AboutViewModel()
    {
        this.Load();
        AppServices.SettingsChanged += (_, _) => this.Load();

        // The updater works on other threads; the page only changes on its own.
        AppServices.Updater.Changed += (_, _) => this.dispatcher.TryEnqueue(() => this.OnPropertyChanged(string.Empty));
    }

    [ObservableProperty]
    public partial bool CheckForUpdates { get; set; }

    [ObservableProperty]
    public partial bool AutoInstallUpdates { get; set; }

    [ObservableProperty]
    public partial bool UpdatePreReleases { get; set; }

    public string Version => AppServices.CurrentVersion.ToString();

    public string DataFolder => HenkanPaths.Root;

    // A policy that turns updates off locks every row of the page.
    public bool UpdatesDisabled => AppServices.Settings.Policy.DisableUpdates;

    public bool CheckLocked => this.UpdatesDisabled || Locked("checkForUpdates");

    public bool AutoInstallLocked => this.UpdatesDisabled || Locked("autoInstallUpdates");

    public bool PreReleasesLocked => this.UpdatesDisabled || Locked("updatePreReleases");

    /// <summary>Installing by itself needs looking by itself, and a copy Setup installed.</summary>
    public bool AutoInstallApplies => AppServices.Updater.CanInstall && this.CheckForUpdates;

    /// <summary>What installing by itself does, or why it is off here, for the row's tooltip.</summary>
    public string AutoInstallTip => AppServices.Updater.Kind switch
    {
        _ when this.AutoInstallLocked => "Managed by your organization",
        InstallKind.Managed => "This copy was deployed as a package, so new versions come from whoever deploys it, not from Henkan.",
        InstallKind.Unpackaged => "This copy was not installed with Setup, so it cannot install updates itself.",
        _ when !AppServices.Updater.CanInstall => "This copy cannot install updates itself.",
        _ when !this.CheckForUpdates => "Needs Look for updates automatically.",
        _ => "In the background, once no conversion is running. Windows asks for administrator approval first. Off, you install from here.",
    };

    private static UpdateState State => AppServices.Updater.State;

    /// <summary>Spinning while something is being done, in a slot that is always there.</summary>
    public bool UpdateBusy => State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Ready or UpdateState.Installing;

    public bool CanCheckForUpdates => !this.UpdatesDisabled && !this.UpdateBusy;

    public bool CanInstallUpdate =>
        !this.UpdatesDisabled && AppServices.Updater.CanInstall && AppServices.Updater.Offer is not null && State is UpdateState.Available or UpdateState.Failed;

    /// <summary>
    /// The state in the words all three apps use: up to date, a version available, downloading,
    /// installing, failed. Why it failed is in the tooltip.
    /// </summary>
    public string UpdateLabel => State switch
    {
        _ when this.UpdatesDisabled => "Updates",
        UpdateState.Checking => "Checking for updates",
        UpdateState.UpToDate => "Henkan is up to date",
        UpdateState.Available when AppServices.Updater.Offer is { } o => $"Version {o.Version} is available",
        UpdateState.Downloading when AppServices.Updater.Offer is { } o => $"Downloading version {o.Version}",
        UpdateState.Ready when AppServices.Updater.Offer is { } o => $"Version {o.Version} installs once conversions finish",
        UpdateState.Installing when AppServices.Updater.Offer is { } o => $"Installing version {o.Version}",
        UpdateState.Failed => "Update failed",
        _ => "Updates",
    };

    public string UpdateTip => State == UpdateState.Failed ? AppServices.Updater.Problem ?? string.Empty : (this.UpdatesDisabled ? "Your organization deploys new versions of Henkan, so it does not look for updates itself. " : State switch
    {
        UpdateState.Checking => "Looking for a new version on GitHub. ",
        UpdateState.UpToDate => "Henkan is up to date. ",
        UpdateState.Downloading => "Downloading the update and checking its signature. ",
        UpdateState.Idle => "Henkan has not looked for a new version yet. ",
        _ => string.Empty,
    }) + AppServices.Updater.Kind switch
    {
        InstallKind.Managed => "This copy was deployed as a package, so new versions come from whoever deploys it.",
        InstallKind.Unpackaged => "This copy is not installed, so it cannot update itself. New versions are on the releases page.",
        _ => this.UpdatesDisabled ? string.Empty : "The installer asks for administrator approval, then Henkan starts again if it was open.",
    };

    public bool UpdateFailed => State == UpdateState.Failed;

    private static bool Locked(string property) => AppServices.Settings.IsFixed(property);

    /// <summary>Reads the settings in use into the page, without saving anything back.</summary>
    private void Load()
    {
        this.loading = true;

        try
        {
            AppSettings current = AppServices.Settings.Current;
            this.CheckForUpdates = current.CheckForUpdates;
            this.AutoInstallUpdates = current.AutoInstallUpdates;
            this.UpdatePreReleases = current.UpdatePreReleases;
        }
        finally
        {
            this.loading = false;
        }

        // Every lock, which a policy or a reload may have changed.
        this.OnPropertyChanged(string.Empty);
    }

    partial void OnCheckForUpdatesChanged(bool value)
    {
        this.Save();
        this.OnPropertyChanged(nameof(this.AutoInstallApplies));
        this.OnPropertyChanged(nameof(this.AutoInstallTip));
    }

    partial void OnAutoInstallUpdatesChanged(bool value) => this.Save();

    partial void OnUpdatePreReleasesChanged(bool value) => this.Save();

    private void Save()
    {
        if (this.loading)
        {
            return;
        }

        AppSettings updated = AppServices.Settings.Current with
        {
            CheckForUpdates = this.CheckForUpdates,
            AutoInstallUpdates = this.AutoInstallUpdates,
            UpdatePreReleases = this.UpdatePreReleases,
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
    private async Task CheckForUpdatesNow() => await AppServices.Updater.CheckAsync(manual: true);

    // Henkan is closed by the installer and started again afterwards.
    [RelayCommand]
    private async Task InstallUpdate() => await AppServices.Updater.InstallAsync(relaunch: true, automatic: false);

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
