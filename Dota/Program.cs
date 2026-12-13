using System.Text.RegularExpressions;
using Dota.Services;

var builder = WebApplication.CreateBuilder(args);

var httpClient = new HttpClient(new HttpClientHandler
{
    AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
    ServerCertificateCustomValidationCallback = (_, _, _, _) => true
})
{ Timeout = TimeSpan.FromSeconds(25) };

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

app.UseDefaultFiles();
app.UseStaticFiles();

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
    try
    {
        var acc = SteamIdConverter.ToAccountId(steamId64);
        var lim = limit is 100 ? 100 : 25;
        return Results.Ok(await svc.GetTrendsAsync(acc, lim));
    }
    catch (Exception ex) { return Results.Problem(detail: ex.Message, statusCode: 500); }
});

// Резолв vanity-ссылки / ник → SteamID64 через steamid.xyz
app.MapGet("/api/v1/resolve", async (string input, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(input))
        return Results.BadRequest(new { error = "Пустой ввод" });

    // 1) Если уже SteamID64 (17 цифр, начинается с 7656) — возвращаем как есть
    var mNum = Regex.Match(input, @"(7656\d{13})");
    if (mNum.Success)
        return Results.Ok(new { steamId64 = mNum.Groups[1].Value });

    // 2) Иначе ищем vanity-ник в ссылке
    var mVanity = Regex.Match(input, @"(?:/id/|/profiles/)([A-Za-z0-9_.]{2,})");
    if (!mVanity.Success)
        return Results.BadRequest(new { error = "Не распознана ссылка. Формат: /id/ник или /profiles/76561198..." });

    Console.WriteLine($"[resolve] Пытаемся резолвить: {mVanity.Groups[1].Value}");

    // 3) Пробуем steamid.xyz
    try
    {
        var url = $"https://steamid.xyz/{Uri.EscapeDataString(input)}";
        Console.WriteLine($"[resolve] Запрос к: {url}");

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        req.Headers.Add("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        req.Headers.Add("Accept-Language", "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7");

        using var resp = await httpClient.SendAsync(req, ct);
        Console.WriteLine($"[resolve] Ответ: {(int)resp.StatusCode} {resp.StatusCode}");

        if (resp.IsSuccessStatusCode)
        {
            var html = await resp.Content.ReadAsStringAsync(ct);
            Console.WriteLine($"[resolve] Получено HTML: {html.Length} символов");

            // Ищем SteamID64 в разных местах HTML
            // Вариант 1: в meta description
            var mMeta = Regex.Match(html, @"content=""[^""]*7656\d{13}[^""]*""");
            if (mMeta.Success)
            {
                var mSidMeta = Regex.Match(mMeta.Value, @"7656\d{13}");
                if (mSidMeta.Success)
                {
                    Console.WriteLine($"[resolve] Найдено в meta: {mSidMeta.Value}");
                    return Results.Ok(new { steamId64 = mSidMeta.Value });
                }
            }

            // Вариант 2: в title
            var mTitle = Regex.Match(html, @"<title>[^<]*7656\d{13}[^<]*</title>");
            if (mTitle.Success)
            {
                var mSidTitle = Regex.Match(mTitle.Value, @"7656\d{13}");
                if (mSidTitle.Success)
                {
                    Console.WriteLine($"[resolve] Найдено в title: {mSidTitle.Value}");
                    return Results.Ok(new { steamId64 = mSidTitle.Value });
                }
            }

            // Вариант 3: просто ищем первое вхождение 7656XXXXXXXXXXXXXXX
            var mSid = Regex.Match(html, @"7656\d{13}");
            if (mSid.Success)
            {
                Console.WriteLine($"[resolve] Найдено в HTML: {mSid.Value}");
                return Results.Ok(new { steamId64 = mSid.Value });
            }

            Console.WriteLine($"[resolve] SteamID64 не найден в HTML");
            return Results.NotFound(new { error = "Ник не найден на steamid.xyz. Проверьте правильность написания." });
        }
        else
        {
            Console.WriteLine($"[resolve] steamid.xyz вернул ошибку: {(int)resp.StatusCode}");
            return Results.Problem(detail: $"steamid.xyz вернул {(int)resp.StatusCode}. Попробуйте напрямую steamid.xyz", statusCode: 502);
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[resolve] Ошибка при запросе к steamid.xyz: {ex.Message}");
        Console.WriteLine($"[resolve] Stack: {ex.StackTrace}");
        return Results.Problem(detail: $"Не удалось связаться с steamid.xyz: {ex.Message}. Узнайте ID на https://steamid.xyz", statusCode: 502);
    }
});

app.MapGet("/api/v1/hero-image/{heroId:int}", async (int heroId, HeroCacheService cache, IWebHostEnvironment env, CancellationToken ct) =>
{
    var localPath = Path.Combine(env.WebRootPath, "heroes", $"{heroId}.png");
    if (File.Exists(localPath))
        return Results.File(await File.ReadAllBytesAsync(localPath, ct), "image/png");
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
            if (bytes.Length > 0)
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(localPath)!); await File.WriteAllBytesAsync(localPath, bytes, ct); } catch { }
                return Results.File(bytes, "image/png");
            }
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
            if (bytes.Length > 0)
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(localPath)!); await File.WriteAllBytesAsync(localPath, bytes, ct); } catch { }
                return Results.File(bytes, "image/png");
            }
        }
    }
    catch (Exception ex) { Console.WriteLine($"[rank-star] {starIndex}: {ex.Message}"); }
    return Results.NotFound();
});

app.MapGet("/health", () => "Dota 2 Wrapped API работает! 🎮");

app.Run();