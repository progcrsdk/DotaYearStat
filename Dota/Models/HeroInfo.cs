namespace Dota.Models;

public class HeroInfo
{
    public string Name { get; set; } = string.Empty;
    public string ImgPath { get; set; } = string.Empty;
    public string PrimaryAttr { get; set; } = "all";
    public string AttackType { get; set; } = "Melee";
    public List<string> Roles { get; set; } = new();
}