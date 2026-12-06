using System.Runtime.InteropServices;
using Henkan.Core.Settings;
using Microsoft.Win32;

namespace Henkan.Core.Updates;

/// <summary>What the person and the administrator together allow Henkan to do about updates.</summary>
/// <param name="Disabled">A policy turned updates off: nothing is looked for or installed, not even when asked.</param>
/// <param name="Check">Look for a new version by itself.</param>
/// <param name="AutoInstall">Install a found version by itself. Only ever together with <paramref name="Check"/>.</param>
/// <param name="PreReleases">Offer pre-releases too.</param>
public readonly record struct UpdateRules(bool Disabled, bool Check, bool AutoInstall, bool PreReleases)
{
    /// <summary>
    /// Order of precedence, strongest first: the policy that turns updates off, values a policy fixes,
    /// the person's own choice, defaults a policy sets, the built-in defaults. The settings store has
    /// already folded the last four into <paramref name="settings"/>.
    /// </summary>
    public static UpdateRules Resolve(AppSettings settings, Policy policy)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.DisableUpdates)
        {
            return new UpdateRules(true, false, false, false);
        }

        return new UpdateRules(false, settings.CheckForUpdates, settings.CheckForUpdates && settings.AutoInstallUpdates, settings.UpdatePreReleases);
    }
}

/// <summary>How this copy of Henkan got onto the computer, which decides who may update it.</summary>
public enum InstallKind
{
    /// <summary>Installed by Henkan's Setup, which Henkan can run again for a newer version.</summary>
    Setup,

    /// <summary>A package from a deployment tool. Updating it is that tool's job.</summary>
    Managed,

    /// <summary>Not installed at all, such as a build run from a folder.</summary>
    Unpackaged,
}

public static class InstallKinds
{
    /// <summary>The identifier of Henkan.iss, whose uninstall entry says Setup installed this copy.</summary>
    public const string SetupAppId = "{6C1F7A2E-3B8D-4E59-9A41-0D2F6B8C7E13}";

    public static InstallKind Classify(bool packaged, bool setupRecord) =>
        !packaged ? InstallKind.Unpackaged : setupRecord ? InstallKind.Setup : InstallKind.Managed;

    public static InstallKind Detect()
    {
        if (!OperatingSystem.IsWindows())
        {
            return InstallKind.Unpackaged;
        }

        uint length = 0;

        // 15700 is APPMODEL_ERROR_NO_PACKAGE.
        bool packaged = GetCurrentPackageFullName(ref length, null) != 15700;
        bool setupRecord = false;

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{SetupAppId}_is1");
            setupRecord = key is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            // Cannot tell; treated as managed, which never updates by itself.
        }

        return Classify(packaged, setupRecord);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint length, [Out] char[]? name);
}
