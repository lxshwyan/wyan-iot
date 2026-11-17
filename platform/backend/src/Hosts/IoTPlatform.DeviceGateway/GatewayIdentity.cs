using Microsoft.Extensions.Configuration;

namespace IoTPlatform.DeviceGateway;

internal static class GatewayIdentity
{
    public static string Resolve(IConfiguration configuration)
    {
        var value = (configuration["Gateway:Id"] ?? Environment.MachineName).Trim();
        if (value.Length is 0 or > 128)
            throw new InvalidOperationException("Gateway:Id must contain 1 to 128 characters.");
        return value;
    }
}
