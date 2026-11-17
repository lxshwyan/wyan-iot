using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Devices;

public enum DeviceKind
{
    Device = 1,
    Gateway = 2,
    Child = 3,
}

public enum DeviceLifecycleStatus
{
    Provisioning = 1,
    Active = 2,
    Disabled = 3,
    Decommissioned = 4,
}

public enum DeviceConnectionMode
{
    PlatformAuthenticated = 1,
    DriverManaged = 2,
}

public sealed record Device(
    Guid Id,
    Guid TenantId,
    Guid ProductProfileId,
    Guid? ParentDeviceId,
    string Name,
    string ExternalId,
    DeviceKind Kind,
    DeviceLifecycleStatus LifecycleStatus,
    string TransportConfig,
    string DeviceConfig,
    long Revision,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset? DecommissionedAt,
    DateTimeOffset CreatedAt,
    DeviceConnectionMode ConnectionMode = DeviceConnectionMode.PlatformAuthenticated)
{
    public static Device Create(
        Guid id,
        Guid tenantId,
        Guid productProfileId,
        Guid? parentDeviceId,
        string name,
        string externalId,
        DateTimeOffset createdAt) =>
        Register(
            id,
            tenantId,
            productProfileId,
            parentDeviceId,
            name,
            externalId,
            parentDeviceId is null ? DeviceKind.Device : DeviceKind.Child,
            "{}",
            "{}",
            createdAt);

    public static Device Register(
        Guid id,
        Guid tenantId,
        Guid productProfileId,
        Guid? parentDeviceId,
        string name,
        string externalId,
        DeviceKind kind,
        string transportConfig,
        string deviceConfig,
        DateTimeOffset createdAt,
        DeviceConnectionMode connectionMode = DeviceConnectionMode.PlatformAuthenticated)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || productProfileId == Guid.Empty)
        {
            throw new DomainRuleException("device.identifier_required", "设备、租户和产品标识不能为空。");
        }

        if (parentDeviceId == id)
        {
            throw new DomainRuleException("device.parent_cycle", "设备不能成为自己的父设备。");
        }

        if (!Enum.IsDefined(kind) || (parentDeviceId is not null && kind != DeviceKind.Child) || parentDeviceId is null && kind == DeviceKind.Child)
        {
            throw new DomainRuleException(
                "device.kind_invalid",
                "子设备必须使用 Child 类型，独立设备必须使用 Device 或 Gateway 类型。");
        }

        if (!Enum.IsDefined(connectionMode))
        {
            throw new DomainRuleException(
                "device.connection_mode_invalid",
                "设备连接模式无效。");
        }

        return new Device(
            id,
            tenantId,
            productProfileId,
            parentDeviceId,
            NormalizeRequired(name, "device.name_required", "设备名称不能为空。"),
            NormalizeRequired(externalId, "device.external_id_required", "设备外部标识不能为空。"),
            kind,
            DeviceLifecycleStatus.Provisioning,
            NormalizeConfig(transportConfig, "device.transport_config_invalid"),
            NormalizeConfig(deviceConfig, "device.config_invalid"),
            Revision: 1,
            ActivatedAt: null,
            DecommissionedAt: null,
            createdAt,
            connectionMode);
    }

    public Device Activate(DateTimeOffset now, bool hasActiveCredential)
    {
        EnsureNotDecommissioned();
        if (ConnectionMode == DeviceConnectionMode.PlatformAuthenticated
            && ParentDeviceId is null
            && !hasActiveCredential)
        {
            throw new DomainRuleException(
                "device.credential_required",
                "设备启用前必须至少有一个有效凭证。");
        }

        return this with
        {
            LifecycleStatus = DeviceLifecycleStatus.Active,
            ActivatedAt = ActivatedAt ?? now,
            Revision = Revision + 1,
        };
    }

    public Device Disable()
    {
        EnsureNotDecommissioned();
        return this with
        {
            LifecycleStatus = DeviceLifecycleStatus.Disabled,
            Revision = Revision + 1,
        };
    }

    public Device Decommission(DateTimeOffset now)
    {
        EnsureNotDecommissioned();
        return this with
        {
            LifecycleStatus = DeviceLifecycleStatus.Decommissioned,
            DecommissionedAt = now,
            Revision = Revision + 1,
        };
    }

    public Device ReplaceConfiguration(
        string name,
        string transportConfig,
        string deviceConfig,
        Guid? productProfileId = null)
    {
        EnsureNotDecommissioned();
        if (productProfileId == Guid.Empty)
            throw new DomainRuleException("device.product_required", "产品版本标识不能为空。");
        return this with
        {
            ProductProfileId = productProfileId ?? ProductProfileId,
            Name = NormalizeRequired(name, "device.name_required", "设备名称不能为空。"),
            TransportConfig = NormalizeConfig(
                transportConfig,
                "device.transport_config_invalid"),
            DeviceConfig = NormalizeConfig(deviceConfig, "device.config_invalid"),
            Revision = Revision + 1,
        };
    }

    public Device BindProfile(Guid productProfileId)
    {
        EnsureNotDecommissioned();
        if (productProfileId == Guid.Empty)
        {
            throw new DomainRuleException("device.product_required", "ProfileVersion 标识不能为空。");
        }

        return this with { ProductProfileId = productProfileId, Revision = Revision + 1 };
    }

    private void EnsureNotDecommissioned()
    {
        if (LifecycleStatus == DeviceLifecycleStatus.Decommissioned)
        {
            throw new DomainRuleException(
                "device.decommissioned_immutable",
                "已退役设备不可再修改或启用。");
        }
    }

    internal static string NormalizeConfig(string value, string code)
    {
        if (Encoding.UTF8.GetByteCount(value) > 256 * 1024)
        {
            throw new DomainRuleException(code, "设备配置不能超过 256 KiB。");
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException();
            }

            return document.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            throw new DomainRuleException(code, "设备配置必须是有效 JSON 对象。");
        }
    }

    private static string NormalizeRequired(string value, string code, string message)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length == 0)
        {
            throw new DomainRuleException(code, message);
        }

        if (normalized.Length > 128)
        {
            throw new DomainRuleException("device.value_too_long", "设备文本字段不能超过 128 个字符。");
        }

        return normalized;
    }
}
