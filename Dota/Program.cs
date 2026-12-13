using System.Text.RegularExpressions;
using Dota.Services;

var builder = WebApplication.CreateBuilder(args);

var httpClient = new HttpClient(new HttpClientHandler
{
    AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
    ServerCertificateCustomValidationCallback = (_, _, _, _) => true
})
{ Timeout = TimeSpan.FromSeconds(20) };

builder.Services.AddHttpClient<OpenDotaService>(c =>
{
    c.BaseAddress = new Uri("https://api.opendota.com/api/");
    c.DefaultRequestHeaders.Add("User-Agent", "DotaWrapped/1.0");
    c.Timeout = TimeSpan.FromSeconds(180);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
});

builder.Services.AddHttpClient<HeroCacheService>(c =>
{
    c.BaseAddress = new Uri("https://api.opendota.com/api/");
    c.DefaultRequestHeaders.Add("User-Agent", "DotaWrapped/1.0");
    c.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

var app = builder.Build();

app.UseCors();
app.UseStaticFiles();
app.MapGet("/", () => Results.Redirect("/index.html"));

app.MapGet("/api/v1/wrapped/{steamId}", async (string steamId, int? year, OpenDotaService svc) =>
{
    var y = year ?? DateTime.Now.Year;
    try { return Results.Ok(await svc.GetPlayerStatsAsync(steamId, y)); }
    catch (PlayerNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (TaskCanceledException) { return Results.Problem(detail: "OpenDota не успел ответить. Попробуй ещё раз.", statusCode: 504); }
    catch (HttpRequestException ex) { return Results.Problem(detail: $"OpenDota недоступен: {ex.Message}", statusCode: 502); }
});

app.MapGet("/api/v1/trends/{steamId64}", async (string steamId64, int? limit, OpenDotaService svc) =>
{
    try { var acc = SteamIdConverter.ToAccountId(steamId64); var lim = limit is 100 ? 100 : 25; return Results.Ok(await svc.GetTrendsAsync(acc, lim)); }
    catch (Exception ex) { return Results.Problem(detail: ex.Message, statusCode: 500); }
});

// Резолв vanity-ссылки (/id/ник или /profiles/ник) → SteamID64 через steamcommunity (бэк с VPN)
app.MapGet("/api/v1/resolve", async (string input, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(input)) return Results.BadRequest(new { error = "Пустой ввод" });
    var m = Regex.Match(input, @"(?:/id/|/profiles/)([A-Za-z0-9_]+)");
    if (!m.Success) return Results.BadRequest(new { error = "Не распознана ссылка профиля" });
    var vanity = m.Groups[1].Value;
    if (long.TryParse(vanity, out var num) && vanity.Length == 17)
        return Results.Ok(new { steamId64 = vanity });
    try
    {
        var html = await httpClient.GetStringAsync($"https://steamcommunity.com/id/{vanity}/", ct);
        var mm = Regex.Match(html, @"steamcommunity\.com/profiles/(\d{17})");
        if (mm.Success) return Results.Ok(new { steamId64 = mm.Groups[1].Value });
    }
    catch (Exception ex) { Console.WriteLine($"[resolve] {ex.Message}"); }
    return Results.NotFound(new { error = "Не удалось определить SteamID64 по нику. Узнайте его на steamid.xyz" });
});

app.MapGet("/api/v1/hero-image/{heroId:int}", async (int heroId, HeroCacheService cache, IWebHostEnvironment env, CancellationToken ct) =>
{
    var localPath = Path.Combine(env.WebRootPath, "heroes", $"{heroId}.png");
    if (File.Exists(localPath)) return Results.File(await File.ReadAllBytesAsync(localPath, ct), "image/png");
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
    }
    catch (Exception ex) { Console.WriteLine($"[hero-image] {heroId}: {ex.Message}"); }
    return Results.NotFound();
});

app.MapGet("/api/v1/rank-image/{rankIndex:int}", async (int rankIndex, IWebHostEnvironment env, CancellationToken ct) =>
{
    if (rankIndex < 1 || rankIndex > 8) return Results.NotFound();
    var localPath = Path.Combine(env.WebRootPath, "ranks", $"medal_{rankIndex}.png");
    if (File.Exists(localPath)) return Results.File(await File.ReadAllBytesAsync(localPath, ct), "image/png");
    var url = $"https://cdn.stratz.com/images/dota2/seasonal_rank/medal_{rankIndex}.png";
    try
    {
        using var resp = await httpClient.GetAsync(url, ct);
        if (resp.IsSuccessStatusCode)
        {
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > 0) { try { Directory.CreateDirectory(Path.GetDirectoryName(localPath)!); await File.WriteAllBytesAsync(localPath, bytes, ct); } catch { } return Results.File(bytes, "image/png"); }
        }
    }
    catch (Exception ex) { Console.WriteLine($"[rank-image] {rankIndex}: {ex.Message}"); }
    return Results.NotFound();
});

app.MapGet("/api/v1/rank-star/{starIndex:int}", async (int starIndex, IWebHostEnvironment env, CancellationToken ct) =>
{
    if (starIndex < 1 || starIndex > 5) return Results.NotFound();
    var localPath = Path.Combine(env.WebRootPath, "ranks", $"star_{starIndex}.png");
    if (File.Exists(localPath)) return Results.File(await File.ReadAllBytesAsync(localPath, ct), "image/png");
    var url = $"https://cdn.stratz.com/images/dota2/seasonal_rank/star_{starIndex}.png";
    try
    {
        using var resp = await httpClient.GetAsync(url, ct);
        if (resp.IsSuccessStatusCode)
        {
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > 0) { try { Directory.CreateDirectory(Path.GetDirectoryName(localPath)!); await File.WriteAllBytesAsync(localPath, bytes, ct); } catch { } return Results.File(bytes, "image/png"); }
        }
    }
    catch (Exception ex) { Console.WriteLine($"[rank-star] {starIndex}: {ex.Message}"); }
    return Results.NotFound();
});

app.MapGet("/health", () => "Dota 2 Wrapped API работает! 🎮");

app.Run();