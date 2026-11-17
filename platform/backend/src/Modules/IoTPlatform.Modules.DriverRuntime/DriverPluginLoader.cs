using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Modules.DriverRuntime;

public sealed record DriverPluginLoadResult(
    string AssemblyPath,
    string Sha256,
    IReadOnlyList<DriverManifest> Manifests);

public static class DriverPluginLoader
{
    public static IReadOnlyList<DriverPluginLoadResult> LoadDirectory(
        DriverRuntimeManager runtime,
        string directory,
        bool requireChecksums = true)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (string.IsNullOrWhiteSpace(directory)) return [];
        var fullDirectory = Path.GetFullPath(directory);
        if (!Directory.Exists(fullDirectory)) return [];

        var results = new List<DriverPluginLoadResult>();
        foreach (var assemblyPath in Directory.EnumerateFiles(fullDirectory, "*.dll", SearchOption.TopDirectoryOnly)
                     .Order(StringComparer.Ordinal))
        {
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assemblyPath))).ToLowerInvariant();
            VerifySidecar(assemblyPath, hash, requireChecksums);
            var context = new PluginLoadContext(assemblyPath);
            var assembly = context.LoadFromAssemblyPath(assemblyPath);
            var factories = assembly.GetTypes()
                .Where(type => !type.IsAbstract && !type.IsInterface
                    && typeof(IPlatformDriverFactory).IsAssignableFrom(type)
                    && type.GetConstructor(Type.EmptyTypes) is not null)
                .Select(type => (IPlatformDriverFactory)(Activator.CreateInstance(type)
                    ?? throw new DriverContractException("driver.plugin.factory_failed", $"Could not create {type.FullName}.")))
                .ToArray();
            if (factories.Length == 0)
                throw new DriverContractException("driver.plugin.factory_missing", $"Plugin {Path.GetFileName(assemblyPath)} does not contain a public parameterless driver factory.");
            foreach (var factory in factories)
            {
                if (factory.Manifest.Checksum is { } manifestHash
                    && !string.Equals(manifestHash, hash, StringComparison.OrdinalIgnoreCase))
                    throw new DriverContractException("driver.plugin.checksum_mismatch", $"Manifest checksum does not match {Path.GetFileName(assemblyPath)}.");
                runtime.Register(factory);
            }
            results.Add(new DriverPluginLoadResult(assemblyPath, hash, factories.Select(factory => factory.Manifest).ToArray()));
        }
        return results;
    }

    public static DriverPluginLoadResult LoadPackage(DriverRuntimeManager runtime, string assemblyPath, string expectedDriverId, string expectedVersion)
    {
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assemblyPath))).ToLowerInvariant();
        var context = new PluginLoadContext(assemblyPath); var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
        var factories = assembly.GetTypes().Where(type => type.IsVisible && !type.IsAbstract && !type.IsInterface
            && typeof(IPlatformDriverFactory).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            .Select(type => (IPlatformDriverFactory)Activator.CreateInstance(type)!).ToArray();
        if (factories.Length != 1 || factories[0].Manifest.DriverId != expectedDriverId || factories[0].Manifest.Version != expectedVersion)
            throw new DriverContractException("driver.package_manifest_mismatch", "驱动入口必须提供一个公开工厂，且标识与版本需匹配签名清单。");
        runtime.Register(factories[0]);
        return new(assemblyPath, hash, [factories[0].Manifest]);
    }

    private static void VerifySidecar(string assemblyPath, string actual, bool required)
    {
        var sidecar = assemblyPath + ".sha256";
        if (!File.Exists(sidecar))
        {
            if (required)
                throw new DriverContractException("driver.plugin.checksum_required", $"Plugin {Path.GetFileName(assemblyPath)} requires a .sha256 sidecar.");
            return;
        }
        var expected = File.ReadAllText(sidecar).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            throw new DriverContractException("driver.plugin.checksum_mismatch", $"Plugin checksum does not match {Path.GetFileName(assemblyPath)}.");
    }

    private sealed class PluginLoadContext(string mainAssemblyPath) : AssemblyLoadContext(isCollectible: false)
    {
        private readonly AssemblyDependencyResolver _resolver = new(mainAssemblyPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name == typeof(IPlatformDriverFactory).Assembly.GetName().Name)
                return null;
            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}
