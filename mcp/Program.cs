using System.Net;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

if (args is not ([] or ["--http"]))
{
    Console.Error.WriteLine("Usage: ForeverPool.Mcp [--http]");
    return 2;
}

try
{
    using var pool = new PoolReader();
    if (args is ["--http"])
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 5090);
            options.Limits.MaxRequestBodySize = 64 * 1024;
        });
        builder.Services.AddSingleton(pool);
        builder.Services.AddMcpServer().WithHttpTransport().WithTools<PoolTools>();
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (!Equals(context.Connection.RemoteIpAddress, IPAddress.Loopback) ||
                context.Request.Host.Host is not ("127.0.0.1" or "localhost") ||
                context.Request.Headers.ContainsKey("Origin"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            context.Response.Headers.CacheControl = "no-store";
            await next(context);
        });
        app.MapMcp("/mcp");
        await app.RunAsync();
    }
    else
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Services.AddSingleton(pool);
        builder.Services.AddMcpServer().WithStdioServerTransport().WithTools<PoolTools>();
        using var host = builder.Build();
        await host.RunAsync();
    }
    return 0;
}
catch (InvalidOperationException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
