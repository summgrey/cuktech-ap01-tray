using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace CuktechTray;

/// <summary>
/// 落地在磁盘上的秘密（issue #11 中危）：settings.json 里每台充电器的 12 字节 token，
/// session.json 里的 ssecurity / service_token。以前两样都是「明文 + 放在 exe 同目录」——
/// 绿色版一般就放在 D:\KTK 这种人人都能读的地方，同一台机器上别的用户、或者随手把文件夹
/// 发给别人，密钥就跟着走了。这里做两件事：
///
/// ① 会话文件搬到 <c>%LOCALAPPDATA%\CuktechTray\session.json</c>（用户配置目录，默认 ACL 就只有本人能读），
///    旧版本留在 exe 旁边的那份在启动时搬过去、删掉；
/// ② 写完把文件 ACL 收紧成「只有当前用户」：去掉继承，只加一条当前用户的 ACE。
///    配置文件被拷到别的机器/别的目录时 ACL 会跟着丢，这一点在文档里写明。
///
/// 全部是尽力而为：任何一步失败只记一行日志，绝不影响程序运行（只读目录、FAT32、组策略限制都可能失败）。
/// </summary>
internal static class SecretFile
{
    private const string Tag = "[secret]";
    private static bool _warned;

    /// <summary>登录会话（含 ssecurity / service_token）的落点。</summary>
    public static string SessionPath()
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuktechTray");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "session.json");
        }
        catch
        {
            // 极端情况（没有用户配置目录）退回 exe 同目录，至少功能还能用
            return Path.Combine(AppContext.BaseDirectory, "session.json");
        }
    }

    /// <summary>把老版本留在 exe 旁边的 session.json 搬进用户目录（并删掉那份明文副本）。</summary>
    public static void MigrateLegacySession()
    {
        try
        {
            string legacy = Path.Combine(AppContext.BaseDirectory, "session.json");
            if (!File.Exists(legacy)) return;

            string target = SessionPath();
            if (!string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                // 两边都有的时候取更新的那份：用户可能已经在 0.6.2 之后重新扫过一次码，
                // 而 exe 旁边那份是升级前留下的旧会话，拿旧的覆盖新的会把人踢下线。
                bool take = !File.Exists(target)
                            || File.GetLastWriteTimeUtc(legacy) > File.GetLastWriteTimeUtc(target);
                if (take) File.Copy(legacy, target, overwrite: true);
                File.Delete(legacy);
                LogSink.Write(Tag + " 旧的 session.json 已搬到 " + target + "，exe 旁边那份删掉了"
                              + (take ? "" : "（新位置那份更新，保留它）"));
            }
            Harden(target);
        }
        catch (Exception ex)
        {
            Warn("搬迁 session.json 失败: " + ex.Message);
        }
    }

    /// <summary>
    /// 收紧权限：去掉继承、只留一条「当前用户完全控制」。
    /// 只包 best effort —— 失败过一次就不再刷日志。
    /// </summary>
    public static void Harden(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            using var me = WindowsIdentity.GetCurrent();
            var sid = me.User;
            if (sid is null) return;

            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(sec);
        }
        catch (Exception ex)
        {
            Warn("收紧 " + SafeName(path) + " 的权限失败（不影响使用）: " + ex.Message);
        }
    }

    /// <summary>目录也跟着收紧：只给当前用户。日志目录也用它（日志里会带设备 MAC）。</summary>
    public static void HardenDirectory(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            using var me = WindowsIdentity.GetCurrent();
            var sid = me.User;
            if (sid is null) return;

            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(dir).SetAccessControl(sec);
        }
        catch (Exception ex)
        {
            Warn("收紧目录 " + SafeName(dir) + " 的权限失败（不影响使用）: " + ex.Message);
        }
    }

    private static string SafeName(string path)
    {
        try { return Path.GetFileName(path); } catch { return "文件"; }
    }

    private static void Warn(string message)
    {
        if (_warned) return;
        _warned = true;
        LogSink.Write(Tag + " " + message);
    }
}
