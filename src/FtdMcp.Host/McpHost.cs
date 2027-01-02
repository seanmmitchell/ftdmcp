using FtdMcp.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace FtdMcp.Host;

public static class McpHost
{
    public static async Task RunAsync(IBuilder bridge, bool http)
    {
        if (http)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.ConfigureKestrel(k => k.Listen(System.Net.IPAddress.Loopback, 26865));
            builder.Services.AddSingleton(bridge);
            builder.Services.AddMcpServer().WithHttpTransport().WithTools<BuilderTools>().WithBuilderContract();
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                if (context.Request.Host.Host is not ("127.0.0.1" or "localhost") || context.Request.Headers.ContainsKey("Origin"))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                await next();
            });
            app.MapMcp("/mcp");
            await app.RunAsync();
            return;
        }
        var server = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        server.Logging.AddConsole(c => c.LogToStandardErrorThreshold = LogLevel.Trace);
        server.Services.AddSingleton(bridge);
        server.Services.AddMcpServer().WithStdioServerTransport().WithTools<BuilderTools>().WithBuilderContract();
        await server.Build().RunAsync();
    }
}
