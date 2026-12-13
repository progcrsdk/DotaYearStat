using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dota.Models;

namespace Dota.Services;

public class OpenDotaService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<OpenDotaService> _logger;
    private readonly HeroCacheService _heroCache;

    private static Dictionary<int, HeroInfo>? _heroMap;
    private static readonly SemaphoreSlim HeroLock = new(1, 1);

    private static readonly Dictionary<int, string> RoleNames = new()
    {
        [1] = "Safe Lane",
        [2] = "Mid Lane",
        [3] = "Off Lane",
        [4] = "Soft Support",
        [5] = "Hard Support"
    };
    private static long GetLong(JsonElement e, string p) =>
    e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

    private const string Project =
        "hero_id,duration,kills,deaths,assists,player_slot,radiant_win,start_time";

    public OpenDotaService(HttpClient httpClient, ILogger<OpenDotaService> logger, HeroCacheService heroCache)
    {
        _httpClient = httpClient;
        _logger = logger;
        _heroCache = heroCache;
    }

    private async Task LoadTopPeers(PlayerStatsDto r, long accountId, int days)
    {
        var peersResp = await GetJson($"players/{accountId}/peers?date={days}");
        if (!peersResp.HasValue || peersResp.Value.ValueKind != JsonValueKind.Array) return;

        // Берём топ-5 по количеству совместных игр
        var topPeers = peersResp.Value.EnumerateArray()
            .OrderByDescending(p => GetInt(p, "with_games"))
            .Take(5)
            .ToList();

        // Параллельно тянем инфу о каждом игроке
        var tasks = topPeers.Select(async p =>
        {
            var peerId = GetLong(p, "account_id");
            var games = GetInt(p, "with_games");
            var wins = GetInt(p, "with_win");

            string name = "Unknown";
            string? avatar = null;
            try
            {
                var infoResp = await _httpClient.GetAsync($"players/{peerId}");
                if (infoResp.IsSuccessStatusCode)
                {
                    var info = await infoResp.Content.ReadFromJsonAsync<JsonElement>();
                    if (info.TryGetProperty("profile", out var prof))
                    {
                        if (prof.TryGetProperty("personaname", out var n)) name = n.GetString() ?? "Unknown";
                        if (prof.TryGetProperty("avatarfull", out var a)) avatar = a.GetString();
                    }
                }
            }
            catch { /* не критично */ }

            return new PeerStatsDto
            {
                AccountId = peerId,
                PersonaName = name,
                AvatarUrl = avatar,
                Games = games,
                Wins = wins,
                Winrate = games > 0 ? Math.Round((double)wins / games * 100, 1) : 0
            };
        });

        r.TopPeers = (await Task.WhenAll(tasks)).ToList();
    }

    public async Task<PlayerStatsDto> GetPlayerStatsAsync(string steamId64, int year)
    {
        var accountId = SteamIdConverter.ToAccountId(steamId64);
        var r = new PlayerStatsDto { SteamId = steamId64, Year = year };

        var playerResp = await _httpClient.GetAsync($"players/{accountId}");
        if (playerResp.StatusCode == HttpStatusCode.NotFound)
            throw new PlayerNotFoundException($"Игрок {steamId64} не найден в OpenDota.");
        playerResp.EnsureSuccessStatusCode();
        var info = await playerResp.Content.ReadFromJsonAsync<JsonElement>();
        if (info.TryGetProperty("profile", out var prof))
        {
            if (prof.TryGetProperty("personaname", out var n)) r.PersonaName = n.GetString() ?? "Unknown";
            if (prof.TryGetProperty("avatarfull", out var a)) r.AvatarUrl = a.GetString();
        }
        if (info.TryGetProperty("rank_tier", out var rt) && rt.ValueKind == JsonValueKind.Number)
            r.RankTier = rt.GetInt32();
        MapRank(r);
        if (string.IsNullOrEmpty(r.PersonaName)) r.PersonaName = "Unknown";

        var days = Math.Max(1, (int)(DateTime.UtcNow.Date - new DateTime(year, 1, 1).Date).TotalDays + 1);

        var wl = await GetJson($"players/{accountId}/wl?date={days}");
        if (wl.HasValue)
        {
            r.Wins = GetInt(wl.Value, "win");
            r.Losses = GetInt(wl.Value, "lose");
            r.TotalMatches = r.Wins + r.Losses;
            if (r.TotalMatches > 0) r.Winrate = (double)r.Wins / r.TotalMatches * 100;
        }
        if (r.TotalMatches == 0) return r;

        var totals = await GetJson($"players/{accountId}/totals?date={days}");
        if (totals.HasValue)
        {
            double k = 0, d = 0, a = 0, gpm = 0, xpm = 0, lh = 0, hd = 0, td = 0;
            foreach (var it in totals.Value.EnumerateArray())
            {
                var cnt = GetDouble(it, "n"); if (cnt <= 0) continue;
                var sum = GetDouble(it, "sum");
                switch (GetString(it, "field"))
                {
                    case "kills": k = sum / cnt; break;
                    case "deaths": d = sum / cnt; break;
                    case "assists": a = sum / cnt; break;
                    case "gold_per_min": gpm = sum / cnt; break;
                    case "xp_per_min": xpm = sum / cnt; break;
                    case "last_hits": lh = sum / cnt; break;
                    case "hero_damage": hd = sum / cnt; break;
                    case "tower_damage": td = sum / cnt; break;
                }
            }
            r.AvgKills = Math.Round(k, 2); r.AvgDeaths = Math.Round(d, 2); r.AvgAssists = Math.Round(a, 2);
            r.AvgKda = Math.Round(d > 0 ? (k + a) / d : k + a, 2);
            r.AvgGpm = Math.Round(gpm, 1); r.AvgXpm = Math.Round(xpm, 1);
            r.AvgLastHits = Math.Round(lh, 1); r.AvgHeroDamage = Math.Round(hd, 0); r.AvgTowerDamage = Math.Round(td, 0);
        }

        var heroes = await GetJson($"players/{accountId}/heroes?date={days}");
        if (heroes.HasValue)
        {
            var map = await GetHeroMap();
            var played = heroes.Value.EnumerateArray().Where(h => GetInt(h, "games") > 0).ToList();
            r.UniqueHeroes = played.Count;
            r.TopHeroes = played
                .OrderByDescending(h => GetInt(h, "games"))
                .Take(5)
                .Select(h =>
                {
                    var id = GetInt(h, "hero_id");
                    var games = GetInt(h, "games");
                    var wins = GetInt(h, "win");
                    var meta = map.GetValueOrDefault(id, new HeroInfo { Name = "Unknown", ImgPath = "", PrimaryAttr = "all" });
                    return new HeroStatsDto
                    {
                        HeroId = id,
                        HeroName = meta.Name,
                        HeroImage = $"/api/v1/hero-image/{id}",
                        PrimaryAttr = meta.PrimaryAttr,
                        Games = games,
                        Wins = wins,
                        Winrate = Math.Round((double)wins / games * 100, 1)
                    };
                }).ToList();
        }

        var counts = await GetJson($"players/{accountId}/counts?date={days}");
        if (counts.HasValue && counts.Value.TryGetProperty("lane_role", out var lr) && lr.ValueKind == JsonValueKind.Object)
        {
            int bestRole = 0, bestGames = 0, totalRoleGames = 0;
            var shares = new List<RoleShareDto>();
            foreach (var prop in lr.EnumerateObject())
            {
                if (!int.TryParse(prop.Name, out var role) || role < 1 || role > 5) continue;
                var games = prop.Value.TryGetProperty("games", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetInt32() : 0;
                totalRoleGames += games;
                shares.Add(new RoleShareDto { Role = RoleNames[role], Games = games });
                if (games > bestGames) { bestRole = role; bestGames = games; }
            }
            r.FavoriteRole = RoleNames.GetValueOrDefault(bestRole);
            foreach (var s in shares) s.Share = totalRoleGames > 0 ? Math.Round((double)s.Games / totalRoleGames * 100, 1) : 0;
            r.RoleShares = shares.OrderByDescending(s => s.Games).ToList();
        }

        r.LongestWin = await LongestMatch(accountId, days, 1);
        r.LongestLoss = await LongestMatch(accountId, days, 0);

        if (r.AvgKda == 0 && r.TopHeroes.Count == 0)
            await FallbackFromMatches(r, accountId, days);

        r.Activity = await GetActivity(accountId, days, year);
        r.Achievements = BuildAchievements(r);

        // All-time топ героев (тот же endpoint, но БЕЗ date)
        var allTimeHeroes = await GetJson($"players/{accountId}/heroes");
        if (allTimeHeroes.HasValue)
        {
            var map = await GetHeroMap();
            r.AllTimeTopHeroes = allTimeHeroes.Value.EnumerateArray()
                .Where(h => GetInt(h, "games") > 0)
                .OrderByDescending(h => GetInt(h, "games"))
                .Take(5)
                .Select(h =>
                {
                    var id = GetInt(h, "hero_id");
                    var games = GetInt(h, "games");
                    var wins = GetInt(h, "win");
                    var meta = map.GetValueOrDefault(id, new HeroInfo { Name = "Unknown", ImgPath = "", PrimaryAttr = "all" });
                    return new HeroStatsDto
                    {
                        HeroId = id,
                        HeroName = meta.Name,
                        HeroImage = $"/api/v1/hero-image/{id}",
                        PrimaryAttr = meta.PrimaryAttr,
                        Games = games,
                        Wins = wins,
                        Winrate = Math.Round((double)wins / games * 100, 1)
                    };
                }).ToList();
        }

        // Топ союзники
        await LoadTopPeers(r, accountId, days);

        return r;
    }

    private void MapRank(PlayerStatsDto r)
    {
        if (r.RankTier is not int t || t <= 0)
        {
            r.RankName = "Unranked";
            r.RankIndex = 0;
            r.RankStars = 0;
            r.IsImmortal = false;
            return;
        }
        var (name, idx) = t switch
        {
            <= 10 => ("Herald", 1),
            <= 20 => ("Guardian", 2),
            <= 30 => ("Crusader", 3),
            <= 40 => ("Archon", 4),
            <= 50 => ("Legend", 5),
            <= 60 => ("Ancient", 6),
            <= 70 => ("Divine", 7),
            _ => ("Immortal", 8),
        };
        r.RankName = name;
        r.RankIndex = idx;
        r.IsImmortal = t >= 71;
        r.RankDivision = r.IsImmortal ? 0 : ((t - 1) % 10) / 2 + 1;
        r.RankStars = r.IsImmortal ? 0 : ((t - 1) % 10) / 2 + 1;
    }

    private List<AchievementDto> BuildAchievements(PlayerStatsDto r)
    {
        var list = new List<AchievementDto>();
        void Add(string icon, string title, string desc, string color) =>
            list.Add(new AchievementDto { Icon = icon, Title = title, Description = desc, Color = color });

        if (r.AvgAssists >= 8) Add("🧠", "Душа команды", $"В среднем {r.AvgAssists} ассистов за игру — ты держишь тиммейтов на плаву.", "#38bdf8");
        if (r.AvgKills >= 10) Add("⚔️", "Палач", $"{r.AvgKills} убийств в среднем — ты живёшь ради фрагов.", "#ef4444");
        if (r.AvgDeaths > 0 && r.AvgDeaths <= 5) Add("🛡️", "Скала", $"Всего {r.AvgDeaths} смертей за игру — тебя почти не убить.", "#22c55e");
        if (r.LongestWin is long lw && lw >= 2700) Add("🏃", "Марафонец", $"Твоя самая долгая победа — {lw / 60} минут чистого напряжения.", "#f59e0b");
        if (r.UniqueHeroes >= 15) Add("🌈", "Мастер на все руки", $"Ты освоил {r.UniqueHeroes} разных героев за год.", "#a855f7");
        if (r.TopHeroes.Count > 0 && r.TotalMatches > 0 && (double)r.TopHeroes[0].Games / r.TotalMatches >= 0.25)
            Add("👑", "Верный одному", $"{r.TopHeroes[0].HeroName} — твой главный герой ({r.TopHeroes[0].Games} игр).", "#eab308");
        if (r.AvgGpm >= 500) Add("💰", "Магнат", $"{r.AvgGpm} золота/мин — ты фармишь как машина.", "#10b981");
        if (r.AvgTowerDamage >= 3000) Add("🏰", "Осадный мастер", $"{r.AvgTowerDamage:N0} урона по башням за игру.", "#f97316");
        if (r.Winrate >= 60) Add("🔥", "Победная волна", $"Винрейт {r.Winrate:F1}% — ты в этом году тащил.", "#ec4899");
        if (r.TotalMatches >= 300) Add("🎯", "Затворник", $"{r.TotalMatches} матчей за год — ты почти не вылезал из Доты.", "#6366f1");

        if (list.Count == 0) Add("🌱", "Начинающий герой", "Хорошее начало года — впереди ещё много свершений!", "#94a3b8");
        return list;
    }

    private async Task<List<ActivityDayDto>> GetActivity(long accountId, int days, int year)
    {
        var arr = await GetJson($"players/{accountId}/matches?date={days}&project=start_time");
        var byDate = new Dictionary<string, int>();
        if (arr.HasValue && arr.Value.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in arr.Value.EnumerateArray())
            {
                if (!m.TryGetProperty("start_time", out var st) || st.ValueKind != JsonValueKind.Number) continue;
                var d = DateTimeOffset.FromUnixTimeSeconds(st.GetInt64()).UtcDateTime.Date;
                if (d.Year != year) continue;
                var key = d.ToString("yyyy-MM-dd");
                byDate[key] = byDate.GetValueOrDefault(key) + 1;
            }
        }
        var result = new List<ActivityDayDto>();
        var today = DateTime.UtcNow.Date;
        for (var d = new DateTime(year, 1, 1); d <= today; d = d.AddDays(1))
            result.Add(new ActivityDayDto { Date = d.ToString("yyyy-MM-dd"), Count = byDate.GetValueOrDefault(d.ToString("yyyy-MM-dd")) });
        return result;
    }

    private async Task FallbackFromMatches(PlayerStatsDto r, long accountId, int days)
    {
        var arr = await GetJson($"players/{accountId}/matches?date={days}&project={Project}");
        if (!arr.HasValue || arr.Value.ValueKind != JsonValueKind.Array) return;
        double k = 0, d = 0, a = 0; int n = 0;
        var heroGroups = new Dictionary<int, HeroAgg>();
        foreach (var m in arr.Value.EnumerateArray())
        {
            k += GetInt(m, "kills"); d += GetInt(m, "deaths"); a += GetInt(m, "assists"); n++;
            var hid = GetInt(m, "hero_id");
            var won = (GetInt(m, "player_slot") < 128) == GetBool(m, "radiant_win");
            if (!heroGroups.TryGetValue(hid, out var cur)) { cur = new HeroAgg(); heroGroups[hid] = cur; }
            cur.Games++; if (won) cur.Wins++;
        }
        if (n == 0) return;
        r.UniqueHeroes = heroGroups.Count;
        r.AvgKills = Math.Round(k / n, 2); r.AvgDeaths = Math.Round(d / n, 2); r.AvgAssists = Math.Round(a / n, 2);
        r.AvgKda = Math.Round(d / n > 0 ? (k / n + a / n) / (d / n) : k / n + a / n, 2);
        var map = await GetHeroMap();
        r.TopHeroes = heroGroups.OrderByDescending(x => x.Value.Games).Take(5).Select(x =>
        {
            var meta = map.GetValueOrDefault(x.Key, new HeroInfo { Name = "Unknown", ImgPath = "", PrimaryAttr = "all" });
            return new HeroStatsDto
            {
                HeroId = x.Key,
                HeroName = meta.Name,
                HeroImage = $"/api/v1/hero-image/{x.Key}",
                PrimaryAttr = meta.PrimaryAttr,
                Games = x.Value.Games,
                Wins = x.Value.Wins,
                Winrate = Math.Round((double)x.Value.Wins / x.Value.Games * 100, 1)
            };
        }).ToList();
    }

    private async Task<long?> LongestMatch(long accountId, int days, int win)
    {
        var arr = await GetJson($"players/{accountId}/matches?date={days}&win={win}&sort=duration&limit=1&project=duration");
        if (arr.HasValue && arr.Value.ValueKind == JsonValueKind.Array)
            foreach (var m in arr.Value.EnumerateArray())
                if (m.TryGetProperty("duration", out var dur) && dur.ValueKind == JsonValueKind.Number)
                    return dur.GetInt64();
        return null;
    }

    private async Task<Dictionary<int, HeroInfo>> GetHeroMap()
    {
        if (_heroMap != null) return _heroMap;
        await HeroLock.WaitAsync();
        try
        {
            if (_heroMap != null) return _heroMap;
            var resp = await _httpClient.GetAsync("heroStats");
            var list = resp.IsSuccessStatusCode
                ? await resp.Content.ReadFromJsonAsync<List<JsonElement>>() ?? new() : new List<JsonElement>();
            _heroMap = list
                .Where(h => h.TryGetProperty("id", out _) && h.TryGetProperty("localized_name", out _))
                .ToDictionary(
                    h => h.GetProperty("id").GetInt32(),
                    h => new HeroInfo
                    {
                        Name = h.GetProperty("localized_name").GetString() ?? "Unknown",
                        PrimaryAttr = h.TryGetProperty("primary_attr", out var pa) ? pa.GetString() ?? "all" : "all",
                        ImgPath = h.TryGetProperty("img", out var img) ? img.GetString() ?? "" : ""
                    });
        }
        finally { HeroLock.Release(); }
        return _heroMap;
    }

    private async Task<JsonElement?> GetJson(string path)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                var resp = await _httpClient.GetAsync(path);
                if (resp.IsSuccessStatusCode) return await resp.Content.ReadFromJsonAsync<JsonElement>();
                if ((int)resp.StatusCode == 429) await Task.Delay(1500 * attempt);
                else if (attempt < 3) await Task.Delay(800);
                else return null;
            }
            catch { if (attempt == 3) return null; await Task.Delay(800); }
        }
        return null;
    }

    private static int GetInt(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    private static double GetDouble(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static bool GetBool(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;
    private static string GetString(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private sealed class HeroAgg { public int Games; public int Wins; }
}