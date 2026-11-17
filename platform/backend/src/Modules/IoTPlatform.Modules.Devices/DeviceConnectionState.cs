using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Devices;

public enum DeviceConnectivity
{
    Unknown = 1,
    Online = 2,
    Offline = 3,
}

public sealed record DeviceConnectionState(
    Guid TenantId,
    Guid DeviceId,
    DeviceConnectivity Connectivity,
    string? SessionId,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset UpdatedAt,
    long Version)
{
    public static DeviceConnectionState Create(Guid tenantId, Guid deviceId, DateTimeOffset now)
    {
        if (tenantId == Guid.Empty || deviceId == Guid.Empty)
        {
            throw new DomainRuleException("device.connection_identifier_required", "租户和设备标识不能为空。");
        }

        return new DeviceConnectionState(
            tenantId,
            deviceId,
            DeviceConnectivity.Unknown,
            SessionId: null,
            LastSeenAt: null,
            now,
            Version: 1);
    }

    public DeviceConnectionState MarkOnline(
        string sessionId,
        DateTimeOffset observedAt,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Trim().Length > 128)
        {
            throw new DomainRuleException("device.session_invalid", "设备会话标识无效。");
        }

        if (LastSeenAt is { } lastSeen && observedAt < lastSeen)
        {
            return this;
        }

        return this with
        {
            Connectivity = DeviceConnectivity.Online,
            SessionId = sessionId.Trim(),
            LastSeenAt = observedAt,
            UpdatedAt = now,
            Version = Version + 1,
        };
    }

    public DeviceConnectionState MarkOffline(string? sessionId, DateTimeOffset now)
    {
        if (Connectivity == DeviceConnectivity.Online
            && !string.IsNullOrWhiteSpace(SessionId)
            && !string.Equals(SessionId, sessionId, StringComparison.Ordinal))
        {
            return this;
        }

        return this with
        {
            Connectivity = DeviceConnectivity.Offline,
            SessionId = null,
            UpdatedAt = now,
            Version = Version + 1,
        };
    }
}
