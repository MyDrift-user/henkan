using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Henkan.Core.Settings;
using Henkan.Core.Updates;

namespace Henkan.Core.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "henkan-update-" + Guid.NewGuid().ToString("n"));
    private readonly X509Certificate2 release = NewCertificate("CN=Henkan test release");

    public UpdateTests() => Directory.CreateDirectory(this.folder);

    public void Dispose()
    {
        this.release.Dispose();
        Directory.Delete(this.folder, recursive: true);
    }

    private static X509Certificate2 NewCertificate(string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private static byte[] Sign(X509Certificate2 certificate, byte[] content)
    {
        var cms = new SignedCms(new ContentInfo(content), detached: true);
        cms.ComputeSignature(new CmsSigner(certificate) { IncludeOption = X509IncludeOption.EndCertOnly });
        return cms.Encode();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    // ---- versions ----

    [Theory]
    [InlineData("0.0.1", "0.0.2")]
    [InlineData("0.0.1.5", "0.0.2")]
    [InlineData("0.0.2", "0.0.10")]
    [InlineData("0.9.0", "0.10.0")]
    [InlineData("1.0.0-rc.1", "1.0.0")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.10")]
    [InlineData("1.0.0-alpha", "1.0.0-beta")]
    [InlineData("1.0.0-1", "1.0.0-alpha")]
    public void VersionsAreOrderedLikeSemanticVersions(string older, string newer)
    {
        Assert.True(VersionNumber.Parse(older) < VersionNumber.Parse(newer));
        Assert.True(VersionNumber.Parse(newer) > VersionNumber.Parse(older));
    }

    [Fact]
    public void ATagAndABareVersionAreTheSame()
    {
        Assert.Equal(VersionNumber.Parse("v0.0.2"), VersionNumber.Parse("0.0.2"));
        Assert.Equal(VersionNumber.Parse("0.0.2.0"), VersionNumber.Parse("0.0.2"));
        Assert.Equal(VersionNumber.Parse("0.0.2+abc123"), VersionNumber.Parse("0.0.2"));
        Assert.Equal("0.0.2", VersionNumber.Parse("v0.0.2.0").ToString());
        Assert.Equal("0.0.1.5", VersionNumber.Parse("0.0.1.5").ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.x.3")]
    [InlineData("1.0.0-")]
    [InlineData("-1.0.0")]
    public void TextThatIsNoVersionIsRefused(string text) => Assert.False(VersionNumber.TryParse(text, out _));

    // ---- choosing a release ----

    private static string Release(string tag, bool pre = false, bool draft = false, params string[] assets) =>
        $$"""{"tag_name":"{{tag}}","draft":{{draft.ToString().ToLowerInvariant()}},"prerelease":{{pre.ToString().ToLowerInvariant()}},"assets":[{{string.Join(",", assets.Select(a => $$"""{"name":"{{a}}","browser_download_url":"https://github.com/MyDrift-user/henkan/releases/download/{{tag}}/{{a}}","size":10,"digest":"sha256:abc"}"""))}}]}""";

    private static string Feed(params string[] releases) => "[" + string.Join(",", releases) + "]";

    private static UpdateOffer? Select(string feed, string current, bool pre = false) =>
        ReleaseFeed.Select(ReleaseFeed.Parse(feed), VersionNumber.Parse(current), pre);

    [Fact]
    public void TheNewestReleaseWithAnInstallerIsOffered()
    {
        string feed = Feed(
            Release("v0.0.2", assets: "Henkan-0.0.2-Setup.exe"),
            Release("v0.0.4", assets: ["Henkan-0.0.4-x64.msix"]),
            Release("v0.0.3", assets: ["Henkan-0.0.3-Setup.exe", "Henkan-0.0.3-x64.msix", "Henkan-0.0.3-checksums.txt", "Henkan-0.0.3-checksums.txt.p7s"]));

        UpdateOffer offer = Assert.IsType<UpdateOffer>(Select(feed, "0.0.2"));

        Assert.Equal("0.0.3", offer.Version.ToString());
        Assert.Equal("Henkan-0.0.3-Setup.exe", offer.Setup.Name);
        Assert.Equal("Henkan-0.0.3-checksums.txt", offer.Checksums?.Name);
        Assert.Equal("Henkan-0.0.3-checksums.txt.p7s", offer.ChecksumSignature?.Name);
    }

    [Fact]
    public void NothingIsOfferedForTheSameOrAnOlderVersion()
    {
        string feed = Feed(Release("v0.0.2", assets: "Henkan-0.0.2-Setup.exe"));

        Assert.Null(Select(feed, "0.0.2"));
        Assert.Null(Select(feed, "0.0.2.1"));
        Assert.NotNull(Select(feed, "0.0.1.9"));
    }

    [Fact]
    public void PreReleasesAndDraftsAreOfferedOnlyWhenAllowed()
    {
        string feed = Feed(
            Release("v0.1.0-beta.1", pre: true, assets: "Henkan-0.1.0-beta.1-Setup.exe"),
            Release("v0.0.9", draft: true, assets: "Henkan-0.0.9-Setup.exe"),
            Release("v0.0.3", assets: "Henkan-0.0.3-Setup.exe"));

        Assert.Equal("0.0.3", Select(feed, "0.0.2")?.Version.ToString());
        Assert.Equal("0.1.0-beta.1", Select(feed, "0.0.2", pre: true)?.Version.ToString());
        Assert.Equal("0.0.3", Select(feed, "0.1.0-beta.1", pre: true)?.Version.ToString());
    }

    [Fact]
    public void OnlyTheInstallerIsPickedAsTheAsset()
    {
        string feed = Feed(Release("v0.0.3", assets: ["Henkan-0.0.3-x64.msix", "Henkan-0.0.3-PolicyDefinitions.zip", "Henkan-0.0.3-Setup.exe.zip"]));

        Assert.Null(Select(feed, "0.0.2"));
    }

    [Fact]
    public void ATagThatIsNoVersionIsSkipped()
    {
        string feed = Feed(Release("nightly", assets: "Henkan-1-Setup.exe"), Release("v0.0.3", assets: "Henkan-0.0.3-Setup.exe"));

        Assert.Equal("0.0.3", Select(feed, "0.0.2")?.Version.ToString());
    }

    [Fact]
    public void AnAnswerThatIsNoListIsAnError()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ReleaseFeed.Parse("{\"message\":\"rate limited\"}"));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ReleaseFeed.Parse("<html>"));
    }

    // ---- checking a download ----

    private static ReleaseAsset Asset(string name, byte[] content, string? digest = null) =>
        new(name, "https://github.com/MyDrift-user/henkan/releases/download/v/" + name, content.Length, digest ?? "sha256:" + Hash(content));

    private UpdateOffer Offer(string version, ReleaseAsset setup) =>
        new(new ReleaseInfo("v" + version, VersionNumber.Parse(version), false, [setup]), setup, null, null);

    private FileStream Open(byte[] content, out string path)
    {
        path = Path.Combine(this.folder, Guid.NewGuid().ToString("n") + ".exe");
        File.WriteAllBytes(path, content);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private UpdateVerifier Verifier(X509Certificate2? signer) =>
        new([this.release.Thumbprint], _ => signer);

    private static byte[] Sums(string name, byte[] content) => Encoding.UTF8.GetBytes($"{Hash(content)}  {name}\n");

    [Fact]
    public void AnEarlierReleaseIsAcceptedOnGitHubsOwnHash()
    {
        byte[] setup = "installer"u8.ToArray();
        using FileStream file = this.Open(setup, out string path);

        this.Verifier(null).Verify(this.Offer("0.0.2", Asset("Henkan-0.0.2-Setup.exe", setup)), file, path, null, null);
    }

    [Fact]
    public void AnEarlierReleaseWhoseBytesChangedIsRefused()
    {
        byte[] setup = "installer"u8.ToArray();
        UpdateOffer offer = this.Offer("0.0.2", Asset("Henkan-0.0.2-Setup.exe", setup));
        using FileStream file = this.Open("instalLer"u8.ToArray(), out string path);

        Assert.Contains("hash", Assert.Throws<UpdateRefusedException>(() => this.Verifier(null).Verify(offer, file, path, null, null)).Message);
    }

    [Fact]
    public void AnEarlierReleaseWithoutAHashFromGitHubIsRefused()
    {
        byte[] setup = "installer"u8.ToArray();
        ReleaseAsset asset = Asset("Henkan-0.0.2-Setup.exe", setup) with { Digest = null };
        using FileStream file = this.Open(setup, out string path);

        Assert.Throws<UpdateRefusedException>(() => this.Verifier(null).Verify(this.Offer("0.0.2", asset), file, path, null, null));
    }

    [Fact]
    public void AFileOfTheWrongSizeIsRefusedBeforeAnythingElse()
    {
        byte[] setup = "installer"u8.ToArray();
        UpdateOffer offer = this.Offer("0.0.2", Asset("Henkan-0.0.2-Setup.exe", setup));
        using FileStream file = this.Open([.. setup, 0], out string path);

        Assert.Contains("size", Assert.Throws<UpdateRefusedException>(() => this.Verifier(null).Verify(offer, file, path, null, null)).Message);
    }

    [Fact]
    public void ALaterReleaseWithoutASignedListIsRefused()
    {
        byte[] setup = "installer"u8.ToArray();
        UpdateOffer offer = this.Offer("0.0.3", Asset("Henkan-0.0.3-Setup.exe", setup));
        using FileStream file = this.Open(setup, out string path);

        // GitHub's hash alone is not enough once releases are signed: that is what a stripped list would downgrade to.
        Assert.Throws<UpdateRefusedException>(() => this.Verifier(this.release).Verify(offer, file, path, null, null));
        Assert.Throws<UpdateRefusedException>(() => this.Verifier(this.release).Verify(offer, file, path, Sums("Henkan-0.0.3-Setup.exe", setup), null));
    }

    [Fact]
    public void ASignedReleaseWithASignedInstallerIsAccepted()
    {
        byte[] setup = "installer"u8.ToArray();
        byte[] sums = Sums("Henkan-0.0.3-Setup.exe", setup);
        UpdateOffer offer = this.Offer("0.0.3", Asset("Henkan-0.0.3-Setup.exe", setup));
        using FileStream file = this.Open(setup, out string path);

        this.Verifier(this.release).Verify(offer, file, path, sums, Sign(this.release, sums));
    }

    [Fact]
    public void ADownloadThatDiffersFromTheSignedListIsRefused()
    {
        byte[] setup = "installer"u8.ToArray();
        byte[] sums = Sums("Henkan-0.0.3-Setup.exe", setup);
        UpdateOffer offer = this.Offer("0.0.3", Asset("Henkan-0.0.3-Setup.exe", setup));
        using FileStream file = this.Open("installeR"u8.ToArray(), out string path);

        // Even with GitHub's size right and the signer fine, one changed byte is not what was signed.
        Assert.Contains("checksum", Assert.Throws<UpdateRefusedException>(() => this.Verifier(this.release).Verify(offer, file, path, sums, Sign(this.release, sums))).Message);
    }

    [Fact]
    public void AListThatWasChangedAfterSigningIsRefused()
    {
        byte[] setup = "installer"u8.ToArray();
        byte[] sums = Sums("Henkan-0.0.3-Setup.exe", setup);
        byte[] signature = Sign(this.release, sums);
        byte[] forged = Sums("Henkan-0.0.3-Setup.exe", "evil"u8.ToArray());
        UpdateOffer offer = this.Offer("0.0.3", Asset("Henkan-0.0.3-Setup.exe", setup));
        using FileStream file = this.Open(setup, out string path);

        Assert.Throws<UpdateRefusedException>(() => this.Verifier(this.release).Verify(offer, file, path, forged, signature));
    }

    [Fact]
    public void AListSignedByAnotherCertificateIsRefused()
    {
        byte[] setup = "installer"u8.ToArray();
        byte[] sums = Sums("Henkan-0.0.3-Setup.exe", setup);
        using X509Certificate2 stranger = NewCertificate("CN=Someone else");
        UpdateOffer offer = this.Offer("0.0.3", Asset("Henkan-0.0.3-Setup.exe", setup));
        using FileStream file = this.Open(setup, out string path);

        Assert.Contains("release certificate", Assert.Throws<UpdateRefusedException>(() => this.Verifier(this.release).Verify(offer, file, path, sums, Sign(stranger, sums))).Message);
    }

    [Fact]
    public void ASignatureThatIsGarbageIsRefused()
    {
        byte[] setup = "installer"u8.ToArray();
        UpdateOffer offer = this.Offer("0.0.3", Asset("Henkan-0.0.3-Setup.exe", setup));
        using FileStream file = this.Open(setup, out string path);

        Assert.Throws<UpdateRefusedException>(() => this.Verifier(this.release).Verify(offer, file, path, Sums("Henkan-0.0.3-Setup.exe", setup), [1, 2, 3]));
    }

    [Fact]
    public void AListThatDoesNotNameTheInstallerIsRefused()
    {
        byte[] setup = "installer"u8.ToArray();
        byte[] sums = Sums("Henkan-0.0.3-x64.msix", setup);
        UpdateOffer offer = this.Offer("0.0.3", Asset("Henkan-0.0.3-Setup.exe", setup));
        using FileStream file = this.Open(setup, out string path);

        Assert.Throws<UpdateRefusedException>(() => this.Verifier(this.release).Verify(offer, file, path, sums, Sign(this.release, sums)));
    }

    [Fact]
    public void AnInstallerThatIsNotSignedIsRefusedEvenWithAGoodList()
    {
        byte[] setup = "installer"u8.ToArray();
        byte[] sums = Sums("Henkan-0.0.3-Setup.exe", setup);
        UpdateOffer offer = this.Offer("0.0.3", Asset("Henkan-0.0.3-Setup.exe", setup));
        using FileStream file = this.Open(setup, out string path);

        Assert.Contains("not signed", Assert.Throws<UpdateRefusedException>(() => this.Verifier(null).Verify(offer, file, path, sums, Sign(this.release, sums))).Message);
    }

    [Fact]
    public void AnInstallerSignedByAnotherCertificateIsRefused()
    {
        byte[] setup = "installer"u8.ToArray();
        byte[] sums = Sums("Henkan-0.0.3-Setup.exe", setup);
        using X509Certificate2 stranger = NewCertificate("CN=Someone else");
        UpdateOffer offer = this.Offer("0.0.3", Asset("Henkan-0.0.3-Setup.exe", setup));
        using FileStream file = this.Open(setup, out string path);

        Assert.Contains("release certificate", Assert.Throws<UpdateRefusedException>(() => this.Verifier(stranger).Verify(offer, file, path, sums, Sign(this.release, sums))).Message);
    }

    [Fact]
    public void AFileWindowsDoesNotSeeAsSignedHasNoSigner()
    {
        string path = Path.Combine(this.folder, "plain.exe");
        File.WriteAllText(path, "not an executable");

        Assert.Null(Authenticode.SignerOf(path));
    }

    // ---- who decides ----

    private SettingsStore Store(Policy policy)
    {
        var store = new SettingsStore(Path.Combine(this.folder, Guid.NewGuid().ToString("n") + ".json"), () => policy);
        store.Load();
        return store;
    }

    private static Policy Fixed(params (string Name, object Value)[] values) =>
        Policy.Build(name => values.FirstOrDefault(v => v.Name == name).Value, _ => null);

    private static Policy Defaults(params (string Name, object Value)[] values) =>
        Policy.Build(_ => null, name => values.FirstOrDefault(v => v.Name == name).Value);

    [Fact]
    public void WithoutAPolicyTheyCheckButAskBeforeInstalling()
    {
        SettingsStore store = this.Store(Policy.None);

        Assert.Equal(new UpdateRules(false, true, false, false), UpdateRules.Resolve(store.Current, store.Policy));
    }

    [Fact]
    public void ThePersonsChoiceBeatsADefaultAndAFixedValueBeatsThePerson()
    {
        SettingsStore asDefault = this.Store(Defaults(("AutoInstallUpdates", 1), ("UpdatePreReleases", 1)));
        Assert.Equal(new UpdateRules(false, true, true, true), UpdateRules.Resolve(asDefault.Current, asDefault.Policy));

        asDefault.Save(asDefault.Current with { AutoInstallUpdates = false });
        Assert.False(UpdateRules.Resolve(asDefault.Current, asDefault.Policy).AutoInstall);
        Assert.True(UpdateRules.Resolve(asDefault.Current, asDefault.Policy).PreReleases);

        SettingsStore fixedOn = this.Store(Fixed(("AutoInstallUpdates", 1), ("UpdatePreReleases", 0)));
        fixedOn.Save(fixedOn.Current with { AutoInstallUpdates = false, UpdatePreReleases = true });

        Assert.Equal(new UpdateRules(false, true, true, false), UpdateRules.Resolve(fixedOn.Current, fixedOn.Policy));
        Assert.True(fixedOn.IsFixed("autoInstallUpdates"));
        Assert.True(fixedOn.IsFixed("updatePreReleases"));
    }

    [Fact]
    public void InstallingByItselfNeedsLookingByItself()
    {
        SettingsStore store = this.Store(Fixed(("CheckForUpdates", 0), ("AutoInstallUpdates", 1)));

        Assert.Equal(new UpdateRules(false, false, false, false), UpdateRules.Resolve(store.Current, store.Policy));
    }

    [Fact]
    public void TurningUpdatesOffBeatsEverythingElse()
    {
        SettingsStore store = this.Store(Fixed(("DisableUpdates", 1), ("CheckForUpdates", 1), ("AutoInstallUpdates", 1), ("UpdatePreReleases", 1)));

        Assert.Equal(new UpdateRules(true, false, false, false), UpdateRules.Resolve(store.Current, store.Policy));
        Assert.True(store.Policy.AnyFixed);
    }

    [Fact]
    public void TurningUpdatesOffAsADefaultChangesNothing()
    {
        // The switch only exists as a fixed value, like the other locks.
        SettingsStore store = this.Store(Defaults(("DisableUpdates", 1)));

        Assert.False(UpdateRules.Resolve(store.Current, store.Policy).Disabled);
    }

    [Theory]
    [InlineData(true, true, InstallKind.Setup)]
    [InlineData(true, false, InstallKind.Managed)]
    [InlineData(false, false, InstallKind.Unpackaged)]
    [InlineData(false, true, InstallKind.Unpackaged)]
    public void OnlyACopyThatSetupInstalledUpdatesItself(bool packaged, bool setupRecord, InstallKind expected) =>
        Assert.Equal(expected, InstallKinds.Classify(packaged, setupRecord));

    [Fact]
    public void RetriesGetLongerAndStopAtTheNormalPause()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), Updater.BackoffAfter(1));
        Assert.Equal(TimeSpan.FromMinutes(10), Updater.BackoffAfter(2));
        Assert.Equal(TimeSpan.FromMinutes(20), Updater.BackoffAfter(3));
        Assert.Equal(TimeSpan.FromHours(6), Updater.BackoffAfter(20));
        Assert.Equal(TimeSpan.FromHours(6), Updater.BackoffAfter(0));
    }

    // ---- the updater ----

    private sealed class Server(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            this.Requests.Add(url);
            return Task.FromResult(answer(url));
        }
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private sealed class Ran
    {
        public int Times { get; set; }

        public string? Path { get; set; }

        public string? Arguments { get; set; }
    }

    private Updater Updater(Server server, UpdateRules rules, Ran ran, Func<bool>? busy = null, InstallKind kind = InstallKind.Setup, int exitCode = 0) =>
        new(
            VersionNumber.Parse("0.0.1.5"),
            kind,
            () => rules,
            busy ?? (() => false),
            this.Verifier(null),
            new HttpClient(server),
            Path.Combine(this.folder, "updates"),
            (path, arguments) =>
            {
                ran.Times++;
                ran.Path = path;
                ran.Arguments = arguments;
                return Task.FromResult(exitCode);
            });

    private static readonly byte[] Installer = "the installer"u8.ToArray();

    private static Server Github(byte[]? download = null, bool reachable = true) =>
        new(url => url.Contains("/releases?", StringComparison.Ordinal)
            ? (reachable ? Ok(Encoding.UTF8.GetBytes(Feed(Release("v0.0.2", assets: "Henkan-0.0.2-Setup.exe").Replace("\"size\":10,\"digest\":\"sha256:abc\"", $"\"size\":{Installer.Length},\"digest\":\"sha256:{Hash(Installer)}\"")))) : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
            : Ok(download ?? Installer));

    private static readonly UpdateRules Allowed = new(false, true, false, false);

    [Fact]
    public async Task ANewerReleaseIsFoundAndNothingElseHappens()
    {
        var ran = new Ran();
        using Updater updater = this.Updater(Github(), Allowed, ran);

        Assert.True(await updater.CheckAsync(manual: false));

        Assert.Equal(UpdateState.Available, updater.State);
        Assert.Equal("0.0.2", updater.Offer?.Version.ToString());
        Assert.Equal(0, ran.Times);
    }

    [Fact]
    public async Task AFailedAutomaticCheckSaysNothingAndAManualOneSaysSo()
    {
        var ran = new Ran();
        using Updater updater = this.Updater(Github(reachable: false), Allowed, ran);

        Assert.False(await updater.CheckAsync(manual: false));
        Assert.Equal(UpdateState.Idle, updater.State);
        Assert.Null(updater.Problem);

        Assert.False(await updater.CheckAsync(manual: true));
        Assert.Equal(UpdateState.Failed, updater.State);
        Assert.NotNull(updater.Problem);
    }

    [Fact]
    public async Task WithUpdatesTurnedOffNothingIsAsked()
    {
        var ran = new Ran();
        Server server = Github();
        using Updater updater = this.Updater(server, new UpdateRules(true, false, false, false), ran);

        await updater.CheckAsync(manual: true);
        await updater.InstallAsync(false, false);

        Assert.Empty(server.Requests);
        Assert.Equal(UpdateState.Idle, updater.State);
    }

    [Fact]
    public async Task ACheckedDownloadIsInstalledWithTheSilentSwitches()
    {
        var ran = new Ran();
        using Updater updater = this.Updater(Github(), Allowed, ran);
        await updater.CheckAsync(false);

        await updater.InstallAsync(relaunch: true, automatic: false);

        Assert.Equal(1, ran.Times);
        Assert.EndsWith("Henkan-0.0.2-Setup.exe", ran.Path);
        Assert.Contains("/VERYSILENT", ran.Arguments);
        Assert.Contains("/RELAUNCH=1", ran.Arguments);
        Assert.Equal(UpdateState.Idle, updater.State);
    }

    [Fact]
    public async Task ATamperedDownloadIsNeverRun()
    {
        var ran = new Ran();
        byte[] tampered = [.. Installer];
        tampered[3] ^= 0xFF;
        using Updater updater = this.Updater(Github(tampered), Allowed, ran);
        await updater.CheckAsync(false);

        await updater.InstallAsync(false, false);

        Assert.Equal(0, ran.Times);
        Assert.Equal(UpdateState.Failed, updater.State);
        Assert.Contains("not installed", updater.Problem);
    }

    [Fact]
    public async Task ADownloadFromOutsideHenkansReleasesIsNeverFetched()
    {
        var ran = new Ran();
        Server server = new(url => url.Contains("/releases?", StringComparison.Ordinal)
            ? Ok(Encoding.UTF8.GetBytes("""[{"tag_name":"v0.0.2","assets":[{"name":"Henkan-0.0.2-Setup.exe","browser_download_url":"https://evil.example/Henkan-0.0.2-Setup.exe","size":13}]}]"""))
            : Ok(Installer));
        using Updater updater = this.Updater(server, Allowed, ran);
        await updater.CheckAsync(false);

        await updater.InstallAsync(false, false);

        Assert.Equal(0, ran.Times);
        Assert.DoesNotContain(server.Requests, r => r.Contains("evil.example", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NothingIsInstalledWhileAConversionRuns()
    {
        var ran = new Ran();
        int polls = 0;
        using Updater updater = this.Updater(Github(), Allowed, ran, busy: () => ++polls < 2);
        await updater.CheckAsync(false);

        Task install = updater.InstallAsync(false, true);
        await Task.Delay(500);

        Assert.Equal(0, ran.Times);
        Assert.Equal(UpdateState.Ready, updater.State);

        await install;
        Assert.Equal(1, ran.Times);
    }

    [Fact]
    public async Task ACopyThatADeploymentToolManagesIsNeverInstalledOver()
    {
        var ran = new Ran();
        using Updater updater = this.Updater(Github(), Allowed, ran, kind: InstallKind.Managed);
        await updater.CheckAsync(false);

        await updater.InstallAsync(false, false);

        Assert.Equal(UpdateState.Available, updater.State);
        Assert.Equal(0, ran.Times);
        Assert.False(updater.CanInstall);
    }

    [Fact]
    public async Task DecliningTheApprovalPromptKeepsTheUpdateAvailable()
    {
        var ran = new Ran();
        using Updater updater = new(
            VersionNumber.Parse("0.0.1.5"),
            InstallKind.Setup,
            () => Allowed,
            () => false,
            this.Verifier(null),
            new HttpClient(Github()),
            Path.Combine(this.folder, "updates"),
            (_, _) => throw new Win32Exception(1223));
        await updater.CheckAsync(false);

        await updater.InstallAsync(false, automatic: true);

        Assert.Equal(UpdateState.Available, updater.State);
        Assert.Null(updater.Problem);
        Assert.Equal(0, ran.Times);
    }

    [Fact]
    public async Task AnInstallerThatFailsIsReported()
    {
        var ran = new Ran();
        using Updater updater = this.Updater(Github(), Allowed, ran, exitCode: 5);
        await updater.CheckAsync(false);

        await updater.InstallAsync(false, false);

        Assert.Equal(UpdateState.Failed, updater.State);
        Assert.Contains("5", updater.Problem);
    }
}
