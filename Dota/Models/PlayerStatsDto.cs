namespace Dota.Models;

public class PeerStatsDto
{
    public long AccountId { get; set; }
    public string PersonaName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public int Games { get; set; }
    public int Wins { get; set; }
    public double Winrate { get; set; }
}

public class AchievementDto
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Icon { get; set; } = "⭐";
    public string Color { get; set; } = "#e94560";
}

public class ActivityDayDto
{
    public string Date { get; set; } = string.Empty;
    public int Count { get; set; }
}

public class PlayerStatsDto
{
    public string SteamId { get; set; } = string.Empty;
    public string PersonaName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public int TotalMatches { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public double Winrate { get; set; }
    public double AvgKills { get; set; }
    public double AvgDeaths { get; set; }
    public double AvgAssists { get; set; }
    public double AvgKda { get; set; }
    public double AvgGpm { get; set; }
    public double AvgXpm { get; set; }
    public double AvgLastHits { get; set; }
    public double AvgHeroDamage { get; set; }
    public double AvgTowerDamage { get; set; }
    public int UniqueHeroes { get; set; }

    public List<HeroStatsDto> TopHeroes { get; set; } = new();         // за год
    public List<HeroStatsDto> AllTimeTopHeroes { get; set; } = new();  // за всё время
    public List<PeerStatsDto> TopPeers { get; set; } = new();          // топ союзники

    public List<RoleShareDto> RoleShares { get; set; } = new();
    public long? LongestWin { get; set; }
    public long? LongestLoss { get; set; }
    public string? FavoriteRole { get; set; }

    public int? RankTier { get; set; }
    public string RankName { get; set; } = "";
    public int RankIndex { get; set; }
    public int RankDivision { get; set; }
    public int RankStars { get; set; }
    public bool IsImmortal { get; set; }
    public string RankColor { get; set; } = "#888";

    public List<AchievementDto> Achievements { get; set; } = new();
    public List<ActivityDayDto> Activity { get; set; } = new();
    public int Year { get; set; }
}