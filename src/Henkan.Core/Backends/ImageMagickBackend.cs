using System.Globalization;
using ImageMagick;
using ImageMagick.Configuration;

namespace Henkan.Core.Backends;

/// <summary>
/// In-process image conversion through Magick.NET.
/// </summary>
/// <remarks>
/// Unlike <see cref="ProcessBackend"/> the execution here is code rather than a
/// command template, but the option <em>schema</em> still comes from the JSON
/// definition. Ranges, defaults, labels and visibility conditions are therefore
/// editable in the same place as everything else; only the set of recognised
/// option identifiers is fixed, and they are listed in docs/backends.md.
/// </remarks>
public sealed class ImageMagickBackend : IConversionBackend
{
    /// <summary>
    /// What ImageMagick may do with a file it is handed.
    /// </summary>
    /// <remarks>
    /// ImageMagick decides what a file is by its content, not its name, so an
    /// "image" can turn out to be a script (MSL, MVG), a list of other files to
    /// read (<c>@names</c>), a URL to fetch, or PostScript for an external
    /// interpreter. None of that is converting a picture, and all of it has been
    /// a way in before. PDF and PostScript can still be written; reading them is
    /// Ghostscript's job, in its own safe mode. External delegates as a whole stay
    /// allowed: SVG asks for Inkscape first and only falls back to the built-in
    /// renderer when it is missing, not when a policy refuses it.
    /// </remarks>
    private const string SecurityPolicy = """
        <policymap>
          <policy domain="coder" rights="none" pattern="{MSL,MVG,URL,HTTP,HTTPS,FTP,EPHEMERAL,SHOW,WIN,X}" />
          <policy domain="coder" rights="write" pattern="{PS,PS2,PS3,EPS,EPI,EPSF,EPSI,EPT,PDF,XPS,PCL}" />
          <policy domain="path" rights="none" pattern="@*" />
        </policymap>
        """;

    /// <summary>Applies <see cref="SecurityPolicy"/> once per process; null when it worked, else why not.</summary>
    private static readonly Lazy<string?> Initialized = new(() =>
    {
        try
        {
            IConfigurationFiles files = ConfigurationFiles.Default;
            files.Policy.Data = SecurityPolicy;
            string folder = Path.Combine(Settings.HenkanPaths.TemporaryDirectory, $"magick-{Environment.ProcessId}");
            Directory.CreateDirectory(folder);
            MagickNET.Initialize(files, folder);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    });

    public ImageMagickBackend(BackendDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        this.Definition = definition;
    }

    public BackendDefinition Definition { get; }

    public BackendAvailability Availability { get; private set; } = BackendAvailability.Unknown;

    public Task<BackendAvailability> ProbeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Without its policy ImageMagick is not run at all.
            if (Initialized.Value is { } problem)
            {
                this.Availability = BackendAvailability.Unavailable($"ImageMagick could not be set up safely: {problem}");
                return Task.FromResult(this.Availability);
            }

            // Touching the native library here surfaces a missing or mismatched
            // runtime as an unavailable backend rather than a crash mid-job.
            string version = MagickNET.Version;
            this.Availability = BackendAvailability.Available(null, version);
        }
        catch (Exception ex)
        {
            this.Availability = BackendAvailability.Unavailable(
                $"The Magick.NET native library could not be loaded: {ex.Message}");
        }

        return Task.FromResult(this.Availability);
    }

    public async Task ExecuteAsync(ConversionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!this.Availability.IsAvailable)
        {
            await this.ProbeAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!this.Availability.IsAvailable)
        {
            throw new ConversionFailedException(
                this.Availability.Reason ?? "Magick.NET is not available.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(Path.GetDirectoryName(context.OutputPath)!);
        context.Write($"Magick.NET {this.Availability.Version}: {context.Target.Label}");

        string operation = context.Target.Operation ?? "convert";

        await Task.Run(
            () =>
            {
                switch (operation.ToLowerInvariant())
                {
                    case "icon":
                        WriteIcon(context, cancellationToken);
                        break;

                    case "animation":
                        WriteAnimation(context, cancellationToken);
                        break;

                    case "combine":
                        WriteCombined(context, cancellationToken);
                        break;

                    default:
                        WriteImage(context, cancellationToken);
                        break;
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (!File.Exists(context.OutputPath))
        {
            throw new ConversionFailedException(
                $"Magick.NET produced no file at \"{context.OutputPath}\".");
        }

        context.Report(1d);
    }

    private static void WriteImage(ConversionContext context, CancellationToken cancellationToken)
    {
        using MagickImage image = Read(context.InputPath);
        cancellationToken.ThrowIfCancellationRequested();

        context.Report(0.25d);
        ApplyCommonOptions(image, context);
        cancellationToken.ThrowIfCancellationRequested();

        context.Report(0.75d);
        Write(image, context);
    }

    /// <summary>
    /// Writes with the format the target asked for rather than letting ImageMagick
    /// guess from the file name. The guess is wrong whenever an extension is
    /// ambiguous, and for a few of them it reaches for an external delegate that
    /// is not installed instead of the coder that is built in.
    /// </summary>
    /// <remarks>
    /// Through a stream, never by name. ImageMagick reads a file name as a small
    /// language: a <c>%</c> is a placeholder, <c>[1]</c> picks a frame, a prefix
    /// names a format, and a path past 260 characters cannot be opened at all.
    /// "50%off.png" came out as "500ff.png".
    /// </remarks>
    private static void Write(IMagickImage<ushort> image, ConversionContext context)
    {
        if (TryResolveFormat(context.Target.OutputExtension, out MagickFormat format))
        {
            using FileStream file = File.Create(context.OutputPath);
            image.Write(file, format);
            return;
        }

        image.Write(context.OutputPath);
    }

    private static void Write(IMagickImageCollection<ushort> frames, ConversionContext context)
    {
        if (TryResolveFormat(context.Target.OutputExtension, out MagickFormat format))
        {
            using FileStream file = File.Create(context.OutputPath);
            frames.Write(file, format);
            return;
        }

        frames.Write(context.OutputPath);
    }

    /// <summary>
    /// Reads through a stream, for the reasons <see cref="Write(IMagickImage{ushort}, ConversionContext)"/> gives.
    /// The content decides the format; only a file whose format cannot be told
    /// from its content, such as TGA, is read as its extension says.
    /// </summary>
    private static MagickImage Read(string path) =>
        ReadWithFallback(path, stream => new MagickImage(stream), (stream, settings) => new MagickImage(stream, settings));

    private static MagickImageCollection ReadAll(string path) =>
        ReadWithFallback(path, stream => new MagickImageCollection(stream), (stream, settings) => new MagickImageCollection(stream, settings));

    private static T ReadWithFallback<T>(string path, Func<Stream, T> read, Func<Stream, MagickReadSettings, T> readAs)
    {
        using FileStream stream = File.OpenRead(path);

        try
        {
            return read(stream);
        }
        catch (MagickException) when (TryResolveFormat(Path.GetExtension(path), out MagickFormat format))
        {
            stream.Position = 0;
            return readAs(stream, new MagickReadSettings { Format = format });
        }
    }

    private static bool TryResolveFormat(string outputExtension, out MagickFormat format) =>
        Enum.TryParse(outputExtension.TrimStart('.'), ignoreCase: true, out format)
        && format != MagickFormat.Unknown;

    /// <summary>
    /// Keeps every frame of an animated source. Reading such a file as a single
    /// image silently throws the animation away and keeps frame one, which is
    /// the wrong answer for a GIF or an APNG.
    /// </summary>
    private static void WriteAnimation(ConversionContext context, CancellationToken cancellationToken)
    {
        using MagickImageCollection frames = ReadAll(context.InputPath);
        cancellationToken.ThrowIfCancellationRequested();

        context.Report(0.25d);

        // Frames of an animation are often stored as differences against what
        // came before. Coalescing makes each one a complete picture, so resizing
        // and the other options act on what the viewer actually sees.
        if (frames.Count > 1)
        {
            frames.Coalesce();
        }

        foreach (IMagickImage<ushort> frame in frames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ApplyCommonOptions(frame, context);
        }

        context.Report(0.75d);

        if (frames.Count > 1)
        {
            frames.Optimize();
        }

        Write(frames, context);
    }

    /// <summary>
    /// Puts every selected image into one file, one page each, in the order
    /// they were selected. For a PDF of scanned pages or a multi-page TIFF.
    /// </summary>
    private static void WriteCombined(ConversionContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> inputs = context.Inputs.Count > 0 ? context.Inputs : [context.InputPath];

        using var pages = new MagickImageCollection();

        for (int i = 0; i < inputs.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            MagickImage page = Read(inputs[i]);
            ApplyCommonOptions(page, context);
            pages.Add(page);

            context.Report(0.8d * (i + 1) / inputs.Count);
        }

        context.Write($"{inputs.Count} image{(inputs.Count == 1 ? string.Empty : "s")} in one file.");
        Write(pages, context);
    }

    /// <summary>
    /// Icons hold several resolutions in one file, so each requested size becomes
    /// its own frame rather than a separate output.
    /// </summary>
    private static void WriteIcon(ConversionContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<int> sizes = ParseSizes(context.Options.GetString("IconSizes"));

        using var frames = new MagickImageCollection();
        using MagickImage source = Read(context.InputPath);
        ApplyCommonOptions(source, context);

        foreach (int size in sizes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IMagickImage<ushort> frame = source.Clone();
            frame.Resize(new MagickGeometry((uint)size, (uint)size) { IgnoreAspectRatio = false });
            frames.Add(frame);
        }

        context.Report(0.75d);
        Write(frames, context);
    }

    private static void ApplyCommonOptions(IMagickImage<ushort> image, ConversionContext context)
    {
        OptionValueLookup options = new(context);

        if (options.TryGetInt("Quality", out int quality) && quality is > 0 and <= 100)
        {
            image.Quality = (uint)quality;
        }

        double rotation = options.GetDouble("Rotation");
        if (Math.Abs(rotation) > double.Epsilon)
        {
            image.Rotate(rotation);
        }

        string resizeMode = options.GetString("ResizeMode") ?? "None";

        if (resizeMode.Equals("Percent", StringComparison.OrdinalIgnoreCase))
        {
            double percent = options.GetDouble("ScalePercent", 100d);
            if (percent > 0d && Math.Abs(percent - 100d) > double.Epsilon)
            {
                image.Resize(new Percentage(percent));
            }
        }
        else if (resizeMode.Equals("Fit", StringComparison.OrdinalIgnoreCase))
        {
            options.TryGetInt("MaxWidth", out int maxWidth);
            options.TryGetInt("MaxHeight", out int maxHeight);

            if (maxWidth > 0 || maxHeight > 0)
            {
                // A zero dimension tells ImageMagick to derive it from the other,
                // which is exactly the "fit inside a box" behaviour wanted here.
                image.Resize(new MagickGeometry((uint)Math.Max(maxWidth, 0), (uint)Math.Max(maxHeight, 0))
                {
                    IgnoreAspectRatio = false,
                });
            }
        }

        // Formats without an alpha channel render transparency as black unless it
        // is composited away first.
        string? background = options.GetString("BackgroundColor");
        if (!string.IsNullOrWhiteSpace(background) && image.HasAlpha)
        {
            try
            {
                image.BackgroundColor = new MagickColor(background);
                image.Alpha(AlphaAction.Remove);
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                context.Write($"Ignoring unrecognised background colour \"{background}\".");
            }
        }

        if (options.GetBoolean("Lossless"))
        {
            image.Settings.SetDefine("webp:lossless", "true");
            image.Settings.SetDefine("heic:lossless", "true");
        }

        if (options.GetBoolean("StripMetadata"))
        {
            image.Strip();
        }
    }

    private static IReadOnlyList<int> ParseSizes(string? value)
    {
        int[] fallback = [16, 32, 48, 256];

        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        List<int> sizes = [.. value
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int size) ? size : 0)
            .Where(size => size is > 0 and <= 1024)
            .Distinct()
            .OrderBy(size => size)];

        return sizes.Count > 0 ? sizes : fallback;
    }

    /// <summary>Thin wrapper so option reads stay terse and consistently coerced.</summary>
    private readonly struct OptionValueLookup(ConversionContext context)
    {
        public string? GetString(string key) => context.Options.GetString(key);

        public bool GetBoolean(string key) => context.Options.GetBoolean(key);

        public double GetDouble(string key, double fallback = 0d) => context.Options.GetDouble(key, fallback);

        public bool TryGetInt(string key, out int value)
        {
            value = context.Options.GetInt32(key, 0);
            return value != 0;
        }
    }
}
