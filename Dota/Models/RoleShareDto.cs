namespace Dota.Models;

public class HeroMiniDto
{
    public int HeroId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;
    public int Games { get; set; }
}

public class RoleShareDto
{
    public string Role { get; set; } = string.Empty;
    public int Games { get; set; }
    public double Share { get; set; }
    public double Winrate { get; set; }
    public List<HeroMiniDto> Heroes { get; set; } = new();
}