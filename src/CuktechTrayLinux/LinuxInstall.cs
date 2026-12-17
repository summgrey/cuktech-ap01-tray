namespace CuktechTrayLinux;

/// <summary>
/// 装到当前用户目录，不写 /usr，不需要 root。对应 Windows「安装到本机」。
/// </summary>
internal static class LinuxInstall
{
    public static string DataHome =>
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d
            ? d
            : Path.Combine(Home, ".local", "share");

    public static string ConfigHome =>
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c
            ? c
            : Path.Combine(Home, ".config");

    public static string InstallRoot => Path.Combine(DataHome, "CuktechTray");
    public static string InstallAppDir => Path.Combine(InstallRoot, "app");
    public static string IconPath => Path.Combine(InstallRoot, "icon.png");
    public static string ApplicationsDir => Path.Combine(DataHome, "applications");
    public static string DesktopPath => Path.Combine(ApplicationsDir, "cuktech-tray.desktop");
    public static string AutostartPath => Path.Combine(ConfigHome, "autostart", "cuktech-tray.desktop");

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static bool IsInstalledHere
    {
        get
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath);
            if (string.IsNullOrEmpty(dir)) return false;
            return string.Equals(Path.GetFullPath(dir), Path.GetFullPath(InstallAppDir), StringComparison.Ordinal);
        }
    }

    public static string Install(bool autostart)
    {
        var src = Path.GetDirectoryName(Environment.ProcessPath)
            ?? throw new InvalidOperationException("找不到正在运行的程序目录");
        Directory.CreateDirectory(InstallAppDir);
        if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(InstallAppDir), StringComparison.Ordinal))
            CopyTree(src, InstallAppDir);
        WriteIcon();
        var exe = Path.Combine(InstallAppDir, "CuktechTray");
        if (!File.Exists(exe)) exe = Environment.ProcessPath ?? exe;
        Directory.CreateDirectory(ApplicationsDir);
        File.WriteAllText(DesktopPath, DesktopText(exe, IconPath));
        if (autostart) SetAutostart(true, exe);
        try { File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute); }
        catch { /* 有的文件系统没有 unix 模式 */ }
        return InstallAppDir;
    }

    public static void Uninstall()
    {
        TryDelete(DesktopPath);
        TryDelete(AutostartPath);
        if (Directory.Exists(InstallRoot))
        {
            try { Directory.Delete(InstallRoot, true); }
            catch (Exception ex) { throw new InvalidOperationException("删不掉 " + InstallRoot + "：" + ex.Message, ex); }
        }
    }

    public static void SetAutostart(bool enabled, string? exe = null)
    {
        if (!enabled)
        {
            TryDelete(AutostartPath);
            return;
        }
        exe ??= Environment.ProcessPath ?? "";
        if (exe.Length == 0) return;
        WriteIcon();
        Directory.CreateDirectory(Path.GetDirectoryName(AutostartPath)!);
        var text = DesktopText(exe, File.Exists(IconPath) ? IconPath : "");
        text += "X-GNOME-Autostart-enabled=true\n";
        File.WriteAllText(AutostartPath, text);
    }

    public static bool AutostartExists() => File.Exists(AutostartPath);

    public static string DesktopText(string exe, string icon)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("[Desktop Entry]");
        sb.AppendLine("Type=Application");
        sb.AppendLine("Version=1.0");
        sb.AppendLine("Name=酷态科托盘功率表");
        sb.AppendLine("GenericName=CUKTECH Tray");
        sb.AppendLine("Comment=蓝牙直连酷态科 10 号 Ultra，在托盘和桌面上看四口功率");
        sb.Append("Exec=").AppendLine(Quote(exe));
        if (icon.Length > 0) sb.Append("Icon=").AppendLine(icon);
        sb.AppendLine("Terminal=false");
        sb.AppendLine("Categories=Utility;");
        sb.AppendLine("StartupNotify=false");
        return sb.ToString();
    }

    public static string Quote(string path)
        => path.IndexOfAny(new[] { ' ', '\t', '"', '\\' }) >= 0 ? "\"" + path.Replace("\"", "\\\"") + "\"" : path;

    private static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.GetFiles(src))
        {
            var name = Path.GetFileName(file);
            if (name is "settings.json" or "session.json") continue;
            if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(dst, name), true);
        }
        foreach (var dir in Directory.GetDirectories(src))
        {
            var name = Path.GetFileName(dir);
            if (name is "logs") continue;
            CopyTree(dir, Path.Combine(dst, name));
        }
        foreach (var name in new[] { "settings.json", "session.json" })
        {
            var from = Path.Combine(src, name);
            var to = Path.Combine(dst, name);
            if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to);
        }
    }

    private static void WriteIcon()
    {
        var stream = typeof(LinuxInstall).Assembly.GetManifestResourceStream("CuktechTrayLinux.Assets.tray-icon.png");
        if (stream is null) return;
        Directory.CreateDirectory(InstallRoot);
        using (stream)
        using (var file = File.Create(IconPath))
            stream.CopyTo(file);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

internal static class LinuxLaunch
{
    public static void Open(string target)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open", target) { UseShellExecute = false });
        }
        catch
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { CuktechTray.LogSink.Write("[open] " + ex.Message); }
        }
    }
}
