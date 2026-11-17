using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.DriverRuntime;
using Microsoft.Extensions.Configuration;

namespace IoTPlatform.DeviceGateway;

public sealed record DriverBootFailure(Guid TenantId, string Detail, string? ActualVersion);
public sealed record InstalledDriver(Guid TenantId, Guid PackageId, DriverPackageManifest Manifest, Guid DeploymentId, InstalledDriver? Previous = null);
public sealed class ManagedDriverRegistry(IConfiguration configuration)
{
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, InstalledDriver> _loaded = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, InstalledDriver> Loaded => _loaded;
    public Dictionary<Guid, DriverBootFailure> BootFailures { get; } = [];
    public bool Enabled => configuration.GetValue("Drivers:AllowRemoteUpdates", false) && !string.IsNullOrWhiteSpace(configuration["Drivers:ManagedDirectory"]);
    public IReadOnlyList<Guid> TenantIds => configuration.GetSection("Drivers:UpdateTenantIds").GetChildren().Select(value => Guid.TryParse(value.Value, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToArray();
    private string Root => Path.GetFullPath(configuration["Drivers:ManagedDirectory"] ?? throw new InvalidOperationException("Managed driver directory required."));
    private IReadOnlyDictionary<string, string> Keys => configuration.GetSection("Drivers:TrustedKeys").GetChildren().ToDictionary(key => key.Key, key => key.Value ?? "");
    private string RegistryPath => Path.Combine(Root, "active.json");

    public void Load(DriverRuntimeManager runtime)
    {
        if (!Enabled) return;
        if (File.Exists(Path.Combine(Root, "failures.json")))
            foreach (var item in JsonSerializer.Deserialize<Dictionary<Guid, DriverBootFailure>>(File.ReadAllText(Path.Combine(Root, "failures.json")), _json) ?? []) BootFailures[item.Key] = item.Value;
        var active = Read(); var changed = false;
        foreach (var (driverId, installed) in active.ToArray())
        {
            try { LoadOne(runtime, installed); _loaded[driverId] = installed; }
            catch (Exception error)
            {
                var detail = "新驱动启动失败（" + error.GetType().Name + "）。"; string? actual = null;
                if (installed.Previous is { } previous)
                {
                    try { LoadOne(runtime, previous); active[driverId] = previous; _loaded[driverId] = previous; actual = previous.Manifest.Version; detail += "已自动恢复上一版本。"; }
                    catch (Exception) { active.Remove(driverId); detail += "上一版本也无法启动，已停用该扩展驱动。"; }
                }
                else { active.Remove(driverId); detail += "已停用该扩展驱动。"; }
                BootFailures[installed.DeploymentId] = new(installed.TenantId, detail, actual); changed = true;
            }
        }
        if (changed) { SaveFailures(); Write(active); }
    }

    public void AcknowledgeBootFailure(Guid id) { BootFailures.Remove(id); SaveFailures(); }
    private void SaveFailures()
    {
        Directory.CreateDirectory(Root); var path = Path.Combine(Root, "failures.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(BootFailures, _json)); File.Move(path + ".tmp", path, true);
    }

    public InstalledDriver Install(Guid tenantId, Guid packageId, Guid deploymentId, DriverPackageManifest manifest, byte[] bytes)
    {
        if (!Enabled || !TenantIds.Contains(tenantId)) throw new InvalidOperationException("Gateway has not enabled signed updates for this tenant.");
        SignedDriverPackage.Verify(manifest, bytes, Keys);
        Directory.CreateDirectory(Root); Directory.CreateDirectory(Path.Combine(Root, "archives")); Directory.CreateDirectory(Path.Combine(Root, "packages"));
        var archivePath = Path.Combine(Root, "archives", packageId.ToString("N") + ".zip");
        var target = Path.Combine(Root, "packages", packageId.ToString("N"));
        var temporary = target + "." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temporary);
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            foreach (var entry in archive.Entries)
            {
                var path = Path.GetFullPath(Path.Combine(temporary, entry.FullName));
                if (!path.StartsWith(temporary + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException("Package path escaped.");
                if (string.IsNullOrEmpty(entry.Name)) Directory.CreateDirectory(path);
                else { Directory.CreateDirectory(Path.GetDirectoryName(path)!); using var input = entry.Open(); using var output = File.Create(path); input.CopyTo(output); }
            }
            if (!Directory.Exists(target)) Directory.Move(temporary, target);
            else VerifyExtracted(target, bytes);
            File.WriteAllBytes(archivePath + ".tmp", bytes); File.Move(archivePath + ".tmp", archivePath, true);
            var active = Read(); var previous = active.GetValueOrDefault(manifest.DriverId);
            if (previous?.DeploymentId == deploymentId) return previous;
            var installed = new InstalledDriver(tenantId, packageId, manifest, deploymentId, previous is null ? null : previous with { Previous = null });
            active[manifest.DriverId] = installed; Write(active); return installed;
        }
        finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
    }

    private void LoadOne(DriverRuntimeManager runtime, InstalledDriver installed)
    {
        if (!TenantIds.Contains(installed.TenantId)) throw new InvalidOperationException("Tenant update authorization was removed.");
        var bytes = File.ReadAllBytes(Path.Combine(Root, "archives", installed.PackageId.ToString("N") + ".zip"));
        SignedDriverPackage.Verify(installed.Manifest, bytes, Keys);
        var target = Path.Combine(Root, "packages", installed.PackageId.ToString("N")); VerifyExtracted(target, bytes);
        DriverPluginLoader.LoadPackage(runtime, Path.Combine(target, installed.Manifest.EntryAssembly), installed.Manifest.DriverId, installed.Manifest.Version);
    }
    private static void VerifyExtracted(string directory, byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read); var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name)))
        {
            names.Add(entry.FullName); using var source = entry.Open(); using var file = File.OpenRead(Path.Combine(directory, entry.FullName));
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(source), SHA256.HashData(file))) throw new InvalidDataException("Installed driver checksum mismatch.");
        }
        if (Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any(file => !names.Contains(Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/'))))
            throw new InvalidDataException("Unexpected file in installed driver package.");
    }
    private Dictionary<string, InstalledDriver> Read() => File.Exists(RegistryPath) ? JsonSerializer.Deserialize<Dictionary<string, InstalledDriver>>(File.ReadAllText(RegistryPath), _json) ?? [] : [];
    private void Write(Dictionary<string, InstalledDriver> active)
    {
        Directory.CreateDirectory(Root); File.WriteAllText(RegistryPath + ".tmp", JsonSerializer.Serialize(active, _json)); File.Move(RegistryPath + ".tmp", RegistryPath, true);
        if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); File.SetUnixFileMode(RegistryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
    }
}
