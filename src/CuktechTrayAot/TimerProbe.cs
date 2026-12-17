using System.Diagnostics;

namespace CuktechTray;

/// <summary>
/// 「定时关闭」的真机取证入口（0.6.1）：<c>--timer-probe=分钟</c>。
///
/// 它不弹任何窗口，走的路径跟托盘里跑的一模一样 —— 同一个 <see cref="DeviceHub"/>、
/// 同一个 <see cref="TimerService"/>、同一个 <see cref="HubTimerSink"/>，
/// 唯一不同的是时间由这里一秒一秒喂进去，好在几分钟内看到「到点真的把端口关了」。
/// </summary>
internal static class TimerProbe
{
    public static async Task<int> RunAsync(Settings settings, int minutes)
    {
        if (minutes < 1) minutes = 1;
        if (settings.Devices.Count == 0)
        {
            LogSink.Write("[timer-probe] 没有配对的设备");
            return 1;
        }

        var ctx = new SynchronizationContext();
        var hub = new DeviceHub(settings, ctx);
        Snapshot last = new();
        hub.Updated += s => last = s;
        hub.Start();

        // 等连上（认证 + 第一次读数）
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(45))
        {
            if (last.Connected && last.Ports.Any(p => p.HasData)) break;
            await Task.Delay(500).ConfigureAwait(false);
        }
        if (!last.Connected)
        {
            LogSink.Write("[timer-probe] 45 秒还没连上，放弃");
            await hub.StopAsync().ConfigureAwait(false);
            return 1;
        }

        var profile = settings.Devices[0];
        int mask0 = hub.PortSwitch;
        LogSink.Write("[timer-probe] 连上了 device=" + profile.DisplayName + " mask=0x" + mask0.ToString("x2")
                      + " 基准 " + Ports(last));

        var rule = new TimerRule
        {
            Kind = "after",
            Minutes = minutes,
            Port = -1,
            CreatedUnix = DateTimeOffset.Now.ToUnixTimeSeconds(),
        };
        profile.Timers.Add(rule);
        settings.Save();

        var svc = new TimerService(settings, new HubTimerSink(hub),
            (title, text) => LogSink.Write("[timer-probe] balloon " + title + " / " + text));

        LogSink.Write("[timer-probe] 定了 " + minutes + " 分钟后关全部口（这条由本机执行）");
        var started = DateTime.Now;
        while (DateTime.Now - started < TimeSpan.FromMinutes(minutes + 1.5))
        {
            svc.Tick(DateTime.Now);
            var s = hub.Last;
            LogSink.Write("[timer-probe] +" + (int)(DateTime.Now - started).TotalSeconds + "s mask=0x"
                          + hub.PortSwitch.ToString("x2") + " 定时=" + profile.Timers.Count
                          + " | " + Ports(s));
            await Task.Delay(5000).ConfigureAwait(false);
        }

        // 还原：把四口都开回去（设备到点后可能自己恢复到某个状态，这里显式写一次 0x0f）
        LogSink.Write("[timer-probe] 还原 mask 0x0f -> " + await hub.SetPortSwitchAsync(0x0f).ConfigureAwait(false));
        await hub.StopAsync().ConfigureAwait(false);
        LogSink.Write("[timer-probe] done");
        return 0;
    }

    private static string Ports(Snapshot s)
    {
        var names = Snapshot.PortNames;
        var parts = new List<string>();
        for (int i = 0; i < s.Ports.Length; i++)
        {
            var p = s.Ports[i];
            parts.Add(names[i] + "(state=0x" + p.State.ToString("x2") + " " + p.Watts.ToString("F1") + "W)");
        }
        return string.Join(" ", parts);
    }
}
