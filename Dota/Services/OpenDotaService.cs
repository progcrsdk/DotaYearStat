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
    { [1] = "Safe Lane", [2] = "Mid Lane", [3] = "Off Lane", [4] = "Soft Support", [5] = "Hard Support" };

    private static readonly Dictionary<int, string> LaneNames4 = new()
    { [1] = "Safe Lane", [2] = "Mid Lane", [3] = "Off Lane", [4] = "Support" };

    public OpenDotaService(HttpClient httpClient, ILogger<OpenDotaService> logger, HeroCacheService heroCache)
    {
        _httpClient = httpClient;
        _logger = logger;
        _heroCache = heroCache;
    }

    public async Task<PlayerStatsDto> GetPlayerStatsAsync(string steamId64, int year)
    {
        var accountId = SteamIdConverter.ToAccountId(steamId64);
        _logger.LogInformation("SteamID64 {Sid} → account_id {Acc}, год {Year}", steamId64, accountId, year);
        var r = new PlayerStatsDto { SteamId = steamId64, Year = year };

        var playerResp = await _httpClient.GetAsync($"players/{accountId}");
        if (playerResp.StatusCode == HttpStatusCode.NotFound)
            throw new PlayerPrivateException($"Профиль {steamId64} недоступен или скрыт.");
        if (!playerResp.IsSuccessStatusCode)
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

        // significant=0 — чтобы Turbo/Event/Ability Draft и др. попадали в статистику
        var wlTask = GetJson($"players/{accountId}/wl?date={days}&significant=0");
        var totalsTask = GetJson($"players/{accountId}/totals?date={days}&significant=0");
        var heroesTask = GetJson($"players/{accountId}/heroes?date={days}&significant=0");
        var allTimeTask = GetJson($"players/{accountId}/heroes?significant=0");
        var lwTask = LongestMatch(accountId, days, 1);
        var llTask = LongestMatch(accountId, days, 0);
        await Task.WhenAll(wlTask, totalsTask, heroesTask, allTimeTask, lwTask, llTask);

        var wl = wlTask.Result;
        if (wl.HasValue)
        {
            r.Wins = GetInt(wl.Value, "win");
            r.Losses = GetInt(wl.Value, "lose");
            r.TotalMatches = r.Wins + r.Losses;
            if (r.TotalMatches > 0) r.Winrate = (double)r.Wins / r.TotalMatches * 100;
        }

        if (r.TotalMatches == 0)
        {
            var noName = string.IsNullOrEmpty(r.PersonaName) || r.PersonaName == "Unknown";
            var hasMatches = await HasAnyMatchesAsync(accountId, days);
            if (noName && !hasMatches)
                throw new PlayerPrivateException($"Профиль {steamId64} скрыт или недоступен (нет публичных данных о матчах).");
            if (!hasMatches)
                throw new PlayerPrivateException($"У профиля {steamId64} нет публичных матчей за {year} год.");
        }

        r.LongestWin = lwTask.Result;
        r.LongestLoss = llTask.Result;

        var totals = totalsTask.Result;
        if (totals.HasValue)
        {
            double k = 0, d = 0, a = 0, gpm = 0, xpm = 0, lh = 0, hd = 0, td = 0;
            foreach (var it in totals.Value.EnumerateArray())
            {
                var cnt = GetDouble(it, "n");
                if (cnt <= 0) continue;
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
            r.AvgLastHits = Math.Round(lh, 1);
            r.AvgHeroDamage = Math.Round(hd, 0); r.AvgTowerDamage = Math.Round(td, 0);
        }

        var map = await GetHeroMap();

        var heroes = heroesTask.Result;
        if (heroes.HasValue)
        {
            var played = heroes.Value.EnumerateArray().Where(h => GetInt(h, "games") > 0).ToList();
            r.UniqueHeroes = played.Count;
            r.TopHeroes = played.OrderByDescending(h => GetInt(h, "games")).Take(5)
                .Select(h => BuildHeroStats(h, map)).ToList();
        }

        var allTime = allTimeTask.Result;
        if (allTime.HasValue)
            r.AllTimeTopHeroes = allTime.Value.EnumerateArray().Where(h => GetInt(h, "games") > 0)
                .OrderByDescending(h => GetInt(h, "games")).Take(5)
                .Select(h => BuildHeroStats(h, map)).ToList();

        var laneHeroesTask = GetLaneHeroesAsync(accountId, days);
        await laneHeroesTask;
        var laneHeroes = laneHeroesTask.Result;

        if (heroes.HasValue)
        {
            var playedAll = heroes.Value.EnumerateArray().Where(h => GetInt(h, "games") > 0).ToList();
            var buckets = new Dictionary<int, (int games, int wins, List<HeroMiniDto> heroes)>();
            for (int k = 1; k <= 4; k++) buckets[k] = (0, 0, new List<HeroMiniDto>());

            var accountedHeroes = new HashSet<int>();
            foreach (var lane in laneHeroes.Values)
                foreach (var hid in lane.Keys)
                    accountedHeroes.Add(hid);

            foreach (var kv in laneHeroes)
            {
                var lane = kv.Key;
                if (lane < 1 || lane > 5) continue;
                var targetLane = lane == 5 ? 4 : lane;

                foreach (var heroKv in kv.Value)
                {
                    var heroId = heroKv.Key;
                    var (g, w) = heroKv.Value;
                    var meta = map.GetValueOrDefault(heroId, new HeroInfo { Name = "Unknown", ImgPath = "" });
                    var cur = buckets[targetLane];
                    buckets[targetLane] = (cur.games + g, cur.wins + w, cur.heroes);
                    cur.heroes.Add(new HeroMiniDto
                    {
                        HeroId = heroId,
                        Name = meta.Name,
                        Icon = $"https://cdn.stratz.com/images/dota2/heroes/{GetHeroShortName(meta.ImgPath)}_icon.png",
                        Games = g
                    });
                }
            }

            foreach (var h in playedAll)
            {
                var id = GetInt(h, "hero_id");
                if (accountedHeroes.Contains(id)) continue;

                var g = GetInt(h, "games");
                var w = GetInt(h, "win");
                var meta = map.GetValueOrDefault(id, new HeroInfo { Name = "Unknown", ImgPath = "" });
                var lane = PredictLane(id, map);
                var cur = buckets[lane];
                buckets[lane] = (cur.games + g, cur.wins + w, cur.heroes);
                cur.heroes.Add(new HeroMiniDto
                {
                    HeroId = id,
                    Name = meta.Name,
                    Icon = $"https://cdn.stratz.com/images/dota2/heroes/{GetHeroShortName(meta.ImgPath)}_icon.png",
                    Games = g
                });
            }

            int totalLaneGames = buckets.Values.Sum(v => v.games);
            r.RoleShares = buckets
                .Where(kv => kv.Value.games > 0)
                .OrderByDescending(kv => kv.Value.games)
                .Select(kv =>
                {
                    var top = kv.Value.heroes.OrderByDescending(x => x.Games).Take(6).ToList();
                    return new RoleShareDto
                    {
                        Role = LaneNames4[kv.Key],
                        Games = kv.Value.games,
                        Share = totalLaneGames > 0 ? Math.Round((double)kv.Value.games / totalLaneGames * 100, 1) : 0,
                        Winrate = kv.Value.games > 0 ? Math.Round((double)kv.Value.wins / kv.Value.games * 100, 1) : 0,
                        Heroes = top
                    };
                }).ToList();

            r.FavoriteRole = r.RoleShares.FirstOrDefault()?.Role;
        }

        if (r.AvgKda == 0 && r.TopHeroes.Count == 0)
            await FallbackFromMatches(r, accountId, days);

        r.Activity = await GetActivity(accountId, days, year);
        r.Achievements = BuildAchievements(r);
        await LoadTopPeers(r, accountId, days);

        return r;
    }

    public async Task<TrendDto> GetTrendsAsync(long accountId, int limit)
    {
        var fetchLimit = 500;
        var arr = await GetJson($"players/{accountId}/matches?limit={fetchLimit}&significant=0");
        var result = new TrendDto { Limit = limit };
        if (!arr.HasValue || arr.Value.ValueKind != JsonValueKind.Array) return result;

        var map = await GetHeroMap();
        var heroAgg = new Dictionary<int, (int games, int wins)>();
        var roleAgg = new Dictionary<int, (int games, int wins)>();
        int[] laneCount = new int[5];
        int totalW = 0, totalL = 0, partyW = 0, partyT = 0;
        int normalW = 0, normalT = 0, turboW = 0, turboT = 0, abandons = 0;
        var matches = new List<TrendMatchDto>();

        foreach (var m in arr.Value.EnumerateArray())
        {
            var heroId = GetInt(m, "hero_id");
            var matchId = GetLong(m, "match_id");
            var slot = GetInt(m, "player_slot");
            var radiantWin = GetBool(m, "radiant_win");
            var won = (slot < 128) == radiantWin;
            var gameMode = GetInt(m, "game_mode");
            var partySize = GetInt(m, "party_size");
            if (gameMode == 0) { abandons++; continue; }

            int lane = PredictLane(heroId, map);

            matches.Add(new TrendMatchDto
            {
                MatchId = matchId,
                Won = won,
                HeroId = heroId,
                LaneRole = lane,
                PartySize = partySize,
                GameMode = gameMode,
                Kills = GetInt(m, "kills"),
                Deaths = GetInt(m, "deaths"),
                Assists = GetInt(m, "assists"),
                Duration = GetInt(m, "duration"),
                StartTime = GetLong(m, "start_time")
            });
            if (won) totalW++; else totalL++;

            if (heroId > 0)
            {
                if (!heroAgg.TryGetValue(heroId, out var h)) h = (0, 0);
                heroAgg[heroId] = (h.games + 1, h.wins + (won ? 1 : 0));
            }
            if (lane >= 1 && lane <= 4)
            {
                laneCount[lane]++;
                if (!roleAgg.TryGetValue(lane, out var rg)) rg = (0, 0);
                roleAgg[lane] = (rg.games + 1, rg.wins + (won ? 1 : 0));
            }
            if (partySize > 1) { partyT++; if (won) partyW++; }

            // Turbo = 23; всё остальное (All Pick, Event, Ability Draft и т.д.) — «Обычные»
            if (gameMode == 23) { turboT++; if (won) turboW++; }
            else { normalT++; if (won) normalW++; }
        }

        result.Winrate = totalW + totalL > 0 ? Math.Round((double)totalW / (totalW + totalL) * 100, 1) : 0;
        result.Abandons = abandons;
        result.PartyWinrate = partyT > 0 ? Math.Round((double)partyW / partyT * 100, 1) : 0;
        result.NormalWinrate = normalT > 0 ? Math.Round((double)normalW / normalT * 100, 1) : 0;
        result.NormalMatches = normalT;
        result.TurboWinrate = turboT > 0 ? Math.Round((double)turboW / turboT * 100, 1) : 0;
        result.TurboMatches = turboT;
        result.LaneSafe = laneCount[1]; result.LaneMid = laneCount[2];
        result.LaneOff = laneCount[3]; result.LaneSupport = laneCount[4];

        result.Heroes = heroAgg.OrderByDescending(x => x.Value.games).Select(x =>
        {
            var meta = map.GetValueOrDefault(x.Key, new HeroInfo { Name = "Unknown", ImgPath = "" });
            return new TrendHeroDto
            {
                HeroId = x.Key,
                HeroName = meta.Name,
                HeroIcon = $"https://cdn.stratz.com/images/dota2/heroes/{GetHeroShortName(meta.ImgPath)}_icon.png",
                Games = x.Value.games,
                Wins = x.Value.wins,
                Winrate = x.Value.games > 0 ? Math.Round((double)x.Value.wins / x.Value.games * 100, 1) : 0
            };
        }).ToList();

        result.Roles = roleAgg.OrderByDescending(x => x.Value.games).Select(x => new TrendRoleDto
        {
            Role = LaneNames4.GetValueOrDefault(x.Key, "Support"),
            Games = x.Value.games,
            Wins = x.Value.wins,
            Winrate = x.Value.games > 0 ? Math.Round((double)x.Value.wins / x.Value.games * 100, 1) : 0
        }).ToList();

        result.Matches = matches;
        return result;
    }

    private async Task<bool> HasAnyMatchesAsync(long accountId, int days)
    {
        var arr = await GetJson($"players/{accountId}/matches?date={days}&limit=1&significant=0");
        if (!arr.HasValue || arr.Value.ValueKind != JsonValueKind.Array) return false;
        return arr.Value.GetArrayLength() > 0;
    }

    private async Task<Dictionary<int, Dictionary<int, (int games, int wins)>>> GetLaneHeroesAsync(long accountId, int days)
    {
        var result = new Dictionary<int, Dictionary<int, (int games, int wins)>>();
        for (int i = 1; i <= 5; i++) result[i] = new Dictionary<int, (int, int)>();

        var resp = await GetJson($"players/{accountId}/lanes?date={days}&significant=0");
        if (!resp.HasValue || resp.Value.ValueKind != JsonValueKind.Object) return result;

        foreach (var laneProp in resp.Value.EnumerateObject())
        {
            if (!int.TryParse(laneProp.Name, out var lane) || lane < 1 || lane > 5) continue;
            if (laneProp.Value.ValueKind != JsonValueKind.Object) continue;

            foreach (var heroProp in laneProp.Value.EnumerateObject())
            {
                if (!int.TryParse(heroProp.Name, out var heroId)) continue;
                var games = GetInt(heroProp.Value, "games");
                var wins = GetInt(heroProp.Value, "win");
                if (games > 0)
                    result[lane][heroId] = (games, wins);
            }
        }
        return result;
    }

    private HeroStatsDto BuildHeroStats(JsonElement h, Dictionary<int, HeroInfo> map)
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
            ModelUrl = $"https://cdn.stratz.com/images/dota2/heroes/{GetHeroShortName(meta.ImgPath)}_modelcrop.png",
            PrimaryAttr = meta.PrimaryAttr,
            Games = games,
            Wins = wins,
            Winrate = games > 0 ? Math.Round((double)wins / games * 100, 1) : 0
        };
    }

    private int PredictLane(int heroId, Dictionary<int, HeroInfo> map)
    {
        var heroLaneOverrides = new Dictionary<int, int>
        {
            { 11, 2 }, { 39, 2 }, { 74, 2 }, { 32, 2 }, { 7, 2 }, { 25, 2 },
            { 86, 4 }, { 5, 4 }, { 14, 4 }, { 2, 3 }, { 16, 3 }, { 23, 3 },
            { 97, 3 }, { 114, 1 }, { 129, 3 }, { 137, 3 }, { 42, 1 },
        };

        if (heroLaneOverrides.TryGetValue(heroId, out var overrideLane))
            return overrideLane;

        if (!map.TryGetValue(heroId, out var meta) || meta.Roles.Count == 0) return 1;
        var roles = meta.Roles.Select(r => r.ToLowerInvariant()).ToHashSet();

        bool hasCarry = roles.Contains("carry");
        bool hasSupport = roles.Contains("support");
        bool hasNuker = roles.Contains("nuker");
        bool hasInitiator = roles.Contains("initiator");
        bool hasDurable = roles.Contains("durable");
        bool hasEscape = roles.Contains("escape");
        bool hasDisabler = roles.Contains("disabler");
        bool hasPusher = roles.Contains("pusher");

        if (hasSupport && !hasCarry) return 4;
        if (hasCarry && hasNuker && !hasDurable) return 2;
        if (hasNuker && hasEscape && !hasCarry && !hasDurable) return 2;
        if (hasCarry && !hasNuker) return 1;
        if ((hasInitiator || hasDurable) && !hasCarry) return 3;
        if (hasDisabler && !hasCarry && !hasInitiator) return 4;
        if (hasPusher) return 3;
        if (hasEscape && !hasCarry) return 2;
        return 1;
    }

    private string GetHeroShortName(string imgPath)
    {
        if (string.IsNullOrEmpty(imgPath)) return "unknown";
        return imgPath.Split('/').Last().Split('?').First().Replace(".png", "");
    }

    private void MapRank(PlayerStatsDto r)
    {
        if (r.RankTier is not int t || t < 10)
        {
            r.RankName = "Unranked"; r.RankIndex = 0; r.RankStars = 0; r.IsImmortal = false; r.RankColor = "#6b7280";
            return;
        }
        var rankIndex = Math.Min(8, t / 10);
        var star = t < 80 ? Math.Min(5, (t % 10) / 2 + 1) : 0;
        var isImmortal = t >= 80;
        var (name, color) = rankIndex switch
        {
            1 => ("Herald", "#9b2c2c"),
            2 => ("Guardian", "#2c5282"),
            3 => ("Crusader", "#276749"),
            4 => ("Archon", "#2b6cb0"),
            5 => ("Legend", "#6b46c1"),
            6 => ("Ancient", "#97266d"),
            7 => ("Divine", "#d69e2e"),
            _ => ("Immortal", "#e53e3e")
        };
        r.RankName = name; r.RankIndex = rankIndex; r.RankColor = color;
        r.IsImmortal = isImmortal; r.RankStars = star;
    }

    private List<AchievementDto> BuildAchievements(PlayerStatsDto r)
    {
        var list = new List<AchievementDto>();
        void Add(string ic, string t, string d, string c) =>
            list.Add(new AchievementDto { Icon = ic, Title = t, Description = d, Color = c });

        static string Svg(string body, string color) =>
            $"<svg viewBox=\"0 0 24 24\" width=\"34\" height=\"34\" fill=\"none\" stroke=\"{color}\" stroke-width=\"1.8\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{body}</svg>";

        if (r.AvgAssists >= 8)
            Add(Svg("<path d='M12 4a4 4 0 0 0-3.5 2.1A3.5 3.5 0 0 0 5 9.7a3.5 3.5 0 0 0 .8 5.9A3.5 3.5 0 0 0 9.5 20a3 3 0 0 0 2.5-1.3V4z'/><path d='M12 4a4 4 0 0 1 3.5 2.1A3.5 3.5 0 0 1 19 9.7a3.5 3.5 0 0 1-.8 5.9A3.5 3.5 0 0 1 14.5 20a3 3 0 0 1-2.5-1.3'/><path d='M9 9.5h.01M15 9.5h.01M9.5 13.5c.7.6 1.6.9 2.5.9s1.8-.3 2.5-.9'/>", "#38bdf8"),
                "Душа команды", $"В среднем {r.AvgAssists} ассистов за игру.", "#38bdf8");

        if (r.AvgKills >= 10)
            Add(Svg("<path d='M3 3l7 7M21 3l-7 7'/><path d='M14 14l7 7M10 14l-7 7'/><path d='M5 19l-2 2M19 19l2 2'/><path d='M12 12l2 2M12 12l-2 2'/>", "#ef4444"),
                "Палач", $"{r.AvgKills} убийств в среднем.", "#ef4444");

        if (r.AvgDeaths > 0 && r.AvgDeaths <= 5)
            Add(Svg("<path d='M12 3l7 3v5c0 4.5-3 8.5-7 10-4-1.5-7-5.5-7-10V6l7-3z'/><path d='M9 12l2.2 2.2L15 10.5'/>", "#22c55e"),
                "Скала", $"Всего {r.AvgDeaths} смертей за игру.", "#22c55e");

        if (r.LongestWin is long lw && lw >= 2700)
            Add(Svg("<circle cx='12' cy='13' r='7'/><path d='M12 9v4l2.5 2'/><path d='M9 2h6M12 2v2'/><path d='M18.5 5.5l1.5-1.5'/>", "#f59e0b"),
                "Марафонец", $"Самая долгая победа — {lw / 60} минут.", "#f59e0b");

        // Тематическая: Aghanim's Scepter
        if (r.UniqueHeroes >= 15)
            Add(Svg("<path d='M12 2l2.5 4.5L18 8l-4 4 1 6-3-2-3 2 1-6-4-4 3.5-1.5L12 2z'/><path d='M12 14v8'/><circle cx='12' cy='9' r='1'/>", "#a855f7"),
                "Мастер на все руки", $"Освоено {r.UniqueHeroes} героев за год.", "#a855f7");

        if (r.TopHeroes.Count > 0 && r.TotalMatches > 0 && (double)r.TopHeroes[0].Games / r.TotalMatches >= 0.25)
            Add(Svg("<path d='M3 8l4.5 4L12 5l4.5 7L21 8l-1.5 10h-15L3 8z'/><path d='M6 21h12'/><circle cx='12' cy='14' r='1'/>", "#eab308"),
                "Верный одному", $"{r.TopHeroes[0].HeroName} — главный герой ({r.TopHeroes[0].Games} игр).", "#eab308");

        // Тематическая: Ring of Health / золото
        if (r.AvgGpm >= 500)
            Add(Svg("<circle cx='12' cy='12' r='8'/><path d='M9 10c1-1.5 2-2 3-2s2 .5 3 2'/><path d='M12 7v10'/><path d='M9 14h6'/>", "#10b981"),
                "Магнат", $"{r.AvgGpm} золота/мин.", "#10b981");

        if (r.AvgTowerDamage >= 3000)
            Add(Svg("<path d='M5 21V9l-2-2V4h4v2h2V4h2v2h2V4h4v3l-2 2v12'/><path d='M9 21v-5h6v5'/><path d='M5 14h14'/>", "#f97316"),
                "Осадный мастер", $"{r.AvgTowerDamage:N0} урона по башням за игру.", "#f97316");

        if (r.Winrate >= 60)
            Add(Svg("<path d='M12 2c1 4 5 5 5 10a5 5 0 0 1-10 0c0-2 1-3 2-4 0 2 1 3 2 3 0-3 1-6 1-9z'/><path d='M12 22a3 3 0 0 1-3-3c0-1.5 1.5-2.5 3-4 1.5 1.5 3 2.5 3 4a3 3 0 0 1-3 3z'/>", "#ec4899"),
                "Победная волна", $"Винрейт {r.Winrate:F1}%.", "#ec4899");

        if (r.TotalMatches >= 300)
            Add(Svg("<circle cx='12' cy='12' r='9'/><circle cx='12' cy='12' r='5'/><circle cx='12' cy='12' r='1.5'/><path d='M12 2v3M12 19v3M2 12h3M19 12h3'/>", "#6366f1"),
                "Затворник", $"{r.TotalMatches} матчей за год.", "#6366f1");

        if (list.Count == 0)
            Add(Svg("<path d='M12 22V10'/><path d='M12 10c0-3 2-5 5-5 0 3-2 5-5 5z'/><path d='M12 14c0-2-2-4-5-4 0 2 2 4 5 4z'/>", "#94a3b8"),
                "Начинающий герой", "Хорошее начало года!", "#94a3b8");

        return list;
    }

    private async Task<List<ActivityDayDto>> GetActivity(long accountId, int days, int year)
    {
        var arr = await GetJson($"players/{accountId}/matches?date={days}&project=start_time&significant=0");
        var byDate = new Dictionary<string, int>();
        if (arr.HasValue && arr.Value.ValueKind == JsonValueKind.Array)
            foreach (var m in arr.Value.EnumerateArray())
            {
                if (!m.TryGetProperty("start_time", out var st) || st.ValueKind != JsonValueKind.Number) continue;
                var d = DateTimeOffset.FromUnixTimeSeconds(st.GetInt64()).UtcDateTime.Date;
                if (d.Year != year) continue;
                var key = d.ToString("yyyy-MM-dd");
                byDate[key] = byDate.GetValueOrDefault(key) + 1;
            }
        var res = new List<ActivityDayDto>();
        var today = DateTime.UtcNow.Date;
        for (var d = new DateTime(year, 1, 1); d <= today; d = d.AddDays(1))
            res.Add(new ActivityDayDto { Date = d.ToString("yyyy-MM-dd"), Count = byDate.GetValueOrDefault(d.ToString("yyyy-MM-dd")) });
        return res;
    }

    private async Task LoadTopPeers(PlayerStatsDto r, long accountId, int days)
    {
        var peersResp = await GetJson($"players/{accountId}/peers?date={days}");
        if (!peersResp.HasValue || peersResp.Value.ValueKind != JsonValueKind.Array) return;
        var topPeers = peersResp.Value.EnumerateArray()
            .OrderByDescending(p => GetInt(p, "with_games")).Take(5).ToList();
        var tasks = topPeers.Select(async p =>
        {
            var peerId = GetLong(p, "account_id");
            var games = GetInt(p, "with_games");
            var wins = GetInt(p, "with_win");
            string name = "Unknown"; string? avatar = null;
            try
            {
                var ir = await _httpClient.GetAsync($"players/{peerId}");
                if (ir.IsSuccessStatusCode)
                {
                    var i = await ir.Content.ReadFromJsonAsync<JsonElement>();
                    if (i.TryGetProperty("profile", out var pr))
                    {
                        if (pr.TryGetProperty("personaname", out var n)) name = n.GetString() ?? "Unknown";
                        if (pr.TryGetProperty("avatarfull", out var a)) avatar = a.GetString();
                    }
                }
            }
            catch { }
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

    private async Task FallbackFromMatches(PlayerStatsDto r, long accountId, int days)
    {
        var arr = await GetJson($"players/{accountId}/matches?date={days}&project=hero_id,player_slot,radiant_win,kills,deaths,assists&significant=0");
        if (!arr.HasValue || arr.Value.ValueKind != JsonValueKind.Array) return;
        double k = 0, d = 0, a = 0; int n = 0;
        var hg = new Dictionary<int, (int g, int w)>();
        foreach (var m in arr.Value.EnumerateArray())
        {
            k += GetInt(m, "kills"); d += GetInt(m, "deaths"); a += GetInt(m, "assists"); n++;
            var hid = GetInt(m, "hero_id");
            var won = (GetInt(m, "player_slot") < 128) == GetBool(m, "radiant_win");
            if (!hg.TryGetValue(hid, out var cur)) cur = (0, 0);
            hg[hid] = (cur.g + 1, cur.w + (won ? 1 : 0));
        }
        if (n == 0) return;
        r.UniqueHeroes = hg.Count;
        r.AvgKills = Math.Round(k / n, 2); r.AvgDeaths = Math.Round(d / n, 2); r.AvgAssists = Math.Round(a / n, 2);
        r.AvgKda = Math.Round(d / n > 0 ? (k / n + a / n) / (d / n) : k / n + a / n, 2);
        var map = await GetHeroMap();
        r.TopHeroes = hg.OrderByDescending(x => x.Value.g).Take(5).Select(x =>
        {
            var meta = map.GetValueOrDefault(x.Key, new HeroInfo { Name = "Unknown", ImgPath = "", PrimaryAttr = "all" });
            return new HeroStatsDto
            {
                HeroId = x.Key,
                HeroName = meta.Name,
                HeroImage = $"/api/v1/hero-image/{x.Key}",
                PrimaryAttr = meta.PrimaryAttr,
                Games = x.Value.g,
                Wins = x.Value.w,
                Winrate = Math.Round((double)x.Value.w / x.Value.g * 100, 1)
            };
        }).ToList();
    }

    private async Task<long?> LongestMatch(long accountId, int days, int win)
    {
        var arr = await GetJson($"players/{accountId}/matches?date={days}&win={win}&sort=duration&limit=1&project=duration&significant=0");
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
                    h =>
                    {
                        var roles = new List<string>();
                        if (h.TryGetProperty("roles", out var rr) && rr.ValueKind == JsonValueKind.Array)
                            foreach (var x in rr.EnumerateArray())
                                if (x.ValueKind == JsonValueKind.String) roles.Add(x.GetString()!);
                        return new HeroInfo
                        {
                            Name = h.GetProperty("localized_name").GetString() ?? "Unknown",
                            PrimaryAttr = h.TryGetProperty("primary_attr", out var pa) ? pa.GetString() ?? "all" : "all",
                            AttackType = h.TryGetProperty("attack_type", out var at) ? at.GetString() ?? "Melee" : "Melee",
                            ImgPath = h.TryGetProperty("img", out var img) ? img.GetString() ?? "" : "",
                            Roles = roles
                        };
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
                if (resp.IsSuccessStatusCode)
                    return await resp.Content.ReadFromJsonAsync<JsonElement>();
                _logger.LogWarning("OpenDota {Path} → {Status} (попытка {A})", path, (int)resp.StatusCode, attempt);
                if ((int)resp.StatusCode == 429) await Task.Delay(1500 * attempt);
                else if (attempt < 3) await Task.Delay(800);
                else return null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("OpenDota {Path} ошибка {A}: {Msg}", path, attempt, ex.Message);
                if (attempt == 3) return null;
                await Task.Delay(800);
            }
        }
        return null;
    }

    private static int GetInt(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    private static long GetLong(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
    private static double GetDouble(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static bool GetBool(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;
    private static string GetString(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}