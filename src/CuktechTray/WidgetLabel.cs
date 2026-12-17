namespace CuktechTray;

/// <summary>
/// 多台功率串的拼法。任务栏（Windows）和桌面功率条（Linux）共用，
/// 所以从 TrayApp 里挪出来，自测不用拉起整份界面。
/// 单台「32.2W」；多台「20.1/32.2W」；掉线的写 --；四台起只留前三台再加一个省略号。
/// </summary>
internal static class WidgetLabel
{
    internal static string Compose(IReadOnlyList<(bool Connected, double Watts)> list, out bool anyConnected)
    {
        anyConnected = false;
        if (list.Count == 0) return "--";
        if (list.Count == 1)
        {
            if (!list[0].Connected) return "--";
            anyConnected = true;
            return WattStyle.Format(list[0].Watts) + "W";
        }

        var parts = new List<string>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            if (i == 3) { parts.Add("…"); break; }
            if (!list[i].Connected) { parts.Add("--"); continue; }
            anyConnected = true;
            parts.Add(WattStyle.Format(list[i].Watts));
        }
        return string.Join("/", parts) + "W";
    }
}
