// Services/SteamUrlParser.cs
using System.Text.RegularExpressions;

namespace Dota.Services;

public static class SteamUrlParser
{
    public static string? ExtractSteamId(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        // Если это просто число
        if (Regex.IsMatch(url.Trim(), @"^\d{17}$"))
            return url.Trim();

        // Формат /profiles/76561198000000000
        var profileMatch = Regex.Match(url, @"/profiles/(\d{17})");
        if (profileMatch.Success)
            return profileMatch.Groups[1].Value;

        return null;
    }
}