using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Modules.Devices;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class GatewayOwnershipTests
{
    [Fact]
    public async Task Gateway_scope_fencing_handoff_and_offline_expiry_never_grant_two_executors()
    {
        var clock = new Clock(); var documents = new InMemoryPlatformDocumentStore(); var ownership = new GatewayOwnershipService(documents, clock);
        var tenant = Guid.NewGuid(); var device = Guid.NewGuid(); var otherTenant = Guid.NewGuid();
        var a = new GatewayExecutionIdentity("site-a", "installation-a", TimeSpan.FromSeconds(30));
        var b = new GatewayExecutionIdentity("site-b", "installation-b", TimeSpan.FromSeconds(30));
        await ownership.SetAuthorizationAsync(tenant, a.GatewayId, true); await ownership.SetAuthorizationAsync(tenant, b.GatewayId, true);
        await ownership.AssignAsync(tenant, device, a.GatewayId, 0);
        var first = (await ownership.AcquireAsync(tenant, device, a))!; Assert.NotNull(first);
        Assert.Null(await ownership.AcquireAsync(tenant, device, a with { SessionId = "another-installation" }));
        Assert.Null(await ownership.AcquireAsync(tenant, device, b));
        Assert.Null(await ownership.AcquireAsync(otherTenant, device, a));
        // Renewing a lease does not invalidate the user's assignment revision.
        await ownership.AcquireAsync(tenant, device, a);
        await ownership.AssignAsync(tenant, device, b.GatewayId, 1);
        Assert.False(await ownership.ValidateAsync(first));
        Assert.Null(await ownership.AcquireAsync(tenant, device, b));
        await ownership.ReleaseAsync(first);
        var second = (await ownership.AcquireAsync(tenant, device, b))!;
        Assert.True(second.Fence > first.Fence); Assert.True(await ownership.ValidateAsync(second));
        await ownership.ReleaseAsync(first); Assert.True(await ownership.ValidateAsync(second));
        // Offline old collectors retain their bounded lease. The new site waits past it.
        await ownership.AssignAsync(tenant, device, a.GatewayId, 2);
        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.True(second.LocalExpiresAt < clock.GetUtcNow());
        Assert.Null(await ownership.AcquireAsync(tenant, device, a));
        clock.Advance(TimeSpan.FromSeconds(7));
        var third = (await ownership.AcquireAsync(tenant, device, a))!;
        Assert.True(third.Fence > second.Fence); Assert.False(await ownership.ValidateAsync(second));
        await ownership.SetAuthorizationAsync(tenant, a.GatewayId, false);
        Assert.False(await ownership.ValidateAsync(third));
        Assert.Null(await ownership.AcquireAsync(tenant, device, a));
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan time) => _now += time;
    }
}
