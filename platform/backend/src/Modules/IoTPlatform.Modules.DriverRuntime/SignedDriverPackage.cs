using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Modules.DriverRuntime;

public sealed record DriverPackageManifest(string Format, string DriverId, string Version, string EntryAssembly,
    string Sha256, long SizeBytes, string KeyId, string Signature)
{
    public byte[] SigningPayload() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        format = Format,
        driverId = DriverId,
        version = Version,
        entryAssembly = EntryAssembly,
        sha256 = Sha256,
        sizeBytes = SizeBytes,
        keyId = KeyId
    });
}
public sealed record DriverPackageRecord(DriverPackageManifest Manifest, int ChunkCount, DateTimeOffset CreatedAt, string OwnerSubject);
public sealed record DriverDeployment(string GatewayId, Guid PackageId, string DriverId, string Version, string OwnerSubject,
    DateTimeOffset Deadline, Guid? PreviousPackageId = null, string? ActualVersion = null, string? Detail = null);

public static partial class SignedDriverPackage
{
    public const int MaximumCompressedBytes = 16 * 1024 * 1024;
    public const int ChunkBytes = 512 * 1024;
    public static void Verify(DriverPackageManifest manifest, byte[] bytes, IReadOnlyDictionary<string, string> publicKeys)
    {
        if (manifest.Format != "iot.driver-package.v1" || !Identifier().IsMatch(manifest.DriverId) || !Version.TryParse(manifest.Version, out _)
            || !Identifier().IsMatch(manifest.KeyId) || !Identifier().IsMatch(manifest.EntryAssembly) || Path.GetFileName(manifest.EntryAssembly) != manifest.EntryAssembly || !manifest.EntryAssembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || bytes.Length is < 1 or > MaximumCompressedBytes || bytes.Length != manifest.SizeBytes || manifest.Sha256.Length != 64
            || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new DriverContractException("driver.package_invalid", "驱动包格式、版本、长度或SHA-256校验未通过。");
        if (!publicKeys.TryGetValue(manifest.KeyId, out var pem)) throw new DriverContractException("driver.signer_untrusted", "驱动签名者未被服务器信任，请由平台管理员配置公钥。");
        try
        {
            using var rsa = RSA.Create();
            if (pem.Contains("-----BEGIN", StringComparison.Ordinal)) rsa.ImportFromPem(pem);
            else rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(pem), out _);
            if (rsa.KeySize < 2048 || !rsa.VerifyData(manifest.SigningPayload(), Convert.FromBase64String(manifest.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new DriverContractException("driver.signature_invalid", "驱动包签名校验失败。");
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
        { throw new DriverContractException("driver.signature_invalid", "驱动包签名或信任公钥无效。"); }
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); long expanded = 0;
        if (archive.Entries.Count is < 1 or > 256) throw new DriverContractException("driver.archive_invalid", "驱动包文件数量需在1到256之间。");
        long actualExpanded = 0; var buffer = new byte[65536];
        foreach (var entry in archive.Entries)
        {
            var parts = entry.FullName.Split('/'); expanded += entry.Length;
            if (entry.FullName.StartsWith('/') || entry.FullName.Contains('\\') || parts.Any(part => part is ".." or "." || part.Contains(':'))
                || !names.Add(entry.FullName) || (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000 || expanded > 64 * 1024 * 1024
                || !string.IsNullOrEmpty(entry.Name) && Path.GetExtension(entry.Name).ToLowerInvariant() is not (".dll" or ".json" or ".so" or ".dylib" or ".pdb" or ".txt"))
                throw new DriverContractException("driver.archive_invalid", "驱动包包含不允许的路径、链接、重复文件或超出64MB解压限制。");
            if (!string.IsNullOrEmpty(entry.Name))
            {
                using var input = entry.Open(); long actual = 0; int length;
                while ((length = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    actual += length; actualExpanded += length;
                    if (actual > entry.Length || actualExpanded > 64 * 1024 * 1024) throw new DriverContractException("driver.archive_invalid", "驱动包实际解压长度超出限制。");
                }
                if (actual != entry.Length) throw new DriverContractException("driver.archive_invalid", "驱动包解压长度与清单不符。");
            }
        }
        if (archive.GetEntry(manifest.EntryAssembly) is null) throw new DriverContractException("driver.entry_missing", "驱动入口程序集不在包根目录中。");
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();
}
