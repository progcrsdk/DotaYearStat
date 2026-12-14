namespace Dota.Models;

public class TrendHeroDto
{
    public int HeroId { get; set; }
    public string HeroName { get; set; } = string.Empty;
    public string HeroIcon { get; set; } = string.Empty;
    public int Games { get; set; }
    public int Wins { get; set; }
    public double Winrate { get; set; }
}

public class TrendRoleDto
{
    public string Role { get; set; } = string.Empty;
    public int Games { get; set; }
    public int Wins { get; set; }
    public double Winrate { get; set; }
}

public class TrendMatchDto
{
    public long MatchId { get; set; }
    public bool Won { get; set; }
    public int HeroId { get; set; }
    public int LaneRole { get; set; }
    public int PartySize { get; set; }
    public int GameMode { get; set; }

    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Assists { get; set; }
    public int Duration { get; set; }
    public long StartTime { get; set; }
}

public class TrendDto
{
    public int Limit { get; set; }
    public double Winrate { get; set; }
    public int LaneSafe { get; set; }
    public int LaneMid { get; set; }
    public int LaneOff { get; set; }
    public int LaneSupport { get; set; }
    public int Abandons { get; set; }
    public double PartyWinrate { get; set; }

    public double NormalWinrate { get; set; }
    public int NormalMatches { get; set; }
    public double NormalShare { get; set; }   // доля обычных матчей от всех, %

    public double TurboWinrate { get; set; }
    public int TurboMatches { get; set; }
    public double TurboShare { get; set; }    // доля Turbo-матчей от всех, %

    public List<TrendHeroDto> Heroes { get; set; } = new();
    public List<TrendRoleDto> Roles { get; set; } = new();
    public List<TrendMatchDto> Matches { get; set; } = new();
}