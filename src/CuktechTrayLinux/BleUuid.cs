using System.Globalization;

namespace CuktechTrayLinux;

/// <summary>
/// 蓝牙基础 UUID（0000xxxx-0000-1000-8000-00805f9b34fb）和 16 位短 UUID 的互转。
/// 跟 WinRtMibleLink.ShortUuid 同一条规则：只认这一种尾巴，别的厂商 UUID 不当成短号。
/// </summary>
internal static class BleUuid
{
    private const string Tail = "00001000800000805f9b34fb";

    public static ushort? Short(string? uuid)
    {
        if (string.IsNullOrWhiteSpace(uuid)) return null;
        var s = uuid.Trim().ToLowerInvariant().Replace("-", "");
        if (s.Length == 4 && ushort.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bare))
            return bare;
        if (s.Length == 32 && s.StartsWith("0000", StringComparison.Ordinal) && s.EndsWith(Tail, StringComparison.Ordinal))
            return ushort.Parse(s.Substring(4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return null;
    }

    public static bool IsFe95(string? uuid) => Short(uuid) == 0xFE95;
}
