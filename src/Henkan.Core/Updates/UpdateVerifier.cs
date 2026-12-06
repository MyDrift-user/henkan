using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Henkan.Core.Updates;

/// <summary>Why a download was not accepted. The text is for the log and the status line.</summary>
public sealed class UpdateRefusedException(string message) : Exception(message);

/// <summary>
/// Decides whether a downloaded installer may be run. Nothing is installed unless
/// the file is the one the release workflow built, and signed by the certificate it signs with.
/// </summary>
/// <remarks>
/// A release from 0.0.3 on carries a checksum list signed with the release certificate
/// (a detached CMS signature) and an installer signed with it (Authenticode). Both must
/// check out, and the signer must be one of <see cref="Thumbprints"/>. Earlier releases have
/// neither: for those only, GitHub's own hash of the file is compared, which is as far as
/// they can be checked.
/// </remarks>
public sealed class UpdateVerifier(IEnumerable<string> thumbprints, Func<string, X509Certificate2?>? signerOf = null)
{
    /// <summary>The thumbprints of the certificate releases are signed with, upper case, SHA-1.</summary>
    public static readonly string[] ReleaseThumbprints = ["17B1CB487CF1D6A7DA3FB2D170E66568D65ADE0A"];

    /// <summary>The verifier a release build uses. A build for testing the updater can add a certificate of its own.</summary>
    public static UpdateVerifier Default()
    {
        IEnumerable<string> thumbprints = ReleaseThumbprints;
#if UPDATE_TEST
        if (Environment.GetEnvironmentVariable("HENKAN_UPDATE_THUMBPRINT") is { Length: > 0 } extra)
        {
            thumbprints = [.. thumbprints, extra];
        }
#endif
        return new UpdateVerifier(thumbprints);
    }

    private readonly HashSet<string> trusted = new(thumbprints.Select(Normalise), StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, X509Certificate2?> signerOf = signerOf ?? Authenticode.SignerOf;

    public IReadOnlyCollection<string> Thumbprints => this.trusted;

    /// <summary>Throws <see cref="UpdateRefusedException"/> unless <paramref name="file"/> is the genuine installer of <paramref name="offer"/>.</summary>
    /// <param name="file">The open file, so it cannot change between this check and running it.</param>
    /// <param name="path">Where the file is, for Authenticode.</param>
    public void Verify(UpdateOffer offer, FileStream file, string path, byte[]? checksums, byte[]? checksumSignature)
    {
        if (offer.Setup.Size >= 0 && file.Length != offer.Setup.Size)
        {
            throw new UpdateRefusedException("The download is not the size the release lists.");
        }

        file.Position = 0;
        string hash = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();

        if (offer.Version >= ReleaseFeed.FirstSignedRelease)
        {
            if (checksums is null || checksumSignature is null)
            {
                throw new UpdateRefusedException("The release has no signed list of checksums.");
            }

            this.CheckChecksums(offer.Setup.Name, hash, checksums, checksumSignature);
            this.CheckAuthenticode(path);
            return;
        }

        // Before the first signed release there is only what GitHub says about the file.
        string? digest = offer.Setup.Digest;

        if (digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            || !digest[7..].Equals(hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateRefusedException("The download does not match the hash GitHub lists for it.");
        }
    }

    /// <summary>The list of <c>hash  name</c> lines must be signed by a trusted certificate and list this file.</summary>
    public void CheckChecksums(string name, string hash, byte[] checksums, byte[] signature)
    {
        SignedCms cms = new(new ContentInfo(checksums), detached: true);

        try
        {
            cms.Decode(signature);
            cms.CheckSignature(verifySignatureOnly: true);
        }
        catch (CryptographicException)
        {
            throw new UpdateRefusedException("The signature of the checksum list is not valid.");
        }

        if (cms.SignerInfos.Count != 1 || cms.SignerInfos[0].Certificate is not { } signer || !this.trusted.Contains(signer.Thumbprint))
        {
            throw new UpdateRefusedException("The checksum list is not signed by the Henkan release certificate.");
        }

        string? listed = null;

        foreach (string line in Encoding.UTF8.GetString(checksums).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Trim().Split([' ', '*'], 2, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 2 && parts[1].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                listed = parts[0];
            }
        }

        if (listed is null || !listed.Equals(hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateRefusedException("The download does not match the signed checksum list.");
        }
    }

    /// <summary>The installer's own signature must be valid and by a trusted certificate.</summary>
    public void CheckAuthenticode(string path)
    {
        X509Certificate2? signer;

        try
        {
            signer = this.signerOf(path);
        }
        catch (CryptographicException)
        {
            signer = null;
        }

        if (signer is null)
        {
            throw new UpdateRefusedException("The installer is not signed, or its signature is not valid.");
        }

        if (!this.trusted.Contains(signer.Thumbprint))
        {
            throw new UpdateRefusedException("The installer is not signed by the Henkan release certificate.");
        }
    }

    private static string Normalise(string thumbprint) => thumbprint.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
}

/// <summary>Windows' own check of a file's Authenticode signature.</summary>
public static class Authenticode
{
    // The certificates are self-issued and trusted through the thumbprint pinned in the verifier, so a
    // chain that ends in an unknown root is the normal answer. Everything else, above all a changed file
    // (TRUST_E_BAD_DIGEST) or no signature (TRUST_E_NOSIGNATURE), is a refusal.
    private const int Valid = 0;
    private const int UntrustedRoot = unchecked((int)0x800B0109);

    /// <summary>The certificate that signed the file, or null when it is unsigned or has been changed since.</summary>
    public static X509Certificate2? SignerOf(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        int result = Check(path);

        if (result != Valid && result != UntrustedRoot)
        {
            return null;
        }

#pragma warning disable SYSLIB0057 // The signer is read from a file whose signature Windows has just verified.
        return new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
    }

    private static int Check(string path)
    {
        Guid action = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        nint file = Marshal.StringToCoTaskMemUni(path);
        nint fileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
        nint data = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustData>());

        try
        {
            Marshal.StructureToPtr(new WintrustFileInfo { Size = (uint)Marshal.SizeOf<WintrustFileInfo>(), FilePath = file }, fileInfo, false);
            Marshal.StructureToPtr(
                new WintrustData
                {
                    Size = (uint)Marshal.SizeOf<WintrustData>(),
                    UiChoice = 2, // WTD_UI_NONE
                    RevocationChecks = 0, // WTD_REVOKE_NONE
                    UnionChoice = 1, // WTD_CHOICE_FILE
                    FileInfo = fileInfo,
                    StateAction = 0,
                    ProviderFlags = 0x10 | 0x1000, // no revocation check and no network: a self-issued certificate has nothing to look up
                },
                data,
                false);

            return WinVerifyTrust(new nint(-1), ref action, data);
        }
        finally
        {
            Marshal.FreeHGlobal(data);
            Marshal.FreeHGlobal(fileInfo);
            Marshal.FreeCoTaskMem(file);
        }
    }

    [DllImport("wintrust.dll")]
    private static extern int WinVerifyTrust(nint window, ref Guid action, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustFileInfo
    {
        public uint Size;
        public nint FilePath;
        public nint File;
        public nint KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint Size;
        public nint PolicyCallbackData;
        public nint SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public nint FileInfo;
        public uint StateAction;
        public nint StateData;
        public nint UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
        public nint SignatureSettings;
    }
}
