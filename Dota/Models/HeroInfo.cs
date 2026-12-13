namespace Dota.Models;

public class HeroInfo
{
    public string Name { get; set; } = string.Empty;
    public string ImgPath { get; set; } = string.Empty;   // относительный путь из /heroStats
    public string PrimaryAttr { get; set; } = "all";
}