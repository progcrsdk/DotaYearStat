using Dota.Services;

var builder = WebApplication.CreateBuilder(args);

var httpClient = new HttpClient(new HttpClientHandler
{
    AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
    ServerCertificateCustomValidationCallback = (_, _, _, _) => true
})
{
    Timeout = TimeSpan.FromSeconds(15)
};

builder.Services.AddHttpClient<OpenDotaService>(c =>
{
    c.BaseAddress = new Uri("https://api.opendota.com/api/");
    c.DefaultRequestHeaders.Add("User-Agent", "DotaWrapped/1.0");
    c.Timeout = TimeSpan.FromSeconds(90);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
});

builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

builder.Services.AddHttpClient<HeroCacheService>(c =>
{
    c.BaseAddress = new Uri("https://api.opendota.com/api/");
    c.DefaultRequestHeaders.Add("User-Agent", "DotaWrapped/1.0");
    c.Timeout = TimeSpan.FromSeconds(30);
});

var app = builder.Build();

app.UseCors();
app.UseStaticFiles();
app.MapGet("/", () => Results.Redirect("/index.html"));

app.MapGet("/api/v1/wrapped/{steamId}", async (string steamId, int? year, OpenDotaService svc) =>
{
    var y = year ?? DateTime.Now.Year;
    try
    {
        return Results.Ok(await svc.GetPlayerStatsAsync(steamId, y));
    }
    catch (PlayerNotFoundException ex)
    {
        return Results.NotFound(new { error = ex.Message });
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
    catch (TaskCanceledException)
    {
        return Results.Problem(detail: "OpenDota не успел ответить. Попробуй ещё раз.", statusCode: 504);
    }
    catch (HttpRequestException ex)
    {
        return Results.Problem(detail: $"OpenDota недоступен: {ex.Message}", statusCode: 502);
    }
});

// Прокси картинок героев: берём URL из кэша OpenDota и качаем
app.MapGet("/api/v1/hero-image/{heroId:int}", async (int heroId, HeroCacheService cache, IWebHostEnvironment env, CancellationToken ct) =>
{
    // 1) локальный кэш
    var localPath = Path.Combine(env.WebRootPath, "heroes", $"{heroId}.png");
    if (File.Exists(localPath))
        return Results.File(await File.ReadAllBytesAsync(localPath, ct), "image/png");

    // 2) берём ПРАВИЛЬНЫЙ url из API
    var url = await cache.GetPortraitUrl(heroId, ct);
    if (string.IsNullOrEmpty(url)) return Results.NotFound();

    try
    {
        using var resp = await httpClient.GetAsync(url, ct);
        if (resp.IsSuccessStatusCode)
        {
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > 0)
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(localPath)!); await File.WriteAllBytesAsync(localPath, bytes, ct); } catch { }
                return Results.File(bytes, "image/png");
            }
        }
        else
        {
            Console.WriteLine($"[hero-image] {heroId} {url} → {(int)resp.StatusCode}");
        }
    }
    catch (Exception ex) { Console.WriteLine($"[hero-image] {heroId}: {ex.Message}"); }
    return Results.NotFound();
});

// Прокси иконок рангов (STRATZ CDN)
app.MapGet("/api/v1/rank-image/{rankIndex:int}", async (int rankIndex, IWebHostEnvironment env, CancellationToken ct) =>
{
    if (rankIndex < 1 || rankIndex > 8) return Results.NotFound();
    var localPath = Path.Combine(env.WebRootPath, "ranks", $"medal_{rankIndex}.png");
    if (File.Exists(localPath))
        return Results.File(await File.ReadAllBytesAsync(localPath, ct), "image/png");

    var url = $"https://cdn.stratz.com/images/dota2/seasonal_rank/medal_{rankIndex}.png";
    try
    {
        using var resp = await httpClient.GetAsync(url, ct);
        if (resp.IsSuccessStatusCode)
        {
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > 0)
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(localPath)!); await File.WriteAllBytesAsync(localPath, bytes, ct); } catch { }
                return Results.File(bytes, "image/png");
            }
        }
        else
        {
            Console.WriteLine($"[rank-image] {rankIndex} {url} → {(int)resp.StatusCode}");
        }
    }
    catch (Exception ex) { Console.WriteLine($"[rank-image] {rankIndex}: {ex.Message}"); }
    return Results.NotFound();
});

// Прокси звёзд ранга (STRATZ CDN)
app.MapGet("/api/v1/rank-star/{starIndex:int}", async (int starIndex, IWebHostEnvironment env, CancellationToken ct) =>
{
    if (starIndex < 1 || starIndex > 5) return Results.NotFound();
    var localPath = Path.Combine(env.WebRootPath, "ranks", $"star_{starIndex}.png");
    if (File.Exists(localPath))
        return Results.File(await File.ReadAllBytesAsync(localPath, ct), "image/png");

    var url = $"https://cdn.stratz.com/images/dota2/seasonal_rank/star_{starIndex}.png";
    try
    {
        using var resp = await httpClient.GetAsync(url, ct);
        if (resp.IsSuccessStatusCode)
        {
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > 0)
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(localPath)!); await File.WriteAllBytesAsync(localPath, bytes, ct); } catch { }
                return Results.File(bytes, "image/png");
            }
        }
        else
        {
            Console.WriteLine($"[rank-star] {starIndex} {url} → {(int)resp.StatusCode}");
        }
    }
    catch (Exception ex) { Console.WriteLine($"[rank-star] {starIndex}: {ex.Message}"); }
    return Results.NotFound();
});

app.MapGet("/health", () => "Dota 2 Wrapped API работает! 🎮");

app.Run();