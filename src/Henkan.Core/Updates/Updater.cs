using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Headers;

namespace Henkan.Core.Updates;

public enum UpdateState
{
    Idle,
    Checking,
    UpToDate,

    /// <summary>A newer version exists and nothing has been done about it yet.</summary>
    Available,

    Downloading,

    /// <summary>Downloaded and checked, waiting for the conversions that are running to finish.</summary>
    Ready,

    Installing,
    Failed,
}

/// <summary>
/// Looks for a new Henkan on GitHub, downloads and checks it, and runs its installer.
/// </summary>
/// <remarks>
/// A failure to reach GitHub is retried later with a growing pause and said nowhere, unless a person
/// asked for the check. An installer is only run once <see cref="UpdateVerifier"/> has accepted it, from
/// a file held open so it cannot change in between, and never while a conversion runs.
/// </remarks>
public sealed class Updater : IDisposable
{
    public const string Repository = "MyDrift-user/henkan";

    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);
    private static readonly TimeSpan FirstCheckAfter = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(5);

    private readonly VersionNumber current;
    private readonly Func<UpdateRules> rules;
    private readonly Func<bool> busy;
    private readonly UpdateVerifier verifier;
    private readonly HttpClient http;
    private readonly string folder;
    private readonly Func<string, string, Task<int>> run;
    private readonly Action<string> log;
    private readonly SemaphoreSlim gate = new(1, 1);
    private int failures;
    private string? declined;
    private string? refused;
    private FileStream? held;

    /// <param name="run">Runs an installer with these arguments and returns its exit code. Throws <see cref="Win32Exception"/> 1223 when approval is declined.</param>
    public Updater(
        VersionNumber current,
        InstallKind kind,
        Func<UpdateRules> rules,
        Func<bool> busy,
        UpdateVerifier verifier,
        HttpClient http,
        string folder,
        Func<string, string, Task<int>>? run = null,
        Action<string>? log = null)
    {
        this.current = current;
        this.Kind = kind;
        this.rules = rules;
        this.busy = busy;
        this.verifier = verifier;
        this.http = http;
        this.folder = folder;
        this.run = run ?? RunElevated;
        this.log = log ?? (_ => { });
    }

    public InstallKind Kind { get; }

    public UpdateState State { get; private set; }

    public UpdateOffer? Offer { get; private set; }

    /// <summary>What went wrong, while <see cref="State"/> is <see cref="UpdateState.Failed"/>.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether this copy can be updated by Henkan itself.</summary>
    public bool CanInstall => this.Kind == InstallKind.Setup;

    /// <summary>Raised from whichever thread changed the state.</summary>
    public event EventHandler? Changed;

    /// <summary>The feed to ask. A build made for testing the updater can point it elsewhere.</summary>
    public static string FeedUrl
    {
        get
        {
#if UPDATE_TEST
            if (Environment.GetEnvironmentVariable("HENKAN_UPDATE_FEED") is { Length: > 0 } feed)
            {
                return feed;
            }
#endif
            return $"https://api.github.com/repos/{Repository}/releases?per_page=30";
        }
    }

    /// <summary>
    /// Asks GitHub once. Returns true when it could be reached. A person's own check says so when it
    /// fails; the automatic ones stay quiet.
    /// </summary>
    public async Task<bool> CheckAsync(bool manual, CancellationToken cancel = default)
    {
        UpdateRules rule = this.rules();

        if (rule.Disabled)
        {
            return true;
        }

        await this.gate.WaitAsync(cancel).ConfigureAwait(false);

        try
        {
            if (this.State is UpdateState.Downloading or UpdateState.Ready or UpdateState.Installing)
            {
                return true;
            }

            UpdateState before = this.State;
            this.Set(UpdateState.Checking);

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var request = new HttpRequestMessage(HttpMethod.Get, FeedUrl);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                using HttpResponseMessage response = await this.http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                this.Offer = ReleaseFeed.Select(ReleaseFeed.Parse(json), this.current, rule.PreReleases);
                this.failures = 0;
                this.Set(this.Offer is null ? UpdateState.UpToDate : UpdateState.Available);
                return true;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or OperationCanceledException && !cancel.IsCancellationRequested)
            {
                this.failures++;
                this.log($"Update check failed: {ex.Message}");

                if (manual)
                {
                    this.Set(UpdateState.Failed, "Could not reach GitHub to look for updates.");
                }
                else
                {
                    this.Set(before == UpdateState.Checking ? UpdateState.Idle : before);
                }

                return false;
            }
        }
        finally
        {
            this.gate.Release();
        }
    }

    /// <summary>
    /// Downloads and checks the offered installer, waits until nothing is converting, and runs it.
    /// </summary>
    /// <param name="relaunch">Start Henkan again afterwards. Henkan is closed by the installer.</param>
    public async Task InstallAsync(bool relaunch, bool automatic, CancellationToken cancel = default)
    {
        if (this.rules().Disabled || this.Offer is not { } offer || !this.CanInstall)
        {
            return;
        }

        await this.gate.WaitAsync(cancel).ConfigureAwait(false);

        try
        {
            if (this.State is UpdateState.Downloading or UpdateState.Ready or UpdateState.Installing)
            {
                return;
            }

            this.Set(UpdateState.Downloading);

            try
            {
                string path = await this.DownloadAsync(offer, cancel).ConfigureAwait(false);
                this.held?.Dispose();

                // Read and shared only for reading: nobody can change the file between the check and the run.
                this.held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                (byte[]? sums, byte[]? signature) = await this.DownloadChecksumsAsync(offer, cancel).ConfigureAwait(false);
                this.verifier.Verify(offer, this.held, path, sums, signature);

                this.Set(UpdateState.Ready);

                while (this.busy())
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), cancel).ConfigureAwait(false);
                }

                this.Set(UpdateState.Installing);
                this.log($"Installing {offer.Version} from {path}");
                string args = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH={(relaunch ? 1 : 0)} \"/LOG={Path.Combine(this.folder, "setup.log")}\"";
                int code = await this.run(path, args).ConfigureAwait(false);

                // Henkan is normally gone by now: the installer closes it. Getting here means it did not.
                this.log($"The installer ended with {code}");
                this.Set(code == 0 ? UpdateState.Idle : UpdateState.Failed, code == 0 ? null : $"The installer stopped with code {code}. Henkan was not updated.");
            }
            catch (UpdateRefusedException ex)
            {
                this.refused = offer.Version.ToString();
                this.held?.Dispose();
                this.held = null;
                this.log($"Refused {offer.Version}: {ex.Message}");
                this.Set(UpdateState.Failed, $"The update was not installed. {ex.Message}");
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                this.declined = offer.Version.ToString();
                this.log("Administrator approval was declined.");
                this.Set(UpdateState.Available, automatic ? null : "Administrator approval was declined.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                // Closing while it waited or downloaded: the offer still stands.
                this.Set(UpdateState.Available);
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException or Win32Exception)
            {
                this.failures++;
                this.log($"Update download failed: {ex.Message}");
                this.Set(automatic ? UpdateState.Available : UpdateState.Failed, automatic ? null : "Could not download the update.");
            }
        }
        finally
        {
            this.gate.Release();
        }
    }

    /// <summary>The background loop: look now and then, and install by itself when the rules say so.</summary>
    public async Task RunAsync(Func<bool> windowOpen, CancellationToken cancel)
    {
        try
        {
            await Task.Delay(FirstCheckAfter, cancel).ConfigureAwait(false);

            while (!cancel.IsCancellationRequested)
            {
                UpdateRules rule = this.rules();
                TimeSpan wait = TimeSpan.FromMinutes(1);

                if (!rule.Disabled && rule.Check)
                {
                    bool reached = await this.CheckAsync(false, cancel).ConfigureAwait(false);

                    if (this.Offer is { } offer && rule.AutoInstall && this.CanInstall && this.State == UpdateState.Available
                        && offer.Version.ToString() != this.declined && offer.Version.ToString() != this.refused)
                    {
                        await this.InstallAsync(windowOpen(), true, cancel).ConfigureAwait(false);
                    }

                    wait = reached ? CheckEvery : BackoffAfter(this.failures);
                }

                await Task.Delay(wait, cancel).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Closing.
        }
    }

    /// <summary>5 minutes, then 10, 20 and so on, never longer than the normal pause.</summary>
    public static TimeSpan BackoffAfter(int failures) =>
        failures <= 0 ? CheckEvery : TimeSpan.FromTicks(Math.Min(CheckEvery.Ticks, FirstRetry.Ticks << Math.Min(failures - 1, 8)));

    public void Dispose()
    {
        this.held?.Dispose();
        this.gate.Dispose();
    }

    private async Task<string> DownloadAsync(UpdateOffer offer, CancellationToken cancel)
    {
        string directory = Path.Combine(this.folder, offer.Version.ToString());
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, Path.GetFileName(offer.Setup.Name));
        this.CheckSource(offer.Setup.Url);

        using HttpResponseMessage response = await this.http.GetAsync(offer.Setup.Url, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using (FileStream file = new(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await using Stream body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            await body.CopyToAsync(file, cancel).ConfigureAwait(false);
        }

        return path;
    }

    private async Task<(byte[]?, byte[]?)> DownloadChecksumsAsync(UpdateOffer offer, CancellationToken cancel)
    {
        if (offer.Checksums is null || offer.ChecksumSignature is null)
        {
            return (null, null);
        }

        this.CheckSource(offer.Checksums.Url);
        this.CheckSource(offer.ChecksumSignature.Url);
        return (
            await this.http.GetByteArrayAsync(offer.Checksums.Url, cancel).ConfigureAwait(false),
            await this.http.GetByteArrayAsync(offer.ChecksumSignature.Url, cancel).ConfigureAwait(false));
    }

    /// <summary>Only files of this repository's releases are downloaded, whatever the feed says.</summary>
    private void CheckSource(string url)
    {
#if UPDATE_TEST
        _ = url;
#else
        if (!url.StartsWith($"https://github.com/{Repository}/releases/download/", StringComparison.Ordinal))
        {
            throw new UpdateRefusedException("The release points outside Henkan's releases.");
        }
#endif
    }

    /// <summary>Removes downloads of versions other than the one offered, and the installer after it has run.</summary>
    public void CleanFolder()
    {
        if (!Directory.Exists(this.folder))
        {
            return;
        }

        foreach (string directory in Directory.EnumerateDirectories(this.folder))
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Held by an installer that is still running.
            }
        }
    }

    private void Set(UpdateState state, string? problem = null)
    {
        this.State = state;
        this.Problem = problem;
        this.Changed?.Invoke(this, EventArgs.Empty);
    }

    private static async Task<int> RunElevated(string path, string arguments)
    {
        using Process? process = Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = true, Verb = "runas" });

        if (process is null)
        {
            return -1;
        }

        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode;
    }

    /// <summary>Builds the client every request goes through.</summary>
    public static HttpClient CreateClient(VersionNumber current)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Henkan", current.ToString()));
        return client;
    }
}
