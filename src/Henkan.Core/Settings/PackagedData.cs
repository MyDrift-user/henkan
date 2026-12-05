using System.Runtime.InteropServices;

namespace Henkan.Core.Settings;

/// <summary>
/// Brings the data of an install from before Henkan kept it in the real
/// %LocalAppData%\Henkan into that folder.
/// </summary>
/// <remarks>
/// Windows used to redirect what the package wrote under AppData into a private
/// copy inside the package's own folder. Explorer's view of %LocalAppData%\Henkan
/// did not show it, "Open data folder" opened a folder without it, and removing
/// the package deleted it. The manifest now turns that redirection off, which
/// hides the private copy, so its files are copied over once, by whichever of
/// the app and henkanc starts first and finds the real folder without settings
/// or menu entries of its own.
/// </remarks>
public static class PackagedData
{
    /// <summary>Copies the private copy over, and returns where it came from, or null when there was nothing to do.</summary>
    public static string? MoveToRealFolder()
    {
        if (PrivateCopy() is not { } packaged || !Directory.Exists(packaged)
            || File.Exists(HenkanPaths.SettingsFile) || File.Exists(HenkanPaths.PresetsFile))
        {
            return null;
        }

        foreach (string file in Directory.EnumerateFiles(packaged, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(HenkanPaths.Root, Path.GetRelativePath(packaged, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            if (!File.Exists(target))
            {
                File.Copy(file, target);
            }
        }

        return packaged;
    }

    /// <summary>Where the package's redirected %LocalAppData%\Henkan was, or null when not packaged.</summary>
    private static string? PrivateCopy()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        uint length = 0;

        // 15700 is APPMODEL_ERROR_NO_PACKAGE: a plain build has no private copy.
        if (GetCurrentPackageFamilyName(ref length, null) != 122 || length == 0)
        {
            return null;
        }

        char[] name = new char[length];

        if (GetCurrentPackageFamilyName(ref length, name) != 0)
        {
            return null;
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Packages",
            new string(name, 0, (int)length - 1),
            "LocalCache",
            "Local",
            "Henkan");
    }

    // 122 is ERROR_INSUFFICIENT_BUFFER, the answer when asked for the length.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFamilyName(ref uint packageFamilyNameLength, [Out] char[]? packageFamilyName);
}
