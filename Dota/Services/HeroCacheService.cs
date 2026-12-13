using System.Net.Http.Json;
using System.Text.Json;

namespace Dota.Services;

public class HeroCacheService
{
    private readonly HttpClient _httpClient;
    private Dictionary<int, string>? _portraitCache;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private static readonly string[] CdnBases =
    {
        "https://cdn.cloudflare.steamstatic.com",
        "https://cdn.akamai.steamstatic.com",
        "https://cdn.dota2.com"
    };

    public HeroCacheService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<string?> GetPortraitUrl(int heroId, CancellationToken ct)
    {
        await EnsureLoaded(ct);
        if (_portraitCache is null || !_portraitCache.TryGetValue(heroId, out var rel)) return null;
        rel = rel.TrimStart('/').TrimEnd('?');
        return $"{CdnBases[0]}/{rel}";
    }

    private async Task EnsureLoaded(CancellationToken ct)
    {
        if (_portraitCache != null) return;
        await _lock.WaitAsync(ct);
        try
        {
            if (_portraitCache != null) return;
            var resp = await _httpClient.GetAsync("heroStats", ct);
            if (!resp.IsSuccessStatusCode) return;
            var list = await resp.Content.ReadFromJsonAsync<List<JsonElement>>(cancellationToken: ct) ?? new();
            _portraitCache = new Dictionary<int, string>();
            foreach (var h in list)
            {
                if (h.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number &&
                    h.TryGetProperty("img", out var img) && img.ValueKind == JsonValueKind.String)
                {
                    var v = img.GetString();
                    if (!string.IsNullOrEmpty(v)) _portraitCache[id.GetInt32()] = v;
                }
            }
        }
        finally { _lock.Release(); }
    }
}