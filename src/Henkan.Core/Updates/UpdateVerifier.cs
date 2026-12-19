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
/// <para>
/// Each signature must have been made while the certificate was valid: at the time of its RFC 3161
/// timestamp when it carries one from a trusted timestamp authority, otherwise now. So a release
/// signed and timestamped before the certificate expired keeps installing afterwards, and one
/// signed without a timestamp stops when the certificate does.
/// </para>
/// </remarks>
/// <param name="signatureOf">The Authenticode signature of a file Windows found whole, or null.</param>
/// <param name="clock">Now, for a signature without a timestamp.</param>
/// <param name="timestampAuthorityTrusted">Whether a timestamp authority's certificate, with the certificates its token carries, chains to a trusted root at the time it gives.</param>
public sealed class UpdateVerifier(
    IEnumerable<string> thumbprints,
    Func<string, SignerInfo?>? signatureOf = null,
    Func<DateTimeOffset>? clock = null,
    Func<X509Certificate2, X509Certificate2Collection, DateTimeOffset, bool>? timestampAuthorityTrusted = null)
{
    private const string TimestampTokenOid = "1.2.840.113549.1.9.16.2.14";
    private const string MicrosoftTimestampOid = "1.3.6.1.4.1.311.3.3.1";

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
    private readonly Func<string, SignerInfo?> signatureOf = signatureOf ?? Authenticode.SignatureOf;
    private readonly Func<DateTimeOffset> clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Func<X509Certificate2, X509Certificate2Collection, DateTimeOffset, bool> timestampAuthorityTrusted =
        timestampAuthorityTrusted ?? ChainsAt;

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

        this.CheckSigningTime(cms.SignerInfos[0], "checksum list");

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
        SignerInfo? signature;

        try
        {
            signature = this.signatureOf(path);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException)
        {
            signature = null;
        }

        if (signature?.Certificate is not { } signer)
        {
            throw new UpdateRefusedException("The installer is not signed, or its signature is not valid.");
        }

        if (!this.trusted.Contains(signer.Thumbprint))
        {
            throw new UpdateRefusedException("The installer is not signed by the Henkan release certificate.");
        }

        this.CheckSigningTime(signature, "installer");
    }

    /// <summary>The certificate must have been valid when it signed: at the trusted timestamp if there is one, otherwise now.</summary>
    public void CheckSigningTime(SignerInfo signature, string what)
    {
        ArgumentNullException.ThrowIfNull(signature);
        X509Certificate2 certificate = signature.Certificate ?? throw new UpdateRefusedException($"The {what} names no signing certificate.");

        DateTimeOffset? stamped = this.TimestampOf(signature);
        DateTimeOffset at = stamped ?? this.clock();

        if (at < new DateTimeOffset(certificate.NotBefore.ToUniversalTime()) || at > new DateTimeOffset(certificate.NotAfter.ToUniversalTime()))
        {
            throw new UpdateRefusedException(stamped is null
                ? $"The {what} was signed with a certificate that is no longer valid, and its signature has no timestamp."
                : $"The {what} was timestamped while its certificate was not valid.");
        }
    }

    /// <summary>
    /// The time of a valid RFC 3161 timestamp over this signature, or null. A token that does not
    /// match the signature, is not signed properly, or comes from an authority that is not trusted
    /// counts as no timestamp at all.
    /// </summary>
    private DateTimeOffset? TimestampOf(SignerInfo signature)
    {
        foreach (CryptographicAttributeObject attribute in signature.UnsignedAttributes)
        {
            if (attribute.Oid.Value is not (TimestampTokenOid or MicrosoftTimestampOid))
            {
                continue;
            }

            foreach (AsnEncodedData value in attribute.Values)
            {
                if (Rfc3161TimestampToken.TryDecode(value.RawData, out Rfc3161TimestampToken? token, out _)
                    && token.VerifySignatureForSignerInfo(signature, out X509Certificate2? authority)
                    && authority is not null
                    && this.timestampAuthorityTrusted(authority, token.AsSignedCms().Certificates, token.TokenInfo.Timestamp))
                {
                    return token.TokenInfo.Timestamp;
                }
            }
        }

        return null;
    }

    /// <summary>A timestamp authority's certificate chains to a root Windows trusts, for time stamping, at that time.</summary>
    private static bool ChainsAt(X509Certificate2 authority, X509Certificate2Collection carried, DateTimeOffset at)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = at.UtcDateTime;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.8"));
        chain.ChainPolicy.ExtraStore.AddRange(carried);
        return chain.Build(authority);
    }

    private static string Normalise(string thumbprint) => thumbprint.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
}

/// <summary>Windows' own check of a file's Authenticode signature, and the signature itself.</summary>
public static class Authenticode
{
    // The certificates are self-issued and trusted through the thumbprint pinned in the verifier, so a
    // chain that ends in an unknown root is the normal answer. Everything else, above all a changed file
    // (TRUST_E_BAD_DIGEST) or no signature (TRUST_E_NOSIGNATURE), is a refusal.
    // An expired certificate is not refused here: whether it was valid when it signed is decided by
    // UpdateVerifier from the signature's timestamp.
    private const int Valid = 0;
    private const int UntrustedRoot = unchecked((int)0x800B0109);
    private const int Expired = unchecked((int)0x800B0101);

    /// <summary>The file's signature with its signer and timestamp, or null when it is unsigned or has been changed since.</summary>
    public static SignerInfo? SignatureOf(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        int result = Check(path);

        if (result is not (Valid or UntrustedRoot or Expired) || ReadSignature(path) is not { } blob)
        {
            return null;
        }

        var cms = new SignedCms();
        cms.Decode(blob);
        return cms.SignerInfos.Count == 1 ? cms.SignerInfos[0] : null;
    }

    /// <summary>
    /// The PKCS #7 signature from a PE file's certificate table, or null. Read straight from the
    /// headers: the certificate table is data directory 4, its entry a WIN_CERTIFICATE of type 2.
    /// </summary>
    public static byte[]? ReadSignature(string path)
    {
        using FileStream file = File.OpenRead(path);
        using var reader = new BinaryReader(file);

        if (file.Length < 0x40)
        {
            return null;
        }

        file.Position = 0x3C;
        long pe = reader.ReadUInt32();

        if (pe + 26 > file.Length)
        {
            return null;
        }

        file.Position = pe;
        if (reader.ReadUInt32() != 0x00004550)
        {
            return null;
        }

        file.Position = pe + 24;
        long directories = reader.ReadUInt16() switch
        {
            0x10B => pe + 24 + 96,
            0x20B => pe + 24 + 112,
            _ => -1,
        };

        if (directories < 0 || directories + 40 > file.Length)
        {
            return null;
        }

        file.Position = directories + (4 * 8);
        long offset = reader.ReadUInt32();
        long size = reader.ReadUInt32();

        if (offset == 0 || size < 8 || offset + size > file.Length)
        {
            return null;
        }

        file.Position = offset;
        long length = reader.ReadUInt32();
        reader.ReadUInt16(); // revision
        ushort type = reader.ReadUInt16();

        if (type != 2 || length <= 8 || length > size)
        {
            return null;
        }

        byte[] blob = reader.ReadBytes((int)(length - 8));

        // The entry is padded to eight bytes; the signature is the one DER value at its start.
        try
        {
            System.Formats.Asn1.AsnDecoder.ReadEncodedValue(blob, System.Formats.Asn1.AsnEncodingRules.BER, out _, out _, out int used);
            return blob[..used];
        }
        catch (System.Formats.Asn1.AsnContentException)
        {
            return null;
        }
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
