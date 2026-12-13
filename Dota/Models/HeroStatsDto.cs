namespace Dota.Models;

public class HeroStatsDto
{
    public int HeroId { get; set; }
    public string HeroName { get; set; } = string.Empty;
    public string HeroImage { get; set; } = string.Empty;
    public string ModelUrl { get; set; } = string.Empty;
    public string PrimaryAttr { get; set; } = "all";
    public string? Role { get; set; }
    public int Games { get; set; }
    public int Wins { get; set; }
    public double Winrate { get; set; }
}