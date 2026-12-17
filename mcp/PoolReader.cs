using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ModelContextProtocol;

sealed class PoolReader : IDisposable
{
    readonly HttpClient client;
    readonly string prefix;
    readonly bool local;
    readonly bool publicOnly;
    public string Guild { get; }

    public PoolReader() : this(Environment.GetEnvironmentVariable("FOREVER_POOL_MCP_API") ?? "http://127.0.0.1:5089",
        Environment.GetEnvironmentVariable("FOREVER_POOL_MCP_GUILD")?.Trim() ?? "Stood In Fire",
        Environment.GetEnvironmentVariable("FOREVER_POOL_MCP_READER_TOKEN"), false) { }

    internal PoolReader(string address, string guild, string? token, bool publicOnly)
    {
        Guild = guild;
        this.publicOnly = publicOnly;
        if (Guild.Length == 0 || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("Set FOREVER_POOL_MCP_API to the API origin and FOREVER_POOL_MCP_GUILD to a guild name.");

        local = !publicOnly && string.IsNullOrWhiteSpace(token);
        var loopback = uri.Scheme == "http" && uri.Host == "127.0.0.1";
        if ((local && !loopback) || (!local && !loopback && uri.Scheme != "https"))
            throw new InvalidOperationException("Token-free MCP requires a 127.0.0.1 HTTP API. A private API requires HTTPS or loopback and a dedicated reader token.");

        client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = uri,
            Timeout = TimeSpan.FromSeconds(15)
        };
        if (!local && !publicOnly) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        prefix = "/api/guilds/" + Uri.EscapeDataString(Guild);
    }

    public async Task<PoolResult> Read(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (!publicOnly)
            {
                var access = await Get(local ? "/local/status" : "/mcp/access", cancellationToken);
                var expected = local ? "forever-pool-local" : "forever-pool-reader";
                if (access.ValueKind != JsonValueKind.Object || !access.TryGetProperty("mode", out var mode) ||
                    mode.ValueKind != JsonValueKind.String || mode.GetString() != expected)
                    throw new McpException("The API did not confirm the configured access mode.");
            }

            return new PoolResult(Guild, await Get(path, cancellationToken));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new McpException("The Forever Pool API timed out.");
        }
        catch (HttpRequestException)
        {
            throw new McpException("The Forever Pool API could not be reached. Start it and check the configured address.");
        }
        catch (JsonException)
        {
            throw new McpException("The Forever Pool API returned an unreadable response.");
        }
    }

    async Task<JsonElement> Get(string path, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(prefix + path, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new McpException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    "Access denied. Check the configured guild and use a dedicated read-only token for a private API.",
                HttpStatusCode.NotFound =>
                    "The resource was not found. Check the character ID or use an API build that supports MCP.",
                _ => $"The Forever Pool API returned HTTP {(int)response.StatusCode}."
            });
        await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(content, cancellationToken: cancellationToken);
        return document.RootElement.Clone();
    }

    public void Dispose() => client.Dispose();
}

record PoolResult(string Guild, JsonElement Data);
