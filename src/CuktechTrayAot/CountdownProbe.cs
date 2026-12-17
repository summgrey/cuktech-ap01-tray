using System.Text;

namespace CuktechTray;

/// <summary>
/// 定时断电（PIID 9~12）的语义取证：<c>--countdown-probe[=port:minutes]</c>。
///
/// 为什么需要它：<c>docs/control-protocol.md</c> 里这一项一直标着「未验证」——
/// 单位是分钟还是秒、0 是不是取消、回读拿到的是「设定值」还是「剩余时间」，
/// 全是从参考实现抄的。0.6.1 的「定时关闭」要把这几条写进界面文案，所以先实测一遍。
///
/// 做法：连上设备 → 记基线（四口 countdown + 各口状态/功率）→ 给目标口写 N 分钟 →
/// 每 10 秒回读一次（countdown 值 + 这口的 state/power）→ 最后写 0 还原。
/// 明细走 logs\app.log，前缀 <c>[countdown-probe]</c>。
/// </summary>
internal static class CountdownProbe
{
    public static async Task<int> RunAsync(Settings settings, string spec)
    {
        int port = -1;   // -1 = 自动挑当前功率最大的那口
        int minutes = 1;
        if (!string.IsNullOrWhiteSpace(spec))
        {
            var parts = spec.Split(':', ',');
            if (parts.Length >= 1 && int.TryParse(parts[0], out int p)) port = p;
            if (parts.Length >= 2 && int.TryParse(parts[1], out int m)) minutes = m;
        }
        if (port > 3) port = -1;
        if (minutes is < 1 or > 1440) minutes = 1;

        var client = new DeviceClient(settings, new SynchronizationContext());
        var last = new Snapshot();
        client.Updated += s => last = s;
        client.Start();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && !(last.Connected && last.Ports.Any(p => p.HasData)))
            await Task.Delay(250);

        if (!last.Connected)
        {
            LogSink.Write("[countdown-probe] failed 没连上：" + last.Error);
            await client.StopAsync();
            return 1;
        }

        if (port < 0)
        {
            port = 0;
            double best = 0;
            for (int i = 0; i < last.Ports.Length; i++)
                if (last.Ports[i].Watts > best) { best = last.Ports[i].Watts; port = i; }
        }

        var sb = new StringBuilder();
        var st = await client.ReadDeviceSettingsAsync();
        sb.AppendLine("[countdown-probe] 基线 countdowns=" + Fmt(st.Countdowns) + " 目标口=" + port + "(" + Snapshot.PortNames[port] + ") 写入=" + minutes + " 分钟");
        sb.AppendLine("[countdown-probe] 基线 端口 " + Ports(last));
        LogSink.Write(sb.ToString());
        sb.Clear();

        var w = await client.SetCountdownAsync(port, minutes);
        LogSink.Write("[countdown-probe] set port=" + port + " minutes=" + minutes
            + " ok=" + w.Ok + (w.Ok ? "" : " err=" + w.Error));

        var t0 = DateTime.UtcNow;
        for (int i = 1; i <= 12; i++)
        {
            await Task.Delay(10000);
            var s2 = await client.ReadDeviceSettingsAsync();
            double sec = (DateTime.UtcNow - t0).TotalSeconds;
            LogSink.Write($"[countdown-probe] +{sec:0}s countdowns={Fmt(s2.Countdowns)} | {Ports(last)}");
        }

        var back = await client.SetCountdownAsync(port, 0);
        LogSink.Write("[countdown-probe] 还原 port=" + port + " -> 0 ok=" + back.Ok);

        var end = await client.ReadDeviceSettingsAsync();
        LogSink.Write("[countdown-probe] 结束 countdowns=" + Fmt(end.Countdowns) + " | " + Ports(last));
        await client.StopAsync();
        LogSink.Write("[countdown-probe] done");
        return 0;
    }

    /// <summary>
    /// 直接写端口开关位掩码（PIID 16），<c>--port-switch-probe=0x0f</c>。
    /// 用途：定时关闭写的就是这个掩码，真机验收时用它把设备恢复成「四口全开」。
    /// </summary>
    public static async Task<int> SwitchAsync(Settings settings, string spec)
    {
        int mask = 0x0F;
        var text = (spec ?? string.Empty).Trim();
        if (text.Length > 0)
        {
            bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (!int.TryParse(hex ? text[2..] : text, hex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out mask))
                mask = 0x0F;
        }

        var client = new DeviceClient(settings, new SynchronizationContext());
        var last = new Snapshot();
        client.Updated += s2 => last = s2;
        client.Start();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && !(last.Connected && last.Ports.Any(p => p.HasData)))
            await Task.Delay(250);

        LogSink.Write("[port-switch] before=0x" + last.PortSwitch.ToString("x2") + " | " + Ports(last));
        var r = await client.SetPortSwitchAsync(mask);
        LogSink.Write("[port-switch] target=0x" + mask.ToString("x2") + " ok=" + r.Ok
            + (r.Ok ? "" : " err=" + r.Error) + " now=0x" + client.PortSwitch.ToString("x2"));
        await Task.Delay(1500);
        LogSink.Write("[port-switch] after 1.5s | " + Ports(last));
        await client.StopAsync();
        LogSink.Write("[port-switch] done");
        return r.Ok ? 0 : 1;
    }

    /// <summary>
    /// 写完端口开关之后连续读 PIID 16，看回读什么时候才跟上（<c>--port-switch-poll=0x0f</c>）。
    /// 动机：真机实测「写 0x00 立刻回读还是 0x0f」「写 0x0f 立刻回读还是 0x00」，但几秒后端口状态确实变了，
    /// 说明 SetPortSwitchAsync 立刻回读就判失败会误报。这里量一下到底晚多久。
    /// </summary>
    public static async Task<int> PollAsync(Settings settings, string spec)
    {
        int mask = 0x0F;
        var text = (spec ?? string.Empty).Trim();
        if (text.Length > 0)
        {
            bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (!int.TryParse(hex ? text[2..] : text, hex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out mask))
                mask = 0x0F;
        }

        var client = new DeviceClient(settings, new SynchronizationContext());
        var last = new Snapshot();
        client.Updated += s2 => last = s2;
        client.Start();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && !(last.Connected && last.Ports.Any(p => p.HasData)))
            await Task.Delay(250);

        LogSink.Write("[port-switch-poll] before=0x" + last.PortSwitch.ToString("x2") + " | " + Ports(last));
        var w = await client.SetPortSwitchAsync(mask);
        LogSink.Write("[port-switch-poll] write 0x" + mask.ToString("x2") + " ok=" + w.Ok
            + (w.Ok ? "" : " err=" + w.Error));

        var t0 = DateTime.UtcNow;
        for (int i = 0; i < 16; i++)
        {
            var v = await client.ReadPiidAsync(2, 16);
            double ms = (DateTime.UtcNow - t0).TotalMilliseconds;
            LogSink.Write($"[port-switch-poll] +{ms:0}ms read=" + (v is uint u ? "0x" + u.ToString("x2") : "null")
                + " cached=0x" + client.PortSwitch.ToString("x2"));
            await Task.Delay(300);
        }

        LogSink.Write("[port-switch-poll] after 4.8s | " + Ports(last));
        await client.StopAsync();
        LogSink.Write("[port-switch-poll] done");
        return 0;
    }

    private static string Fmt(int?[] c) =>
        "[" + string.Join(",", c.Select(x => x is int v ? v.ToString() : "?")) + "]";

    private static string Ports(Snapshot s) =>
        string.Join(" ", s.Ports.Select(p =>
            p.Name + "(state=0x" + p.State.ToString("x2") + " " + p.Watts.ToString("0.0") + "W"
            + (p.Enabled ? "" : " 关") + ")"));
}