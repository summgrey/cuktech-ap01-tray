using System.Diagnostics;

namespace CuktechTray;

internal static class Program
{
    private const string MutexName = @"Local\CuktechTray.SingleInstance";
    private const string ShowEventName = @"Local\CuktechTray.ShowPanel";

    // 单实例互斥体要一直活着：进程退出时系统才释放它
    private static Mutex? _single;

    [STAThread]
    private static int Main(string[] args)
    {
        LogSink.Write("[start] v" + typeof(Program).Assembly.GetName().Version + " aot");
        try
        {
            return Real(args);
        }
        catch (Exception ex)
        {
            LogSink.Write("[fatal] " + ex);
            return 9;
        }
    }

    private static bool Has(string[] args, string flag) =>
        args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    /// <summary>诊断用：<c>--instance-tag=abc</c> 把单实例互斥体和唤醒事件都换个后缀。
    /// 有了它，真机上正跑着的那份不会被碰到，也能完整演练
    /// 「第二个实例让位 → 第一个实例弹出面板」这条路。</summary>
    private static string InstanceTag(string[] args)
    {
        const string prefix = "--instance-tag=";
        foreach (var a in args)
        {
            if (!a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var tag = a.Substring(prefix.Length).Trim('"', ' ');
            if (tag.Length > 0) return "." + tag;
        }
        return "";
    }

    /// <summary>自查图的落地目录。<c>--out=&lt;目录&gt;</c> 优先（CI 和 tools/check-ui.ps1 用它往临时目录里写）；
    /// 否则从 exe 往上找仓库根（有 CHANGELOG.md 的那层）再进 docs —— exe 在 bin\Release\... 下也能找到。
    /// 都找不到才退到 %LOCALAPPDATA%\CuktechTray\probe，免得往只读目录里写。</summary>
    private static string OutDir(string[] args)
    {
        foreach (var a in args)
        {
            if (!a.StartsWith("--out=", StringComparison.OrdinalIgnoreCase)) continue;
            var dir = a.Substring("--out=".Length).Trim('"');
            if (dir.Length == 0) continue;
            System.IO.Directory.CreateDirectory(dir);
            return dir;
        }
        var probe = AppContext.BaseDirectory;
        for (int i = 0; i < 12 && !string.IsNullOrEmpty(probe); i++)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(probe, "CHANGELOG.md")))
            {
                var docs = System.IO.Path.Combine(probe, "docs");
                System.IO.Directory.CreateDirectory(docs);
                return docs;
            }
            probe = System.IO.Path.GetDirectoryName(probe.TrimEnd(System.IO.Path.DirectorySeparatorChar)) ?? "";
        }
        var fallback = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuktechTray", "probe");
        System.IO.Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static string OutFile(string[] args, string name) =>
        System.IO.Path.Combine(OutDir(args), name);

    /// <summary>诊断 / 自测类的启动（这些不参与自愈改名，免得渲染任务被重启打断）。</summary>
    private static bool DiagnosticStart(string[] args) => args.Any(a =>
        a.Equals("--selftest", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("--update-selftest", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("--install-selftest", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("--multi-selftest", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("--panel-zombie", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--instance-tag", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--render", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--countdown-probe", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--port-switch-poll", StringComparison.OrdinalIgnoreCase) ||
        a.EndsWith("-probe", StringComparison.OrdinalIgnoreCase));

    private static int Real(string[] args)
    {
        // 安装 / 卸载是一次性动作：不进消息循环、不抢单实例，跑完直接返回
        // （绿色版和安装版共用这一个 exe，安装包就是程序自己）
        int? cli = Installer.RunCli(args);
        if (cli.HasValue) return cli.Value;

        // 打包时用来自查 GitHub 上的最新版本（平时走托盘菜单里那一项）
        if (Has(args, "--check-update"))
        {
            var r = UpdateCheck.RunAsync().GetAwaiter().GetResult();
            LogSink.Write("[update] current=" + UpdateCheck.Current
                + (r.Ok ? " latest=" + r.Latest + " via=" + r.Via : " error=" + r.Error)
                + (r.Ok ? " asset=" + (r.AssetName.Length == 0 ? "(none)" : r.AssetName)
                        + " size=" + r.AssetSize
                        + " sha=" + (UpdateCheck.IsSha256(r.AssetSha256) ? r.AssetSha256[..12] + "…" : "(missing)")
                        : ""));
            return r.Ok ? 0 : 1;
        }

        // 安装/卸载的路径判定自测：默认安装目录必须认得出，LocalAppData 里别的地方仍要拒绝
        if (Has(args, "--install-selftest")) return Installer.SelfTest();

        // 多设备数据层：老配置迁移、Primary/Active 选择规则、配对落盘去重
        if (Has(args, "--multi-selftest")) return MultiDeviceSelfTest.Run();

        // AP01 云端后端实测（只读，不写设备）：用 settings.json 里的 AP01 档案跑一遍轮询
        if (Has(args, "--ap01-live")) return Ap01DeviceClient.LiveProbeAsync(Settings.Load()).GetAwaiter().GetResult();

        // 定时关闭的调度逻辑（纯内存，不连充电器）：时间算子 + 挂起 / 补执行 / 作废
        if (Has(args, "--timer-selftest")) return TimerService.SelfTest.Run();

        // 设置窗离线渲染（视觉验收用）：不建可见窗口、不弹托盘、不碰 settings.json，
        // 用窗口里同一条 Render 把「任务栏（网格 / 单行）· 通用 · 关于」画成 PNG。
        // 用法：CuktechTray.exe --settings-render <outDir>（也认 --settings-render=<outDir>）
        if (args.Any(a => a.Equals("--settings-render", StringComparison.OrdinalIgnoreCase)
                       || a.StartsWith("--settings-render=", StringComparison.OrdinalIgnoreCase)))
        {
            string dir = "";
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("--settings-render", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    dir = args[i + 1].Trim('"', ' ');
                    break;
                }
                if (args[i].StartsWith("--settings-render=", StringComparison.OrdinalIgnoreCase))
                {
                    dir = args[i].Substring("--settings-render=".Length).Trim('"', ' ');
                    break;
                }
            }
            if (dir.Length == 0) dir = Path.Combine(AppContext.BaseDirectory, "settings-render");
            return TaskbarSettingsWindow.RenderAll(dir);
        }

        // 端口开关位掩码（PIID 16）：定时关闭写的就是它，验收时用它把设备恢复成四口全开
        if (args.Any(a => a.StartsWith("--port-switch-probe", StringComparison.OrdinalIgnoreCase)))
        {
            var spec = args.FirstOrDefault(a => a.StartsWith("--port-switch-probe=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--port-switch-probe=".Length) ?? "";
            return CountdownProbe.SwitchAsync(Settings.Load(), spec).GetAwaiter().GetResult();
        }

        // 写完端口开关之后回读到底晚多久（临时诊断，见 CountdownProbe.PollAsync 的注释）
        if (args.Any(a => a.StartsWith("--port-switch-poll", StringComparison.OrdinalIgnoreCase)))
        {
            var spec = args.FirstOrDefault(a => a.StartsWith("--port-switch-poll=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--port-switch-poll=".Length) ?? "";
            return CountdownProbe.PollAsync(Settings.Load(), spec).GetAwaiter().GetResult();
        }

        // 定时关闭的端到端取证：到点真的把端口关掉（跟托盘里跑的是同一套代码）
        if (args.Any(a => a.Equals("--timer-probe", StringComparison.OrdinalIgnoreCase)
                        || a.StartsWith("--timer-probe=", StringComparison.OrdinalIgnoreCase)))
        {
            int mins = 2;
            var spec = args.FirstOrDefault(a => a.StartsWith("--timer-probe=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--timer-probe=".Length);
            if (int.TryParse(spec, out int v)) mins = v;
            return TimerProbe.RunAsync(Settings.Load(), mins).GetAwaiter().GetResult();
        }

        // 定时断电（PIID 9~12）的语义取证：单位、0 是否取消、回读是设定值还是剩余
        if (args.Any(a => a.Equals("--countdown-probe", StringComparison.OrdinalIgnoreCase)
                        || a.StartsWith("--countdown-probe=", StringComparison.OrdinalIgnoreCase)))
        {
            var spec = args.FirstOrDefault(a => a.StartsWith("--countdown-probe=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--countdown-probe=".Length) ?? "";
            return CountdownProbe.RunAsync(Settings.Load(), spec).GetAwaiter().GetResult();
        }

        // 文件名里的版本号跟 exe 里的真实版本对不上（用户把新版直接覆盖到旧文件上，或者更新链路
        // 本身还是旧代码），就地改名。这一步必须放在单实例检查之前：托盘里已经有一份在跑的时候
        // 再双击新 exe 会直接「让位退出」，那样就永远改不到名字。改名不重启进程，改完继续跑 —
        // 安装版固定叫 CuktechTray.exe，名字里没有版本号，这步什么都不做。
        if (!DiagnosticStart(args)) Updater.SelfHealName();

        // --standalone：诊断用（--render / 各种 *-probe），不参与单实例检查。
        // 之所以要它：真机上正经装着的那份正在跑时会占着单实例互斥体，
        // 从开发目录再启动一个做渲染会直接「让位退出」，连日志都不留。
        // 正常启动绝不要加：它会让两个实例同时抢蓝牙。
        // 诊断模式（--standalone）连这个也不建：真机那份在跑时，低权限进程连同名事件都打不开
        EventWaitHandle? showEvent = null;
        if (!Has(args, "--standalone"))
        {
            // 顺序很要紧（issue #11 四(b)）：先建唤醒事件、再抢单实例互斥体。
            // 反过来的话，两个进程启动之间有一小段「互斥体已经建好、唤醒事件还没建」的窗口，
            // 这时用户再双击一次 exe，第二个进程 OpenExisting 必然失败 → 只写一行日志就退出，
            // 用户看到的就是「双击没反应、面板不出来」。
            try
            {
                showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName + InstanceTag(args));
            }
            catch (Exception ex)
            {
                LogSink.Write("[start] 建唤醒事件失败（双击 exe 拉起面板会失效）: " + ex.GetType().Name + " " + ex.Message);
            }

            _single = new Mutex(initiallyOwned: true, MutexName + InstanceTag(args), out bool isNew);
            if (!isNew)
            {
                // 已经在跑了：让那个实例把面板弹出来，自己安静退出。
                // 这一步以前是彻底静默的，出了「双击 exe 没反应」只能靠猜，所以两个分支都留一行日志。
                // 另外给 2 秒重试窗口：万一同名的互斥体是别的程序抢到的（我们的事件根本不存在），
                // 或者是老版本实例（它的事件在互斥体后面才建），等一下再说，别急着下结论。
                bool notified = false;
                string lastError = "";
                for (int i = 0; i < 20 && !notified; i++)
                {
                    try
                    {
                        using var ev = EventWaitHandle.OpenExisting(ShowEventName + InstanceTag(args));
                        ev.Set();
                        notified = true;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.GetType().Name + " " + ex.Message;
                        Thread.Sleep(100);
                    }
                }
                if (notified)
                {
                    LogSink.Write("[start] 已有实例在跑：已请求它把面板弹出来");
                    showEvent?.Dispose();
                    return 0;
                }

                // 抢不到互斥体、又等不到我们自己的唤醒事件：多半是别的程序占了同名内核对象，
                // 或者上一份刚好卡在「建互斥体之后、建事件之前」的极端时序（0.6.2 及更早的老版本）。
                // 这里以前是直接退出（=「双击毫无反应」），现在照常起来，至少用户能看到面板；
                // 代价是这种罕见情形下可能多出一个托盘图标，所以日志里写清楚。
                LogSink.Write("[start] 互斥体被占，但 2 秒内没等到本程序的唤醒事件（" + lastError +
                              "）：按独立实例照常启动");
                try { _single.Dispose(); } catch { }
                _single = null;
            }
        }

        // 上一次更新留下的 .download / .old 顺手清掉（有残留就说明刚更新过）
        Updater.CleanupStale();

        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogSink.Write("[crash] " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogSink.Write("[task-crash] " + e.Exception);
            e.SetObserved();
        };

        var settings = Settings.Load();

        // 密钥落地收紧（issue #11 中危）：settings.json 里每台充电器 12 字节 token，
        // session.json 里 ssecurity / service_token。老版本两样都是明文写在 exe 同目录，
        // 绿色版一般就扔在 D:\KTK 这种人人都能读的地方，拷走文件夹密钥就跟着走。
        // 这里做三件事：① 老版本留在 exe 旁边的 session.json 搬去 %LOCALAPPDATA%\CuktechTray\ 并删掉；
        // ② 以后每次 Save 写完都收紧 settings.json 的 ACL（Settings.Written 回调）；
        // ③ 现有的 settings.json / session.json / logs 目录（日志里带设备 MAC）立刻收一次。
        // 全是尽力而为：只读目录、FAT32、组策略限制都可能失败，失败只记一行 [secret] 日志。
        SecretFile.MigrateLegacySession();
        Settings.Written = SecretFile.Harden;
        SecretFile.Harden(Settings.FilePath);
        SecretFile.Harden(SecretFile.SessionPath());
        SecretFile.HardenDirectory(Path.Combine(AppContext.BaseDirectory, "logs"));

        if (Has(args, "--pin"))
        {
            settings.PanelPinned = true;
            settings.Save();
        }

        // 回归自测：连上 -> 认证 -> 读四口；退出码 0/1，明细走 logs\app.log
        // （跟 WinForms 版同一份 SelfTest.cs，省得两边各写一套判断）
        if (Has(args, "--selftest"))
        {
            LogSink.Write("[selftest] start mac=" + settings.Mac + " tokenLen=" + settings.TokenHex.Length);
            // 先跑 AOT 专项自查（手写 JSON 转义、设置源生成序列化），再连设备
            bool aotOk = AotChecks.RunAll();
            bool ok = SelfTest.RunAsync(settings).GetAwaiter().GetResult();
            LogSink.Write("[selftest] aot=" + (aotOk ? "ok" : "failed"));
            LogSink.Write("[selftest] " + (ok ? "ok" : "failed"));
            return ok && aotOk ? 0 : 1;
        }

        var ui = new UiDispatcher();

        // 无设备时看排版：三页各渲一张 PNG，方便跟旧版逐像素对比
        if (Has(args, "--render"))
        {
            var probeClient = new DeviceClient(settings, ui);
            var probe = new PanelWindow(probeClient, settings, ui);
            if (probe.Handle == IntPtr.Zero) return 2;
            ui.Attach(probe.Handle, Native.WM_APP_POST);
            // --render-demo：塞一份假数据，好在没接充电器时也能看「已连接」的排版
            bool demo = Has(args, "--render-demo");
            // --render-merged：C3 与 A 合并成一路的假数据（issue #1 那种情形），看合并显示对不对
            bool mergedDemo = demo && Has(args, "--render-merged");
            // --render-scale=2.5：强制按这个缩放渲染，好跟旧版 800x900 的真屏截图逐像素比较
            float renderScale = 0f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) renderScale = v;
            }
            if (renderScale > 0f) probe.ForceScale(renderScale);
            if (Has(args, "--render-pinned")) probe.RestorePinned(true);
            string sizeTag = renderScale > 0f ? "-x" + renderScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "") : "";
            // 曲线页要有点才画得出来：演示模式塞 180 个假点（不写盘，只活在内存里）
            // --render-solo-c3：只有 C3 带载的情形
            bool soloC3 = demo && Has(args, "--render-solo-c3");
            if (demo) PowerHistory.SeedDemo(soloC3);
            foreach (var (tab, name) in new[]
            {
                (PanelWindow.Tab.Read, "read"),
                (PanelWindow.Tab.Control, "control"),
                (PanelWindow.Tab.Mode, "mode"),
                (PanelWindow.Tab.Chart, "chart"),
            })
            {
                probe.SetTab(tab);
                if (demo) probe.SetDemoSnapshot(DemoSnapshot(tab, mergedDemo));
                probe.SaveRender(OutFile(args, "tmp-" + (mergedDemo ? "demo-merged-" : soloC3 ? "demo-solo-c3-" : demo ? "demo-" : "aot-") + name + sizeTag + ".png"));
            }
            LogSink.Write("[probe] rendered" + (demo ? " demo" : ""));
            return 0;
        }

        // 贴边浮球自查：不进 tools/check-ui.ps1 的基线（那套比的是未贴边的整块面板）。
        // 用法：--standalone --render-dock --render-demo --render-scale=1.25
        if (Has(args, "--render-dock"))
        {
            var dockClient = new DeviceClient(settings, ui);
            var dock = new PanelWindow(dockClient, settings, ui);
            if (dock.Handle == IntPtr.Zero) return 2;
            ui.Attach(dock.Handle, Native.WM_APP_POST);
            float dockScale = 1.25f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) dockScale = v;
            }
            if (dockScale > 0f) dock.ForceScale(dockScale);
            // 假数据要看 --render-demo（PR #12 审查 M5）：以前无条件塞，光跑 --render-dock 也会画出
            // 「已连接 6.0 W」，跟空数据的排版对不上，存进基线就成了假基线。
            if (Has(args, "--render-demo")) dock.SetDemoSnapshot(DemoSnapshot(PanelWindow.Tab.Read));
            string dockTag = dockScale > 0f
                ? "-x" + dockScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "")
                : "";
            dock.PrepareDockRender(DockEdge.Left, collapsed: false);
            dock.SaveRender(OutFile(args, "tmp-dock-expanded" + dockTag + ".png"));
            foreach (var (edge, name) in new[]
            {
                (DockEdge.Left, "left"),
                (DockEdge.Right, "right"),
                (DockEdge.Top, "top"),
                (DockEdge.Bottom, "bottom"),
            })
            {
                dock.PrepareDockRender(edge, collapsed: true);
                dock.SaveRender(OutFile(args, "tmp-dock-ball-" + name + dockTag + ".png"));
            }
            LogSink.Write("[probe] rendered dock");
            return 0;
        }

        // 图标自查：把「已连接（绿）/ 未连接（灰）」两枚托盘图标按指定边长放大排一张，
        // 给文档和视频用。画的是 WattIcon 本身，只是边长从 16px 换成 256px。
        if (Has(args, "--render-icons"))
        {
            const int box = 256;
            const int gap = 96;
            using var canvas = new System.Drawing.Bitmap(box * 2 + gap, box,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(canvas))
            {
                g.Clear(System.Drawing.Color.Transparent);
                for (int i = 0; i < 2; i++)
                {
                    var accent = i == 0
                        ? System.Drawing.Color.FromArgb(26, 138, 86)    // 已连接
                        : System.Drawing.Color.FromArgb(94, 99, 106);  // 未连接
                    using var one = WattIcon.CreateBitmap(box, accent);
                    g.DrawImage(one, new System.Drawing.Rectangle(i * (box + gap), 0, box, box));
                }
            }
            canvas.Save(OutFile(args, "shot-tray-icons.png"),
                System.Drawing.Imaging.ImageFormat.Png);
            LogSink.Write("[probe] rendered icons");
            return 0;
        }

        // 任务栏数字自查：低完整性环境里 SetParent 挂不上任务栏，抓不到真机图。
        // 这里用真机同一套字体（Segoe UI Bold 11pt × 缩放）和配色（WattStyle.Total）
        // 把那一小块（84 dip 宽 × 任务栏高）画成透明 PNG，给文档配图用。
        if (Has(args, "--render-taskbar"))
        {
            float ts = 1.25f;
            int th = 60;
            foreach (var a in args)
            {
                if (a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)
                    && float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float tsv)) ts = tsv;
                if (a.StartsWith("--render-height=", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(a.Substring("--render-height=".Length), out int thv)) th = Math.Max(16, thv);
            }
            int tw = (int)Math.Round(84 * ts);
            double watts = 6.0;
            string text = WattStyle.Format(watts) + "W";
            var color = WattStyle.Total(watts);
            using var tbmp = new System.Drawing.Bitmap(tw, th, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(tbmp))
            using (var font = new System.Drawing.Font("Segoe UI", (float)(11.0 * ts),
                       System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point))
            using (var brush = new System.Drawing.SolidBrush(color))
            using (var fmt = new System.Drawing.StringFormat
            {
                Alignment = System.Drawing.StringAlignment.Center,
                LineAlignment = System.Drawing.StringAlignment.Center,
                FormatFlags = System.Drawing.StringFormatFlags.NoWrap,
            })
            {
                g.Clear(System.Drawing.Color.Transparent);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.DrawString(text, font, brush, new System.Drawing.RectangleF(0, 0, tw, th), fmt);
            }
            tbmp.Save(OutFile(args, "tmp-taskbar-digit.png"),
                System.Drawing.Imaging.ImageFormat.Png);
            LogSink.Write("[probe] rendered taskbar digit " + text + " " + tw + "x" + th);
            return 0;
        }

        // 向导排版自查：不联网也能看到三个阶段长什么样（二维码那一页只画占位框）
        if (Has(args, "--render-wizard"))
        {
            float wizScale = 1.25f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) wizScale = v;
            }
            var wiz = new WizardWindow(settings, ui);
            if (!wiz.IsValid) { wiz.Dispose(); return 3; }
            wiz.ForceScale(wizScale);
            wiz.DemoRender(0, OutFile(args, "tmp-wizard-welcome.png"));
            wiz.DemoRender(1, OutFile(args, "tmp-wizard-scan.png"));
            wiz.DemoRender(2, OutFile(args, "tmp-wizard-pick.png"));
            wiz.Dispose();
            LogSink.Write("[probe] rendered wizard");
            return 0;
        }

        // 首次启动的隐私说明自查：不弹窗，直接把这一屏画成 PNG 看排版
        if (Has(args, "--render-consent"))
        {
            float cs = 1.25f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) cs = v;
            }
            var consent = new ConsentWindow(settings);
            if (!consent.IsValid) { consent.Dispose(); return 3; }
            consent.ForceScale(cs);
            consent.SaveRender(OutFile(args, "tmp-consent.png"));
            consent.Dispose();
            LogSink.Write("[probe] rendered consent");
            return 0;
        }

        // 定时关闭窗自查（0.6.1）：两台的演示数据 + 两条定时，看排版
        if (Has(args, "--render-timer"))
        {
            float ts = 1.25f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) ts = v;
            }

            var demo = new Settings();
            var d1 = new DeviceProfile { Mac = "02:11:22:33:44:55", Name = "书房", TokenHex = "00112233445566778899aabb" };
            d1.Timers.Add(new TimerRule { Kind = "clock", AtLocal = "23:30", Port = -1 });
            d1.Timers.Add(new TimerRule { Kind = "after", Minutes = 60, Port = 2 });
            demo.Devices.Add(d1);
            demo.Devices.Add(new DeviceProfile { Mac = "AA:BB:CC:DD:EE:02", Name = "客厅", TokenHex = "00112233445566778899aabb" });

            using var twin = new TimerWindow(demo, d1);
            if (!twin.IsValid) return 3;
            twin.ForceScale(ts);
            twin.UseDemoData();
            twin.SaveRender(OutFile(args, "tmp-timer.png"));
            LogSink.Write("[probe] rendered timer");
            return 0;
        }

        // 改名窗自查（0.6.0 多设备）：带一个像样的名字画一帧看排版
        if (Has(args, "--render-rename"))
        {
            float rs = 1.25f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) rs = v;
            }
            using var rn = new RenameWindow("书房", "02:11:22:33:44:55");
            if (!rn.IsValid) return 3;
            rn.ForceScale(rs);
            rn.SaveRender(OutFile(args, "tmp-rename.png"));
            LogSink.Write("[probe] rendered rename");
            return 0;
        }

        // 数值输入窗自查（0.5.4）：任务栏的「自定义左边距 / 自定义宽度」都弹它
        if (Has(args, "--render-number"))
        {
            float ns = 1.25f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) ns = v;
            }
            NumberWindow.RenderSample(OutFile(args, "tmp-number.png"),
                "自定义左边距",
                "从任务栏左边算起",
                "dip", 0, 1900, 512,
                "可以填 0 到 1900",
                ns);
            LogSink.Write("[probe] rendered number");
            return 0;
        }

        // 设备设置窗口排版自查（0.5.0）：不连蓝牙，用 Demo 数据把这一屏画成 PNG
        if (Has(args, "--render-settings"))
        {
            float ss = 1.25f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) ss = v;
            }
            var sclient = new DeviceClient(settings, null);
            using var dwin = new DeviceSettingsWindow(sclient);
            if (!dwin.IsValid) return 3;
            dwin.ForceScale(ss);
            dwin.UseDemoData();
            dwin.SaveRender(OutFile(args, "tmp-settings.png"));
            LogSink.Write("[probe] rendered settings");
            return 0;
        }

        // 设备设置窗口命中矩形自查（0.5.3）：缩放固定 1，导出每个热区的 x/y/w/h
        if (Has(args, "--probe-hits"))
        {
            var hclient = new DeviceClient(settings, null);
            using var hwin = new DeviceSettingsWindow(hclient);
            if (!hwin.IsValid) return 3;
            hwin.ForceScale(1f);
            hwin.UseDemoData();
            hwin.WriteHitProbe(OutFile(args, "tmp-hits.txt"));
            LogSink.Write("[probe] hit rects written");
            return 0;
        }

        // 任务栏数字摆位自查（0.5.4，issue #7）：PlaceX 是纯函数，跟字体无关，直接比表。
        // 五个「机器」场景 × 四档位置 × 四档宽度，看每种组合算出来的左边距。
        if (Has(args, "--probe-taskbar"))
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("tbW\tscale\tplace\twidthDip\tw\tgap\tstartLeft\ttrayLeft\tcustomDip\tx");

            var scenes = new (int TbW, double Scale, int StartLeft, int StartRight, int TrayLeft)[]
            {
                (2560, 1.25, 583, 628, 1785),
                (1920, 1.00, 437, 471, 1338),
                (1920, 1.50, 656, 707, 1200),
                (3840, 2.00, 875, 942, 2678),
                (1920, 1.00, -1, -1, 1338),
            };

            var places = new[] { TaskbarPlace.Auto, TaskbarPlace.Center, TaskbarPlace.Right, TaskbarPlace.Custom };
            var widths = new[] { 56, 84, 104, 160 };
            var customs = new[] { 0.0, 512.0, 9999.0 };

            foreach (var sc in scenes)
            {
                int gap = (int)Math.Round(8 * sc.Scale);
                foreach (var place in places)
                {
                    foreach (int wdip in widths)
                    {
                        int w = (int)Math.Round(wdip * sc.Scale);
                        foreach (double cdip in customs)
                        {
                            if (place != TaskbarPlace.Custom && cdip != 0.0) continue;
                            int x = TaskbarWindow.PlaceX(place, sc.TbW, w, gap, sc.StartLeft, sc.StartRight,
                                                         sc.TrayLeft, cdip, sc.Scale);
                            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                                "{0}\t{1:0.00}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8:0.0}\t{9}\n",
                                sc.TbW, sc.Scale, TaskbarWindow.PlaceKey(place), wdip, w, gap, sc.StartLeft,
                                sc.TrayLeft, cdip, x);
                        }
                    }
                }
            }

            File.WriteAllText(OutFile(args, "tmp-taskbar.txt"), sb.ToString());
            LogSink.Write("[probe] taskbar placement table written");
            return 0;
        }

        // 单口采集窗口排版自查（0.5.0）：完成态用真 CaptureAccumulator 喂 250 个假采样点
        if (Has(args, "--render-capture"))
        {
            float cs2 = 1.25f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) cs2 = v;
            }
            var cclient = new DeviceClient(settings, null);
            using var cwin = new CaptureWindow(cclient);
            if (!cwin.IsValid) return 3;
            cwin.ForceScale(cs2);
            cwin.UseDemoData();
            cwin.SaveRender(OutFile(args, "tmp-capture.png"));
            LogSink.Write("[probe] rendered capture");
            return 0;
        }

        // 单口采集 CSV 自查（0.5.x）：把演示数据的逐秒样本写成 CSV，核对表头与行数
        if (Has(args, "--probe-capture-csv"))
        {
            var xclient = new DeviceClient(settings, null);
            using var xwin = new CaptureWindow(xclient);
            if (!xwin.IsValid) return 3;
            xwin.ForceScale(1f);
            xwin.UseDemoData();
            xwin.WriteCsvProbe(OutFile(args, "tmp-capture.csv"));
            LogSink.Write("[probe] capture csv written");
            return 0;
        }

        // 关于窗口排版自查（0.5.0）：不发任何网络请求
        if (Has(args, "--render-about"))
        {
            float as2 = 1.25f;
            foreach (var a in args)
            {
                if (!a.StartsWith("--render-scale=", StringComparison.OrdinalIgnoreCase)) continue;
                if (float.TryParse(a.Substring("--render-scale=".Length), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float v)) as2 = v;
            }
            using var awin = new AboutWindow();
            if (!awin.IsValid) return 3;
            awin.ForceScale(as2);
            awin.SaveRender(OutFile(args, "tmp-about.png"));
            LogSink.Write("[probe] rendered about");
            return 0;
        }

        // 图标字体自查：CreateFontW 找不到字体不会报错，只会静默回退，所以这里把真实字体名读回来
        if (Has(args, "--font-probe")) return DiagFonts();

        // 文字渲染参数扫描：同一段标题用不同的字体质量/字重/字号各画一行，
        // 好拿它跟 0.3.3 真屏截图里的墨量、彩边量逐行比对（脚本：.tmp-inkrows.py）
        if (Has(args, "--ink-probe")) return DiagInk();

        // 半透明混合自查：同样的 alpha 白填充，在屏幕兼容 DDB 与 GDI+ 位图上各画一遍，
        // 看最终像素差多少（页签胶囊底比旧版亮，怀疑就是这里的差异）
        if (Has(args, "--alpha-probe")) return DiagAlpha();

        // 第一次打开：先把隐私说明摆出来，点「同意并继续」才往下走（用户明确要的门）。
        // 0.6.5 起隐私说明改成米家云 / AP01 实际口径，旧版同意过的（PrivacyVersion < 当前）要再看一遍。
        // 上面那些 --render-* / --selftest / --check-update 早就 return 了，不会被这扇门挡住。
        if (!settings.PrivacyAccepted || settings.PrivacyVersion < Settings.CurrentPrivacyVersion)
        {
            var consent = new ConsentWindow(settings);
            bool agreed = consent.Ask();
            consent.Dispose();
            if (!agreed)
            {
                LogSink.Write("[start] 用户不同意隐私说明，退出");
                return 0;
            }
        }

        // 没配对过：TrayApp 起来 800ms 后自己弹扫码向导（这里只留一行日志）
        if (!settings.IsComplete) LogSink.Write("[start] 未配置：等向导配对");

        var showOnStart = Has(args, "--panel") ? ShowOnStart.Center
            : Has(args, "--tray-only") ? ShowOnStart.None
            : ShowOnStart.Corner;
        bool openControl = Has(args, "--control");

        var app = new TrayApp(settings, showOnStart, ui, openControl);

        // --panel-zombie（诊断用）：6 秒后把面板窗口偷偷销毁，模拟真机上那次
        // 「进程还活着、面板没了、点开毫无反应」的僵尸态，用来验证自愈确实修得回来。
        if (Has(args, "--panel-zombie"))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(6000);
                app.KillPanelsForTest();
                // 再隔 300ms 走一遍「用户又双击了一次 exe」那条路：验证请求拉起也能自愈
                await Task.Delay(300);
                LogSink.Write("[panel] 诊断：模拟双击 exe 请求拉起");
                app.RequestShow();
            });
        }

        // 用户又双击了一次 exe：把面板弹出来
        var waiter = new Thread(() =>
        {
            while (showEvent is not null)
            {
                try
                {
                    if (!showEvent.WaitOne()) return;
                }
                catch (Exception ex)
                {
                    LogSink.Write("[show] 等待信号失败: " + ex.Message);
                    return;
                }
                app.RequestShow();
            }
        })
        { IsBackground = true, Name = "show-waiter" };
        waiter.Start();

        if (Has(args, "--menu-demo")) app.DemoMenu();
        if (Has(args, "--menu-demo-taskbar")) app.DemoMenuTaskbar();

        // 直接把扫码向导弹出来（不走托盘菜单、不看配置是否完整）：
        // --wizard-demo 是自查用，--setup / --wizard 是兼容 0.3.3 的老参数习惯。
        if (Has(args, "--wizard-demo") || Has(args, "--setup") || Has(args, "--wizard")) app.ShowWizard();

        RunLoop();
        LogSink.Write("[exit] 消息循环结束");
        return 0;
    }

    /// <summary>--font-probe：把图标字体真正解析到的字体名打进日志，并渲染一张字形对照图。</summary>
    private static int DiagFonts()
    {
        string[] families = { "Segoe MDL2 Assets", "Segoe Fluent Icons", "Segoe UI Symbol", "Segoe UI" };
        const string glyphs = "\uE718 \uE77A \uE70F \uE713 \uE721";
        const int rowH = 64;
        using var bmp = new System.Drawing.Bitmap(760, rowH * families.Length);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(34, 38, 45));
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            for (int i = 0; i < families.Length; i++)
            {
                using var font = GdiFont.Create(families[i], 26, 1);
                IntPtr hdc = g.GetHdc();
                string got;
                try
                {
                    IntPtr old = Native.SelectObject(hdc, font.Handle);
                    var face = new char[64];
                    int n = Native.GetTextFaceW(hdc, 64, face);
                    got = n > 0 ? new string(face, 0, n) : "(unknown)";
                    Native.SelectObject(hdc, old);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
                LogSink.Write("[font-probe] want=" + families[i] + " got=" + got + " px=" + font.PixelHeight);
                GdiText.Draw(g, families[i] + "  " + glyphs, font, System.Drawing.Color.White,
                    new System.Drawing.Rectangle(12, i * rowH + 10, 736, rowH - 16));
            }
        }
        bmp.Save(@"D:\dsh projects\cuktech-ultra-tray\docs\tmp-glyph.png", System.Drawing.Imaging.ImageFormat.Png);
        return 0;
    }

    /// <summary>--ink-probe：把标题文字按不同渲染参数各画一行，用于扫描「哪种设置最接近旧版」。</summary>
    private static int DiagInk()
    {
        var combos = new (string label, uint quality, int weight, int px)[]
        {
            ("q5-w700-p32", Native.CLEARTYPE_QUALITY, Native.FW_BOLD, 32),
            ("q6-w700-p32", Native.CLEARTYPE_NATURAL_QUALITY, Native.FW_BOLD, 32),
            ("q5-w800-p32", Native.CLEARTYPE_QUALITY, 800, 32),
            ("q5-w700-p33", Native.CLEARTYPE_QUALITY, Native.FW_BOLD, 33),
            ("q6-w700-p33", Native.CLEARTYPE_NATURAL_QUALITY, Native.FW_BOLD, 33),
            ("q5-w600-p32", Native.CLEARTYPE_QUALITY, Native.FW_SEMIBOLD, 32),
            ("q4-w700-p32", Native.ANTIALIASED_QUALITY, Native.FW_BOLD, 32),
            ("q5-w800-p33", Native.CLEARTYPE_QUALITY, 800, 33),
        };
        const int rowH = 84;
        const string text = "酷态科 10 号 Ultra";
        using var surf = Surface.Create(800, rowH * combos.Length);
        if (surf is null) return 2;
        Graphics g = surf.G;
        g.Clear(Color.FromArgb(34, 38, 45));
        for (int i = 0; i < combos.Length; i++)
        {
            var (label, quality, weight, px) = combos[i];
            using var font = GdiFont.CreateEx("Microsoft YaHei UI", px, weight, quality);
            GdiText.Draw(g, text, font, Color.FromArgb(236, 239, 243),
                new Rectangle(40, i * rowH, 720, rowH), TextAnchor.Left);
            LogSink.Write("[ink-probe] row=" + i + " " + label + " h=" + font.PixelHeight);
        }
        using var bmp = surf.ToBitmap();
        bmp.Save(@"D:\dsh projects\cuktech-ultra-tray\docs\tmp-ink.png", System.Drawing.Imaging.ImageFormat.Png);
        return 0;
    }

    /// <summary>--alpha-probe：验证 GDI+ 半透明填充在屏幕兼容 DDB 上的真实混合结果。</summary>
    private static int DiagAlpha()
    {
        int[] alphas = { 10, 18, 34, 60, 70 };
        var bg = Color.FromArgb(32, 36, 43);
        int w = 240, rowH = 48;

        using var surf = Surface.Create(w, rowH * alphas.Length);
        if (surf is null) return 2;
        Graphics sg = surf.G;
        sg.Clear(bg);
        for (int i = 0; i < alphas.Length; i++)
        {
            using var b = new SolidBrush(Color.FromArgb(alphas[i], 255, 255, 255));
            sg.FillRectangle(b, 8, i * rowH + 8, w - 16, rowH - 16);
            // 页签实际用的是 RoundRect 路径，一并试
            using var path = RoundRectPath(new Rectangle(120, i * rowH + 8, 100, rowH - 16), (rowH - 16) / 2f);
            sg.FillPath(b, path);
        }
        sg.Flush();
        using var surfBmp = surf.ToBitmap();

        using var refBmp = new System.Drawing.Bitmap(w, rowH * alphas.Length, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (Graphics rg = System.Drawing.Graphics.FromImage(refBmp))
        {
            rg.Clear(bg);
            for (int i = 0; i < alphas.Length; i++)
            {
                using var b = new SolidBrush(Color.FromArgb(alphas[i], 255, 255, 255));
                rg.FillRectangle(b, 8, i * rowH + 8, w - 16, rowH - 16);
            }
            rg.Flush();
        }

        for (int i = 0; i < alphas.Length; i++)
        {
            var a1 = surfBmp.GetPixel(40, i * rowH + 24);
            var a2 = refBmp.GetPixel(40, i * rowH + 24);
            var a3 = surfBmp.GetPixel(160, i * rowH + 24);
            LogSink.Write("[alpha-probe] a=" + alphas[i]
                + " ddb=" + a1.R + "," + a1.G + "," + a1.B
                + " gdi+=" + a2.R + "," + a2.G + "," + a2.B
                + " ddb-path=" + a3.R + "," + a3.G + "," + a3.B);
        }
        return 0;
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundRectPath(Rectangle r, float radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        float d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>--render-demo 用的假数据：C1 4.0 W + C3 2.0 W = 总 6.0 W，与 docs\shot-panel-live.png 那张真机截图同一组数，
    /// 免得宣传视频里同一程序前后出现两套读数；控制页另给一个已断电的口。</summary>
    private static Snapshot DemoSnapshot(PanelWindow.Tab tab, bool merged = false)
    {
        var snap = new Snapshot
        {
            Connected = true,
            Status = "已连接",
            Firmware = "2.1.2_0073",
            At = new DateTime(2026, 11, 23, 20, 35, 54),   // 跟 docs\shot-panel-live.png 的页脚一致
            SceneMode = 3,
        };

        var c1 = snap.Ports[0];
        c1.HasData = true; c1.Idle = false; c1.Enabled = true;
        c1.Volts = 20.1; c1.Amps = 0.20; c1.Watts = 4.0; c1.State = 0x01;

        var c2 = snap.Ports[1];
        c2.HasData = true; c2.Idle = true; c2.State = 0x00;
        c2.Enabled = tab != PanelWindow.Tab.Control;   // 控制页演一个「已断电」的口

        var c3 = snap.Ports[2];
        c3.HasData = true; c3.Idle = false; c3.Enabled = true;
        c3.Volts = 5.1; c3.Amps = 0.40; c3.Watts = 2.0; c3.State = 0x01;

        var a = snap.Ports[3];
        a.HasData = true; a.Idle = true; a.State = 0x00;

        if (merged)
        {
            // issue #1 的那种情形：C3 与 A 共用一路功率计，C3 报 state=0x11 且带着合计值，
            // A 那边固件按「空闲」报（0x00）。界面应该显示「C3+A 5.1V · 0.40A · 2.0W」+ A 行「并入 C3+A」。
            c3.Watts = 2.0; c3.State = 0x11;
            a.Idle = true; a.State = 0x00;
        }

        return snap;
    }

    internal static void RunLoop()
    {
        while (true)
        {
            int r = Native.GetMessageW(out var msg, IntPtr.Zero, 0, 0);
            if (r == 0 || r == -1) break;
            Native.TranslateMessage(ref msg);
            Native.DispatchMessageW(ref msg);
        }
    }
}