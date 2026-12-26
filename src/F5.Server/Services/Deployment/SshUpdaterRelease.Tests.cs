using F5.Shared;
using System.Security.Cryptography;

static partial class SshUpdaterRelease
{
    internal static void SelfTest(string data, string version, RSA signer, string wrongKey)
    {
        var key = signer.ToXmlString(false);
        var self = Path.Combine(data, "updater-self-releases", version);
        var explicitRoot = Path.Combine(data, "updater-transitions", version);
        var receipt = Path.Combine(self, "installer-origin.sig");
        var originalSignature = File.ReadAllBytes(receipt);
        void Require(bool expected, string message)
        {
            if (Available(data, version, key) != expected) throw new Exception(message);
        }
        Require(true, "Installer publication missing from SSH status");
        using (var fallback = Open(data, version, key) ?? throw new Exception("Missing installer fallback"))
        {
            if (!fallback.Installer || fallback.Manifest.Version != version) throw new Exception("Wrong SSH fallback source");
            UpdaterTransitionKit.VerifyArchive(fallback.Archive, fallback.Manifest);
        }
        if (Available(data, version, wrongKey)) throw new Exception("Wrong key accepted for SSH fallback");
        File.Delete(receipt);
        Require(false, "An unmarked HTTPS package became an SSH source");
        if (!new UpdaterSelfRelease(data).Ready(version, key)) throw new Exception("HTTPS depends on SSH receipt");
        File.WriteAllBytes(receipt, originalSignature.Select(b => (byte)(b ^ 1)).ToArray());
        Require(false, "Invalid installer receipt accepted");
        File.WriteAllBytes(receipt, originalSignature);
        Require(true, "Valid installer receipt failed");
        var metadataPath = Path.Combine(self, "transition.json");
        var signaturePath = Path.Combine(self, "transition.sig");
        var metadata = File.ReadAllBytes(metadataPath);
        var signature = File.ReadAllBytes(signaturePath);
        var differentMetadata = metadata.Concat(new byte[] { 32 }).ToArray();
        File.WriteAllBytes(metadataPath, differentMetadata);
        File.WriteAllBytes(signaturePath, signer.SignData(differentMetadata, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        Require(false, "A different valid signed manifest reused the installer receipt");
        if (!new UpdaterSelfRelease(data).Ready(version, key)) throw new Exception("HTTPS rejected its valid own manifest");
        File.WriteAllBytes(metadataPath, metadata);
        File.WriteAllBytes(signaturePath, signature);
        if (UpdaterSelfRelease.Limit("installer-origin.json") != 0 || UpdaterSelfRelease.Limit("installer-origin.sig") != 0)
            throw new Exception("Installer receipt exposed as HTTP resource");

        Directory.CreateDirectory(explicitRoot);
        Require(false, "Incomplete explicit SSH package fell back to installer source");
        foreach (var name in new[] { "transition.json", "transition.sig", "transition.zip" })
            File.Copy(Path.Combine(self, name), Path.Combine(explicitRoot, name));
        Require(true, "Valid explicit SSH kit missing from status");
        using (var manual = Open(data, version, key) ?? throw new Exception("Missing explicit SSH kit"))
        {
            if (manual.Installer) throw new Exception("Installer source overrode explicit SSH priority");
            UpdaterTransitionKit.VerifyArchive(manual.Archive, manual.Manifest);
        }
        File.WriteAllText(Path.Combine(explicitRoot, "transition.sig"), "invalid");
        Require(false, "Invalid explicit SSH signature fell back to installer source");
        if (!new UpdaterSelfRelease(data).Ready(version, key)) throw new Exception("Explicit SSH package affects HTTPS");
        Directory.Delete(explicitRoot, true);
        Require(true, "Explicit package removal did not restore installer fallback");
        File.WriteAllText(explicitRoot, "not a directory");
        Require(false, "Non-directory explicit path fell back to installer source");
        File.Delete(explicitRoot);
        Require(true, "Installer fallback did not recover after explicit path review");
        if (OperatingSystem.IsLinux())
        {
            Directory.CreateSymbolicLink(explicitRoot, self);
            Require(false, "Linked explicit SSH path accepted or fallback used");
            Directory.Delete(explicitRoot);
        }
        var archivePath = Path.Combine(self, "transition.zip");
        using (var rw = File.Open(archivePath, FileMode.Open, FileAccess.ReadWrite))
        {
            var original = rw.ReadByte(); rw.Position = 0; rw.WriteByte((byte)(original ^ 1));
        }
        bool rejected = false;
        using (var tampered = Open(data, version, key) ?? throw new Exception("Metadata availability missing"))
        {
            try { UpdaterTransitionKit.VerifyArchive(tampered.Archive, tampered.Manifest); }
            catch (InvalidDataException) { rejected = true; }
        }
        if (!rejected) throw new Exception("Tampered archive accepted for SSH delivery");
        using (var rw = File.Open(archivePath, FileMode.Open, FileAccess.ReadWrite))
        {
            var changed = rw.ReadByte(); rw.Position = 0; rw.WriteByte((byte)(changed ^ 1));
        }

        Console.WriteLine("PASS: installer-origin SSH transition selection, pinned signature, explicit precedence and fail-closed invalid kits; no network");
    }
}
