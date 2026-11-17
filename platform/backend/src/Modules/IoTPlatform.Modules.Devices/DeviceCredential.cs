using System.Security.Cryptography;
using System.Text;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Devices;

public enum DeviceCredentialType
{
    PreSharedKey = 1,
    ApiToken = 2,
    ClientCertificate = 3,
}

public enum DeviceCredentialStatus
{
    Active = 1,
    Revoked = 2,
}

public sealed record DeviceCredential(
    Guid Id,
    Guid TenantId,
    Guid DeviceId,
    DeviceCredentialType Type,
    string KeyId,
    string SecretHash,
    string Fingerprint,
    DeviceCredentialStatus Status,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset CreatedAt)
{
    public static IssuedDeviceCredential Issue(
        Guid id,
        Guid tenantId,
        Guid deviceId,
        DeviceCredentialType type,
        string keyId,
        DateTimeOffset? expiresAt,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || deviceId == Guid.Empty)
        {
            throw new DomainRuleException("device.credential_identifier_required", "凭证、租户和设备标识不能为空。");
        }

        if (type == DeviceCredentialType.ClientCertificate)
        {
            throw new DomainRuleException("device.certificate_unsupported", "尚未配置设备证书签发服务，请选择预共享密钥或 API Token。");
        }

        if (!Enum.IsDefined(type))
        {
            throw new DomainRuleException("device.credential_type_invalid", "设备凭证类型无效。");
        }

        var normalizedKeyId = keyId.Trim();
        if (normalizedKeyId.Length is 0 or > 128)
        {
            throw new DomainRuleException("device.credential_key_id_invalid", "凭证 Key ID 长度必须在 1 到 128 之间。");
        }

        if (expiresAt is { } expiration && expiration <= now)
        {
            throw new DomainRuleException("device.credential_expiry_invalid", "凭证过期时间必须晚于当前时间。");
        }

        var secret = CreateSecret();
        var hash = HashSecret(secret);
        var credential = new DeviceCredential(
            id,
            tenantId,
            deviceId,
            type,
            normalizedKeyId,
            hash,
            hash[..16],
            DeviceCredentialStatus.Active,
            expiresAt,
            RevokedAt: null,
            now);
        return new IssuedDeviceCredential(credential, secret);
    }

    public bool IsActive(DateTimeOffset now) =>
        Type != DeviceCredentialType.ClientCertificate && Status == DeviceCredentialStatus.Active && (ExpiresAt is null || ExpiresAt > now);

    public bool Verify(string secret) =>
        CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(SecretHash),
            Convert.FromHexString(HashSecret(secret)));

    public DeviceCredential Revoke(DateTimeOffset now)
    {
        if (Status == DeviceCredentialStatus.Revoked)
        {
            return this;
        }

        return this with { Status = DeviceCredentialStatus.Revoked, RevokedAt = now };
    }

    private static string CreateSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return "iot_" + Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string HashSecret(string secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();
}

public sealed record IssuedDeviceCredential(DeviceCredential Credential, string Secret);
