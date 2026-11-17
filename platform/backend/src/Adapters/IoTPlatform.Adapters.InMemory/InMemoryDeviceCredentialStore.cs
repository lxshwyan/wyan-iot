using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryDeviceCredentialStore : IDeviceCredentialStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, DeviceCredential> _credentials = [];

    public ValueTask AddAsync(
        DeviceCredential credential,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_credentials.Values.Any(existing =>
                existing.TenantId == credential.TenantId
                && existing.DeviceId == credential.DeviceId
                && string.Equals(existing.KeyId, credential.KeyId, StringComparison.OrdinalIgnoreCase)
                && existing.Status == DeviceCredentialStatus.Active))
            {
                throw new DomainRuleException(
                    "device.credential_key_duplicate",
                    "同一设备不能存在相同 Key ID 的有效凭证。");
            }

            _credentials.Add(credential.Id, credential);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask UpdateAsync(
        DeviceCredential credential,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _credentials[credential.Id] = credential;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<DeviceCredential?> FindAsync(
        Guid tenantId,
        Guid credentialId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var credential = _credentials.GetValueOrDefault(credentialId);
            return ValueTask.FromResult(credential?.TenantId == tenantId ? credential : null);
        }
    }

    public ValueTask<IReadOnlyList<DeviceCredential>> ListAsync(
        Guid tenantId,
        Guid deviceId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceCredential>>(
                _credentials.Values
                    .Where(credential =>
                        credential.TenantId == tenantId && credential.DeviceId == deviceId)
                    .OrderByDescending(credential => credential.CreatedAt)
                    .ToArray());
        }
    }
}
