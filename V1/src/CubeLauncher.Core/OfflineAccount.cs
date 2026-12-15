using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CubeLauncher.Core;

/// <summary>
/// 离线账号：只有昵称，没有任何登录凭据。UUID 用 Minecraft 的标准离线算法
/// （MD5("OfflinePlayer:" + 昵称) 并按 UUID v3 设置位），所以同一昵称在任何启动器/服务器上 UUID 都一致，
/// 存档、背包不会因为换启动器而丢。离线账号进不了正版（在线验证）服务器，只能玩单人、局域网和离线模式的服务器。
/// </summary>
public static class OfflineAccount
{
    private static readonly Regex NamePattern = new("^[A-Za-z0-9_]{3,16}$", RegexOptions.Compiled);

    public static bool IsValidName(string? name) => name is not null && NamePattern.IsMatch(name);

    /// <summary>返回不带连字符的 32 位小写 UUID。</summary>
    public static string CreateUuid(string name)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30); // version 3
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // IETF variant
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
