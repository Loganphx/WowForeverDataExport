using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

sealed partial class ArmoryMedia(IHttpClientFactory clients, IConfiguration configuration) : IDisposable
{
    readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 512 });
    readonly string region = configuration["ArmoryRegion"]?.ToLowerInvariant() is ("eu" or "tw" or "kr") and var configured
        ? configured : "us";

    public async Task<ArmoryAppearance?> Find(string name, CancellationToken cancellationToken)
    {
        var slug = string.Join('-', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        if (!NameSlug().IsMatch(slug)) return null;

        if (cache.TryGetValue(slug, out ArmoryAppearance? cached)) return cached;
        var locale = region switch { "eu" => "en-gb", "kr" => "ko-kr", "tw" => "zh-tw", _ => "en-us" };
        var path = $"{locale}/forever/{region}/armory/character/{Uri.EscapeDataString(slug)}/";
        using var client = clients.CreateClient("armory");
        var profile = new Uri(client.BaseAddress!, path);
        string? image = null;
        var duration = TimeSpan.FromMinutes(2);
        try
        {
            using var response = await client.GetAsync(profile, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                image = FindRender(await response.Content.ReadAsStringAsync(cancellationToken), region);
                if (image is not null) duration = TimeSpan.FromMinutes(30);
            }
            else if (response.StatusCode == HttpStatusCode.NotFound) duration = TimeSpan.FromMinutes(10);
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }

        var appearance = new ArmoryAppearance(profile.AbsoluteUri, image);
        cache.Set(slug, appearance, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = duration });
        return appearance;
    }

    internal static string? FindRender(string page, string region)
    {
        foreach (Match match in MainRender().Matches(page))
            if (match.Groups["region"].Value == region)
                return match.Groups["url"].Value;
        return null;
    }

    [GeneratedRegex(@"\A[\p{L}\p{M}]+(?:-[\p{L}\p{M}]+)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameSlug();

    [GeneratedRegex("""
        "main-raw"\s*:\s*\{\s*"url"\s*:\s*"(?<url>https://render\.worldofwarcraft\.com/forever-(?<region>us|eu|tw|kr)/character/(?:[0-9]+/)+[0-9]+-main-raw\.png)"
        """, RegexOptions.CultureInvariant)]
    private static partial Regex MainRender();

    public void Dispose() => cache.Dispose();
}

sealed record ArmoryAppearance(string Profile, string? Image);
