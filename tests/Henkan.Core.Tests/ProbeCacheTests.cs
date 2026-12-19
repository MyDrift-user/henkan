using Henkan.Core.Tools;

namespace Henkan.Core.Tests;

public sealed class ProbeCacheTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "henkan-probe-" + Guid.NewGuid().ToString("n"));

    public ProbeCacheTests() => Directory.CreateDirectory(this.folder);

    public void Dispose() => Directory.Delete(this.folder, recursive: true);

    private string Tool(string content)
    {
        string path = Path.Combine(this.folder, "tool.exe");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void AProbeIsReusedAcrossRunsWhileTheToolIsTheSameFile()
    {
        string cache = Path.Combine(this.folder, "cache.json");
        string tool = this.Tool("one");

        new ProbeCache(cache, "1.0").Put("ffmpeg", tool, "7.1");

        Assert.True(new ProbeCache(cache, "1.0").TryGet("ffmpeg", tool, out string? version));
        Assert.Equal("7.1", version);
    }

    [Fact]
    public void AChangedToolAnotherPathOrAnotherHenkanProbesAgain()
    {
        string cache = Path.Combine(this.folder, "cache.json");
        string tool = this.Tool("one");
        new ProbeCache(cache, "1.0").Put("ffmpeg", tool, "7.1");

        Assert.False(new ProbeCache(cache, "1.1").TryGet("ffmpeg", tool, out _));
        Assert.False(new ProbeCache(cache, "1.0").TryGet("ffmpeg", Path.Combine(this.folder, "other.exe"), out _));
        Assert.False(new ProbeCache(cache, "1.0").TryGet("sevenzip", tool, out _));

        File.WriteAllText(tool, "a newer build");
        Assert.False(new ProbeCache(cache, "1.0").TryGet("ffmpeg", tool, out _));
    }

    [Fact]
    public void ACacheThatDoesNotReadIsEmpty()
    {
        string cache = Path.Combine(this.folder, "cache.json");
        File.WriteAllText(cache, "{ not json");

        Assert.False(new ProbeCache(cache, "1.0").TryGet("ffmpeg", this.Tool("one"), out _));
    }
}
