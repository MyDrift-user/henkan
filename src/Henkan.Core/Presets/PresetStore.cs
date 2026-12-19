using System.Text.Json;
using Henkan.Core.Settings;

namespace Henkan.Core.Presets;

/// <summary>
/// Loads and saves the user's presets, and the ones an administrator deploys.
/// </summary>
/// <remarks>
/// <para>
/// On first run a small starter set is written out. They are ordinary presets
/// with nothing special about them, so the first thing a user does can be to
/// delete or rewrite the lot.
/// </para>
/// <para>
/// A policy can name a file of presets in the same format. Fixed, they are
/// added to everyone's menu, locked, and never written to the user's file.
/// As a default, they are copied into the user's own list once, by
/// <see cref="AddDefaults"/>.
/// </para>
/// </remarks>
public sealed class PresetStore
{
    /// <summary>Prefix of a managed entry's id, so it never collides with one of the user's own.</summary>
    public const string ManagedIdPrefix = "policy-";

    private readonly string path;
    private readonly Func<Policy> readPolicy;
    private List<Preset> presets = [];
    private List<Preset> managed = [];

    public PresetStore(string? path = null, Func<Policy>? policy = null)
    {
        this.path = path ?? HenkanPaths.PresetsFile;
        this.readPolicy = policy ?? Policy.Read;
    }

    /// <summary>
    /// Every entry in use: the managed ones, then the user's own, unless a
    /// policy allows only the managed ones.
    /// </summary>
    public IReadOnlyList<Preset> Presets
    {
        get
        {
            ManagedState state = this.policyState;
            return state.OwnLocked ? state.Entries : [.. state.Entries, .. this.presets];
        }
    }

    /// <summary>The user's own entries, whether a policy shows them or not.</summary>
    public IReadOnlyList<Preset> OwnPresets => this.presets;

    /// <summary>True when a policy allows only the entries it deploys, so the user's own cannot be changed.</summary>
    public bool OwnLocked => this.policyState.OwnLocked;

    public string? LastError { get; private set; }

    /// <summary>Why the managed entries could not be read, when a policy names a file that is not usable.</summary>
    public string? PolicyError => this.policyState.Error;

    /// <summary>
    /// What the policy deploys, replaced in one step. The policy is re-read on a
    /// background thread while the window and the menu read the entries; a reader
    /// in between must see the old entries or the new ones, never none.
    /// </summary>
    private volatile ManagedState policyState = new([], false, null);

    private sealed record ManagedState(List<Preset> Entries, bool OwnLocked, string? Error);

    public IReadOnlyList<Preset> Load()
    {
        this.LastError = null;
        this.LoadPolicy(this.readPolicy());

        bool exists = File.Exists(this.path) || File.Exists(AtomicFile.BackupOf(this.path));

        if (!exists)
        {
            this.presets = [.. CreateStarterPresets()];
            this.Write();
            return this.Presets;
        }

        string? json = AtomicFile.ReadAllText(this.path, text => Parse(text) is not null, out bool usedBackup);

        if (json is null)
        {
            this.LastError = "Your menu entries could not be read, and neither could the copy kept before the last change. The file is kept as presets.json.broken.";
            AtomicFile.SetAside(this.path);
            this.presets = [];
        }
        else
        {
            if (usedBackup)
            {
                this.LastError = "Your menu entries could not be read. The copy kept before the last change is in use.";
                AtomicFile.SetAside(this.path);
            }

            this.presets = PresetList.Normalize(Parse(json)!);
        }

        return this.Presets;
    }

    /// <summary>Reads the policy's managed entries again, for a policy that changed while the app runs.</summary>
    public void LoadPolicy(Policy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.MenuEntriesFile is not { } file)
        {
            this.policyState = new([], policy.DisableOwnMenuEntries, null);
            return;
        }

        (List<Preset>? entries, string? error) = ReadPolicyFile(file);

        List<Preset> managed = [.. (entries ?? []).Select((p, i) => p with
        {
            Id = ManagedIdPrefix + p.Id,
            IsManaged = true,

            // Shown beside the user's own entry for the same conversion
            // rather than in its place.
            IsVariant = true,
            SortOrder = i * 10 - 100_000,
        })];

        this.policyState = new(managed, policy.DisableOwnMenuEntries, error);
    }

    /// <summary>
    /// Copies the entries of the policy's default file that are not in
    /// <paramref name="alreadyAdded"/> into the user's own list, and returns the
    /// ids of every entry in that file, for the caller to remember.
    /// </summary>
    /// <remarks>
    /// An entry is added once. One the user deletes afterwards stays deleted,
    /// and one they change keeps their change when the file is updated.
    /// </remarks>
    public IReadOnlyList<string> AddDefaults(Policy policy, IReadOnlyCollection<string> alreadyAdded)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(alreadyAdded);

        if (policy.DefaultMenuEntriesFile is not { } file || this.OwnLocked)
        {
            return [.. alreadyAdded];
        }

        (List<Preset>? entries, string? error) = ReadPolicyFile(file);

        if (entries is null)
        {
            this.policyState = this.policyState with { Error = error };
            return [.. alreadyAdded];
        }

        var seen = new HashSet<string>(alreadyAdded, StringComparer.OrdinalIgnoreCase);
        int order = PresetList.NextSortOrder(this.presets);
        List<Preset> added = [];

        foreach (Preset entry in entries)
        {
            if (seen.Add(entry.Id) && this.presets.All(p => !p.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)))
            {
                added.Add(entry with { SortOrder = order });
                order += 10;
            }
        }

        if (added.Count > 0)
        {
            this.Save([.. this.presets, .. added]);
        }

        return [.. seen];
    }

    /// <summary>
    /// Saves the user's own entries. Managed ones in <paramref name="values"/> are
    /// left out, and nothing is written while a policy locks the user's own.
    /// </summary>
    public void Save(IEnumerable<Preset> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        if (this.OwnLocked)
        {
            return;
        }

        this.presets = PresetList.Normalize(values
            .Where(p => !p.IsManaged)
            .OrderBy(p => p.SortOrder)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase));

        this.Write();
    }

    private void Write() =>
        AtomicFile.WriteAllText(this.path, JsonSerializer.Serialize(this.presets, JsonDefaults.Options));

    private static List<Preset>? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<Preset>>(json, JsonDefaults.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (List<Preset>? Entries, string? Error) ReadPolicyFile(string file)
    {
        try
        {
            List<Preset>? entries = Parse(File.ReadAllText(file));
            return entries is null
                ? (null, $"The menu entries file {file} set by policy is not a list of menu entries.")
                : (entries, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, $"The menu entries file {file} set by policy could not be read ({ex.Message}).");
        }
    }

    public Preset? Find(string id) =>
        this.Presets.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Presets offering themselves for a file with the given extension.</summary>
    public IEnumerable<Preset> ForExtension(string inputExtension, bool contextMenuOnly = false) =>
        this.Presets
            .Where(p => !contextMenuOnly || p.ShowInContextMenu)
            .Where(p => p.Accepts(inputExtension))
            .OrderBy(p => p.SortOrder);

    /// <summary>
    /// The set written on first run.
    /// </summary>
    /// <remarks>
    /// None of these names an input extension. A preset that says nothing
    /// inherits whatever its target can read, so the Explorer menu follows the
    /// backend definitions instead of a second list that drifts out of step.
    /// Presets whose backend is not installed never reach the menu, so listing a
    /// LibreOffice conversion here costs nothing on a machine without it.
    /// </remarks>
    public static IEnumerable<Preset> CreateStarterPresets() => Materialise(Starters, 0);

    /// <summary>The newest starter set. Raise it when adding to <see cref="Starters"/>.</summary>
    public const int StarterVersion = 2;

    /// <summary>
    /// Adds the starter entries introduced after <paramref name="seenVersion"/>
    /// whose conversion has no entry yet, and saves when anything was added.
    /// </summary>
    /// <remarks>
    /// Only newer sets are considered, so an entry from a set the user already
    /// had and then deleted does not come back. A conversion that already has an
    /// entry, shown in the menu or not, is left exactly as the user set it.
    /// </remarks>
    public int AddNewStarters(int seenVersion)
    {
        var taken = new HashSet<string>(this.presets.Select(p => p.TargetKey), StringComparer.OrdinalIgnoreCase);
        int order = PresetList.NextSortOrder(this.presets) - 10;

        List<Preset> added = [.. Materialise(Starters.Where(s => s.Since > seenVersion && !taken.Contains(s.TargetKey)), order)];

        if (added.Count > 0)
        {
            this.Save([.. this.presets, .. added]);
        }

        return added.Count;
    }

    private static IEnumerable<Preset> Materialise(IEnumerable<Starter> starters, int order)
    {
        foreach (Starter starter in starters)
        {
            order += 10;
            Preset preset = Preset.Create(starter.Name, starter.TargetKey) with { SortOrder = order };
            yield return starter.Output is null ? preset : preset with { OutputPathTemplate = starter.Output };
        }
    }

    private sealed record Starter(string Name, string TargetKey, int Since = 1, string? Output = null);

    /// <summary>
    /// The entries a new installation starts with, in menu order.
    /// </summary>
    /// <remarks>
    /// None of these names an input extension. An entry that says nothing
    /// inherits whatever its conversion can read, so the Explorer menu follows the
    /// backend definitions instead of a second list that drifts out of step.
    /// Entries whose backend is not installed never reach the menu, so listing a
    /// LibreOffice conversion here costs nothing on a machine without it. The
    /// menu groups by kind once a file has more than a handful of entries, so a
    /// long list here does not make a long menu.
    /// </remarks>
    private static IEnumerable<Starter> Starters =>
    [
        // Audio and video.
        new("To MP3", "ffmpeg/mp3"),
        new("To AAC (M4A)", "ffmpeg/aac"),
        new("To FLAC", "ffmpeg/flac"),
        new("To Opus", "ffmpeg/opus"),
        new("To WAV", "ffmpeg/wav"),
        new("To MP4 (H.264)", "ffmpeg/mp4"),
        new("To MKV", "ffmpeg/mkv"),
        new("To WebM", "ffmpeg/webm"),
        new("To MOV", "ffmpeg/mov"),
        new("To GIF", "ffmpeg/gif"),
        new("To animated WebP", "ffmpeg/webp-animated"),
        new("To animated PNG", "ffmpeg/apng"),
        new("Grab a frame (PNG)", "ffmpeg/frame-png"),

        // Images.
        new("To PNG", "imagemagick/png"),
        new("To JPEG", "imagemagick/jpg"),
        new("To WebP", "imagemagick/webp"),
        new("To AVIF", "imagemagick/avif"),
        new("To TIFF", "imagemagick/tiff"),
        new("To icon (ICO)", "imagemagick/ico"),
        new("Images to PDF", "pipeline/image-doc-pdf"),

        // PDF and PostScript.
        new("Shrink PDF", "ghostscript/pdf"),
        new("PDF to PNG", "ghostscript/png"),
        new("PDF to JPEG", "ghostscript/jpg"),
        new("PDF to WebP", "pipeline/pdf-webp"),
        new("PDF to text", "ghostscript/txt"),

        // Documents. These point at the multi-step backend rather than at Office
        // or LibreOffice directly, so one entry covers whichever of the two is
        // installed instead of the menu carrying a near-duplicate for each.
        new("To PDF", "pipeline/text-pdf"),
        new("To Word (DOCX)", "pipeline/text-docx"),
        new("To Rich text (RTF)", "pipeline/text-rtf"),
        new("To plain text", "pipeline/text-txt"),
        new("Document to PNG", "pipeline/text-png"),

        new("To PDF (spreadsheet)", "pipeline/sheet-pdf"),
        new("To Excel (XLSX)", "pipeline/sheet-xlsx"),
        new("To CSV", "pipeline/sheet-csv"),
        new("Spreadsheet to PNG", "pipeline/sheet-png"),

        // Archives. These accept anything, so they show up on every file: a
        // plain file goes into the archive, an archive is converted into it.
        new("To ZIP", "sevenzip/zip"),
        new("To 7z", "sevenzip/7z"),
        new("Extract", "sevenzip/extract"),

        new("To PDF (slides)", "pipeline/slides-pdf"),
        new("To PowerPoint (PPTX)", "pipeline/slides-pptx"),
        new("Slides to PNG", "pipeline/slides-png"),

        // Set 2: the rest of what people reach for day to day.
        new("To PDF/A", "pipeline/text-pdfa", 2),
        new("To Word 97-2003 (DOC)", "pipeline/text-doc", 2),
        new("To Word with macros (DOCM)", "pipeline/text-docm", 2),
        new("To Word template (DOTX)", "pipeline/text-dotx", 2),
        new("To Word template with macros (DOTM)", "office/word-dotm", 2),
        new("To OpenDocument text (ODT)", "pipeline/text-odt", 2),
        new("To HTML", "pipeline/text-html", 2),
        new("To EPUB", "pipeline/text-epub", 2),
        new("To XPS", "office/word-xps", 2),

        new("To Excel 97-2003 (XLS)", "pipeline/sheet-xls", 2),
        new("To Excel with macros (XLSM)", "pipeline/sheet-xlsm", 2),
        new("To Excel binary (XLSB)", "office/excel-xlsb", 2),
        new("To Excel template (XLTX)", "pipeline/sheet-xltx", 2),
        new("To OpenDocument spreadsheet (ODS)", "pipeline/sheet-ods", 2),
        new("To HTML (spreadsheet)", "pipeline/sheet-html", 2),

        new("To PowerPoint 97-2003 (PPT)", "pipeline/slides-ppt", 2),
        new("To PowerPoint with macros (PPTM)", "pipeline/slides-pptm", 2),
        new("To PowerPoint show (PPSX)", "pipeline/slides-ppsx", 2),
        new("To PowerPoint template (POTX)", "pipeline/slides-potx", 2),
        new("To OpenDocument presentation (ODP)", "pipeline/slides-odp", 2),
        new("To video (MP4)", "office/powerpoint-mp4", 2),

        new("Merge PDFs", "ghostscript/merge", 2, "{inputDir}\\{inputName} merged.{outputExt}"),
        new("To PDF/A (archival)", "ghostscript/pdfa", 2),
        new("PDF to TIFF", "ghostscript/tiff", 2),

        new("To BMP", "imagemagick/bmp", 2),
        new("To JPEG XL", "imagemagick/jxl", 2),
        new("Images into one PDF", "imagemagick/pdf-combined", 2, "{inputDir}\\{inputName} and more.{outputExt}"),

        new("To OGG Vorbis", "ffmpeg/ogg", 2),
        new("To WMA", "ffmpeg/wma", 2),
        new("To ALAC (Apple Lossless)", "ffmpeg/alac", 2),
        new("To AIFF", "ffmpeg/aiff", 2),
        new("To iPhone ringtone (M4R)", "ffmpeg/m4r", 2),
        new("Extract the audio untouched", "ffmpeg/audio-copy", 2),

        new("To MP4 (H.265, smaller)", "ffmpeg/mp4-hevc", 2),
        new("To AVI", "ffmpeg/avi", 2),
        new("To WMV", "ffmpeg/wmv", 2),
        new("Remove the sound", "ffmpeg/mp4-mute", 2),
        new("Grab a frame (JPEG)", "ffmpeg/frame-jpg", 2),

        new("To TAR.GZ", "sevenzip/tar-gz", 2),
    ];
}
