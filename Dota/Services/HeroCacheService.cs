using System.Net.Http.Json;
using System.Text.Json;

namespace Dota.Services;

public class HeroCacheService
{
    private readonly HttpClient _httpClient;
    private Dictionary<int, string>? _imgPaths;   // heroId -> "/apps/.../storm_spirit.png"
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Базы, к которым приклеиваем относительный путь из API (первая, что ответит 200)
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

    /// <summary>Возвращает полный URL портрета героя или null.</summary>
    public async Task<string?> GetPortraitUrl(int heroId, CancellationToken ct)
    {
        await EnsureLoaded(ct);
        if (_imgPaths is null || !_imgPaths.TryGetValue(heroId, out var rel)) return null;

        // чистим путь от хвостового "?" и ведущего "/"
        rel = rel.TrimStart('/').TrimEnd('?');
        foreach (var b in CdnBases)
            return $"{b}/{rel}";   // steamstatic основной
        return null;
    }

    private async Task EnsureLoaded(CancellationToken ct)
    {
        if (_imgPaths != null) return;
        await _lock.WaitAsync(ct);
        try
        {
            if (_imgPaths != null) return;
            var resp = await _httpClient.GetAsync("heroStats", ct);   // ← именно heroStats, там есть img
            if (!resp.IsSuccessStatusCode) return;
            var list = await resp.Content.ReadFromJsonAsync<List<JsonElement>>(cancellationToken: ct) ?? new();
            _imgPaths = new Dictionary<int, string>();
            foreach (var h in list)
            {
                if (h.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number &&
                    h.TryGetProperty("img", out var img) && img.ValueKind == JsonValueKind.String)
                {
                    var v = img.GetString();
                    if (!string.IsNullOrEmpty(v)) _imgPaths[id.GetInt32()] = v;
                }
            }
        }
        finally { _lock.Release(); }
    }
}