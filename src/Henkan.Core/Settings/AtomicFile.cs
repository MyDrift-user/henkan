namespace Henkan.Core.Settings;

/// <summary>
/// Reads and writes the small files Henkan keeps its state in, so that a crash,
/// a full disk or a power cut in the middle of a write never leaves a half
/// written file behind.
/// </summary>
/// <remarks>
/// A write goes to a temporary file first, is flushed to the disk, and then
/// replaces the real file in one step, keeping the version it replaced as
/// <c>.bak</c>. A read that finds the file missing or unreadable falls back to
/// that copy, so the worst case is losing the last change rather than all of
/// them.
/// </remarks>
public static class AtomicFile
{
    public static string BackupOf(string path) => path + ".bak";

    /// <summary>Writes <paramref name="text"/> to <paramref name="path"/> in one step.</summary>
    public static void WriteAllText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        string temporary = path + ".tmp";

        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(text);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        // Another Henkan, or a virus scanner, reading the file at this moment
        // makes the swap fail for a few milliseconds. That is worth waiting for;
        // anything longer is a real problem and is reported.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    // File.Replace keeps the old file as the backup in the same step.
                    File.Replace(temporary, path, BackupOf(path), ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temporary, path);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>
    /// The text of the file, or of its backup when the file is missing or
    /// <paramref name="isValid"/> rejects it, or null when neither is usable.
    /// </summary>
    /// <param name="usedBackup">True when the text came from the backup.</param>
    public static string? ReadAllText(string path, Func<string, bool> isValid, out bool usedBackup)
    {
        usedBackup = false;

        if (TryRead(path, isValid) is { } text)
        {
            return text;
        }

        if (TryRead(BackupOf(path), isValid) is { } backup)
        {
            usedBackup = true;
            return backup;
        }

        return null;
    }

    /// <summary>Keeps an unreadable file as <c>.broken</c> for whoever wants to look at it.</summary>
    public static void SetAside(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Copy(path, path + ".broken", overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The caller already reports the problem; the copy is a courtesy.
        }
    }

    private static string? TryRead(string path, Func<string, bool> isValid)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            string text = File.ReadAllText(path);
            return isValid(text) ? text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
