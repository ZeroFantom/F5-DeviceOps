using System.Security.Cryptography;
using System.Text.Json;
using F5.Shared;

// A separate, explicitly authorized SSH reader. Never used by HTTPS distribution.
// A locally signed origin receipt is written only while publishing installer-owned bytes.
static partial class SshUpdaterRelease
{
    const string ReceiptName = "installer-origin.json";
    const string ReceiptSignature = "installer-origin.sig";
    const string Purpose = "f5-installer-updater-origin";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    sealed record OriginReceipt(int Schema, string Purpose, string Version, string ManifestSha256);

    internal sealed record Kit(bool Installer, byte[] Metadata, byte[] Signature,
        UpdaterTransitionKit.Manifest Manifest, FileStream Archive) : IDisposable
    {
        public void Dispose() => Archive.Dispose();
    }

    static void NoLinks(string path)
    {
        for (string? p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
            if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked transition path");
    }

    // Only absence permits fallback. A bad type, linked directory or permission failure does not.
    static bool DirectoryPresent(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new InvalidDataException("Invalid transition directory");
        NoLinks(path);
        return true;
    }

    static FileStream OpenBounded(string path, long limit)
    {
        NoLinks(path);
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > 0 && file.Length <= limit) return file;
        file.Dispose();
        throw new InvalidDataException("Transition file size");
    }

    static byte[] Read(string dir, string name, int maximum)
    {
        using var file = OpenBounded(Path.Combine(dir, name), maximum);
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    // Private local files, not a new HTTP resource. A receipt cannot replace
    // manifest verification or authorize a different version or manifest.
    internal static void RecordInstallerOrigin(string stage, string version, byte[] metadata, RSA signer)
    {
        if (version != ReleaseVersion.Current || !ReleaseVersion.UpdateCompatible(version))
            throw new InvalidDataException("Installer transition version");
        var receipt = JsonSerializer.SerializeToUtf8Bytes(new OriginReceipt(1, Purpose, version,
            Convert.ToHexString(SHA256.HashData(metadata))), Json);
        File.WriteAllBytes(Path.Combine(stage, ReceiptName), receipt);
        File.WriteAllBytes(Path.Combine(stage, ReceiptSignature), signer.SignData(receipt, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1));
    }

    static void VerifyInstallerOrigin(string dir, string version, byte[] metadata, string key)
    {
        var receipt = Read(dir, ReceiptName, 4096);
        var signature = Read(dir, ReceiptSignature, 1024);
        using var rsa = RSA.Create();
        rsa.FromXmlString(ReleaseTrust.PublicKey(key));
        if (!rsa.VerifyData(receipt, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("Installer transition receipt signature");
        using var parsed = JsonDocument.Parse(receipt);
        if (parsed.RootElement.ValueKind != JsonValueKind.Object || parsed.RootElement.EnumerateObject()
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() != 1))
            throw new InvalidDataException("Installer transition receipt fields");
        var origin = JsonSerializer.Deserialize<OriginReceipt>(receipt, Json);
        if (origin != new OriginReceipt(1, Purpose, version, Convert.ToHexString(SHA256.HashData(metadata))))
            throw new InvalidDataException("Installer transition receipt does not match manifest");
    }

    // Open the exact selected archive without write sharing. The caller must
    // perform the full archive verification before any SSH connection/delivery.
    internal static Kit? Open(string data, string version, string key)
    {
        if (version != ReleaseVersion.Current || !ReleaseVersion.UpdateCompatible(version) || Version.Parse(version).Major != 1)
            return null;
        var explicitRoot = Path.Combine(data, "updater-transitions");
        var manual = Path.Combine(explicitRoot, version);
        var installer = !(DirectoryPresent(explicitRoot) && DirectoryPresent(manual));
        var directory = installer ? Path.Combine(data, "updater-self-releases", version) : manual;
        if (installer && !DirectoryPresent(directory)) return null;

        var metadata = Read(directory, "transition.json", 16384);
        var signature = Read(directory, "transition.sig", 1024);
        var manifest = UpdaterTransitionKit.VerifyManifest(metadata, signature, key, version);
        if (installer) VerifyInstallerOrigin(directory, version, metadata, key);
        var archive = OpenBounded(Path.Combine(directory, "transition.zip"), UpdaterTransitionKit.MaxArchive);
        if (archive.Length == manifest.Size) return new(installer, metadata, signature, manifest, archive);
        archive.Dispose();
        throw new InvalidDataException("Transition archive size");
    }

    // Separate installer-signed artifact; never exposed through ordinary updater download routes.
    internal static Kit? OpenLegacy(string data,string version,string key){
        if(version!=ReleaseVersion.Current||!ReleaseVersion.UpdateCompatible(version))return null;
        var directory=Path.Combine(data,"legacy-station-transitions",version);
        if(!DirectoryPresent(directory))return null;
        var metadata=Read(directory,"transition.json",16384);var signature=Read(directory,"transition.sig",1024);
        var manifest=UpdaterTransitionKit.VerifyMigrationManifest(metadata,signature,key,version);
        VerifyInstallerOrigin(directory,version,metadata,key);
        var archive=OpenBounded(Path.Combine(directory,"transition.zip"),UpdaterTransitionKit.MaxArchive);
        if(archive.Length==manifest.Size)return new(true,metadata,signature,manifest,archive);
        archive.Dispose();throw new InvalidDataException("Legacy transition archive size");
    }
    // Cheap status check only: signature/metadata and size, not full ZIP hash.
    // An invalid explicit package is never replaced by the HTTPS fallback.
    internal static bool Available(string data, string version, string key)
    {
        try { using var kit = Open(data, version, key); return kit != null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or
            CryptographicException or JsonException or ArgumentException) { return false; }
    }
}
