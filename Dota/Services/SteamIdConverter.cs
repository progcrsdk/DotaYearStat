namespace Dota.Services;

public static class SteamIdConverter
{
    private const long Base = 76561197960265728;

    public static long ToAccountId(string steamId64)
    {
        if (!long.TryParse(steamId64.Trim(), out var sid) || sid < Base)
            throw new ArgumentException(
                "Некорректный SteamID64. Нужны 17 цифр из URL профиля, напр. 76561198265501246");
        return sid - Base;
    }
}

public class PlayerNotFoundException : Exception
{
    public PlayerNotFoundException(string message) : base(message) { }
}

public class PlayerPrivateException : Exception
{
    public PlayerPrivateException(string message) : base(message) { }
}