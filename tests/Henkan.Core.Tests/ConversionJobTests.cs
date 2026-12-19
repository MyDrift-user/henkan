using Henkan.Core.Backends;
using Henkan.Core.Conversion;
using Henkan.Core.Presets;
using Henkan.Core.Settings;
using Henkan.Core.Tools;

namespace Henkan.Core.Tests;

/// <summary>What a job leaves behind when it fails, and what it does with the originals.</summary>
public sealed class ConversionJobTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "henkan-tests-" + Guid.NewGuid().ToString("n"));

    public ConversionJobTests() => Directory.CreateDirectory(this.directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task AFailedOverwriteKeepsTheFileItWouldHaveReplaced()
    {
        string broken = Path.Combine(this.directory, "broken.png");
        File.WriteAllBytes(broken, [0, 1, 2, 3]);
        string existing = Path.Combine(this.directory, "broken.jpg");
        File.WriteAllText(existing, "the old result");

        ConversionJob job = await this.RunAsync(broken, Preset.Create("To JPEG", "imagemagick/jpg") with { ConflictPolicy = FileConflictPolicy.Overwrite });

        Assert.Equal(ConversionState.Failed, job.State);
        Assert.Equal("the old result", File.ReadAllText(existing));
    }

    [Fact]
    public async Task AnOverwriteThatWorksReplacesTheFile()
    {
        string source = this.CreateImage("picture.png");
        string existing = Path.Combine(this.directory, "picture.jpg");
        File.WriteAllText(existing, "the old result");

        ConversionJob job = await this.RunAsync(source, Preset.Create("To JPEG", "imagemagick/jpg") with { ConflictPolicy = FileConflictPolicy.Overwrite });

        Assert.Equal(ConversionState.Succeeded, job.State);
        Assert.Equal(existing, job.OutputPath);
        Assert.NotEqual("the old result", File.ReadAllText(existing));
    }

    [Fact]
    public async Task AnOriginalThatCannotBeDeletedDoesNotCostTheResult()
    {
        string source = this.CreateImage("locked.png");

        // Readable, but not deletable while this is open.
        using (new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ConversionJob job = await this.RunAsync(source, Preset.Create("To JPEG", "imagemagick/jpg") with { AfterConversion = InputAction.Delete });

            Assert.Equal(ConversionState.Succeeded, job.State);
            Assert.True(File.Exists(job.OutputPath));
            Assert.Contains("original", job.Message);
        }
    }

    [Fact]
    public async Task ImageMagickRefusesScriptsAndFileLists()
    {
        string script = Path.Combine(this.directory, "script.png");
        File.WriteAllText(script, "push graphic-context\nviewbox 0 0 64 64\nfill red\nrectangle 0,0 10,10\npop graphic-context\n");
        string picture = this.CreateImage("listed.png");
        string list = Path.Combine(this.directory, "list.txt");
        File.WriteAllText(list, picture);

        // Probing applies the policy, as it does before every real conversion.
        var registry = new BackendRegistry(new ToolLocator());
        await registry.ReloadAsync(TestContext.Current.CancellationToken);
        Assert.True(registry.FindTarget("imagemagick/png")?.IsAvailable);

        Assert.ThrowsAny<ImageMagick.MagickException>(() => new ImageMagick.MagickImage("mvg:" + script));
        Assert.ThrowsAny<ImageMagick.MagickException>(() => new ImageMagick.MagickImage("msl:" + script));
        Assert.ThrowsAny<ImageMagick.MagickException>(() => new ImageMagick.MagickImage("@" + list));
    }

    [Fact]
    public void LeftoverScratchIsRemovedButCurrentWorkIsNot()
    {
        string old = Directory.CreateDirectory(Path.Combine(this.directory, "old")).FullName;
        string current = Directory.CreateDirectory(Path.Combine(this.directory, "current")).FullName;
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));

        HenkanPaths.CleanTemporaryDirectory(this.directory, TimeSpan.FromDays(1));

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(current));
    }

    private async Task<ConversionJob> RunAsync(string source, Preset preset)
    {
        var registry = new BackendRegistry(new ToolLocator());
        await registry.ReloadAsync(TestContext.Current.CancellationToken);
        using var queue = new ConversionQueue(registry, 1);

        var finished = new TaskCompletionSource();
        queue.AllFinished += (_, _) => finished.TrySetResult();

        ConversionJob job = Assert.Single(queue.Enqueue([source], preset));

        if (!job.IsFinished)
        {
            await finished.Task.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        }

        return job;
    }

    private string CreateImage(string name)
    {
        string path = Path.Combine(this.directory, name);

        using var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.CornflowerBlue, 64, 48);
        image.Write(path);

        return path;
    }
}
