using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace IoTPlatform.WebApi.Tests;

// Only protocol-independent test fixtures opt into generated device replies.
public sealed class SimulatorApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Commands:Transport", "Simulator");
        builder.UseSetting("Workers:CommandsEnabled", "true");
    }
}
