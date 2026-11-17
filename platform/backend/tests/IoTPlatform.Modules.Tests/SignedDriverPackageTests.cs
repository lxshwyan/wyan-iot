using System.IO.Compression;
using System.Security.Cryptography;
using IoTPlatform.Adapters.ModbusTcp;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.DeviceGateway;
using IoTPlatform.Modules.DriverRuntime;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class SignedDriverPackageTests
{
    [Fact]
    public void A_valid_signature_is_required_and_archive_paths_cannot_escape()
    {
        using var rsa = RSA.Create(2048); var (manifest, bytes) = Package(rsa, "fixture.dll", [1, 2, 3], "1.0.0");
        var keys = new Dictionary<string, string> { ["fixture"] = rsa.ExportSubjectPublicKeyInfoPem() };
        SignedDriverPackage.Verify(manifest, bytes, keys);
        Assert.Throws<DriverContractException>(() => SignedDriverPackage.Verify(manifest, [.. bytes, 1], keys));
        Assert.Throws<DriverContractException>(() => SignedDriverPackage.Verify(manifest with { DriverId = "other.driver" }, bytes, keys));
        Assert.Throws<DriverContractException>(() => SignedDriverPackage.Verify(manifest, bytes, new Dictionary<string, string>()));
        var (unsafeManifest, unsafeBytes) = Package(rsa, "../fixture.dll", [1, 2, 3], "1.0.0");
        Assert.Throws<DriverContractException>(() => SignedDriverPackage.Verify(unsafeManifest, unsafeBytes, keys));
    }

    [Fact]
    public async Task Gateway_loads_a_real_plugin_and_recovers_the_previous_package_when_a_new_manifest_does_not_match()
    {
        using var rsa = RSA.Create(2048); var tenant = Guid.NewGuid(); var firstId = Guid.NewGuid(); var secondId = Guid.NewGuid(); var secondDeployment = Guid.NewGuid();
        var directory = Path.Combine(Path.GetTempPath(), "iot-driver-test-" + Guid.NewGuid().ToString("N"));
        var factory = new ModbusTcpDriverFactory(); var entry = Path.GetFileName(typeof(ModbusTcpDriverFactory).Assembly.Location);
        var bytes = File.ReadAllBytes(typeof(ModbusTcpDriverFactory).Assembly.Location);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Drivers:AllowRemoteUpdates"] = "true",
            ["Drivers:ManagedDirectory"] = directory,
            ["Drivers:UpdateTenantIds:0"] = tenant.ToString(),
            ["Drivers:TrustedKeys:fixture"] = rsa.ExportSubjectPublicKeyInfoPem()
        }).Build();
        try
        {
            var (firstManifest, firstBytes) = Package(rsa, entry, bytes, factory.Manifest.Version, factory.Manifest.DriverId);
            new ManagedDriverRegistry(config).Install(tenant, firstId, Guid.NewGuid(), firstManifest, firstBytes);
            var initial = new ManagedDriverRegistry(config); await using (var runtime = new DriverRuntimeManager()) { initial.Load(runtime); Assert.Equal(factory.Manifest.Version, Assert.Single(runtime.ListManifests()).Version); }
            var (secondManifest, secondBytes) = Package(rsa, entry, bytes, "999.0.0", factory.Manifest.DriverId);
            initial.Install(tenant, secondId, secondDeployment, secondManifest, secondBytes);
            var restarted = new ManagedDriverRegistry(config); await using var secondRuntime = new DriverRuntimeManager(); restarted.Load(secondRuntime);
            Assert.Equal(factory.Manifest.Version, Assert.Single(secondRuntime.ListManifests()).Version);
            Assert.Equal(firstId, restarted.Loaded[factory.Manifest.DriverId].PackageId);
            Assert.Contains(secondDeployment, restarted.BootFailures.Keys); Assert.Contains("恢复上一版本", restarted.BootFailures[secondDeployment].Detail);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static (DriverPackageManifest Manifest, byte[] Bytes) Package(RSA rsa, string entry, byte[] assembly, string version, string driverId = "fixture.driver")
    {
        using var stream = new MemoryStream(); using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true)) { var item = archive.CreateEntry(entry); using var output = item.Open(); output.Write(assembly); }
        var bytes = stream.ToArray(); var manifest = new DriverPackageManifest("iot.driver-package.v1", driverId, version, entry, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), bytes.Length, "fixture", "");
        return (manifest with { Signature = Convert.ToBase64String(rsa.SignData(manifest.SigningPayload(), HashAlgorithmName.SHA256, RSASignaturePadding.Pss)) }, bytes);
    }
}
