using IoTPlatform.Modules.Devices;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class DeviceCredentialTypeTests
{
    [Fact]
    public void Unsupported_legacy_certificate_tokens_cannot_authenticate_as_bearer_secrets()
    {
        var now = DateTimeOffset.UtcNow;
        var issued = DeviceCredential.Issue(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DeviceCredentialType.PreSharedKey, "primary", now.AddDays(1), now);
        Assert.True(issued.Credential.IsActive(now));
        Assert.False((issued.Credential with { Type = DeviceCredentialType.ClientCertificate }).IsActive(now));
        Assert.False(issued.Credential.IsActive(now.AddDays(2)));
        Assert.False(issued.Credential.Revoke(now).IsActive(now));
    }
}
