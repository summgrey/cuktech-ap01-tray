using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace CuktechTrayLinux;

/// <summary>
/// 只认发行版里的 Linux 包（CuktechTray-&lt;版本&gt;-linux-x64.tar.gz）。
/// 发行版的 tag 是 Windows 的号，不能拿来跟 Linux 0.1.x 比，否则会把 Windows 的 exe 当成更新。
/// 没有 SHA256 的资产不下载，和 Windows 同一条规矩。
/// </summary>
internal static class LinuxUpdate
{
    private static readonly Uri LatestApi = new("https://api.github.com/repos/Blank2007/cuktech-ultra-tray/releases/latest");

    internal readonly record struct Asset(string Name, string Url, long Size, string Sha256, Version Version);

    internal readonly record struct Check(bool Ok, string Error, Version? Latest, string ReleaseUrl, Asset? File, bool Newer);

    public static Asset? Pick(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var a in assets.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object) continue;
            string name = Str(a, "name");
            if (!name.StartsWith("CuktechTray-", StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.EndsWith("-linux-x64.tar.gz", StringComparison.OrdinalIgnoreCase)) continue;
            if (!TryVersion(name, out var version)) continue;
            string url = Str(a, "browser_download_url");
            if (url.Length == 0) continue;
            long size = a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
            string sha = Digest(a);
            if (!IsSha256(sha)) continue;
            return new Asset(name, url, size, sha, version);
        }
        return null;
    }

    public static async Task<Check> RunAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = Create(TimeSpan.FromSeconds(12));
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CuktechTray-Linux/" + LinuxVersion.Current);
            http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var resp = await http.GetAsync(LatestApi, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new Check(false, "GitHub 返回 HTTP " + (int)resp.StatusCode, null, LinuxVersion.Repo + "/releases", null, false);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            string url = root.TryGetProperty("html_url", out var u) ? (u.GetString() ?? "") : LinuxVersion.Repo + "/releases";
            string tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
            var asset = Pick(root);
            bool newer = asset is { } file && file.Version > LinuxVersion.Current;
            return new Check(true, "", asset?.Version, url.Length > 0 ? url : LinuxVersion.Repo + "/releases", asset, newer);
        }
        catch (Exception ex)
        {
            return new Check(false, ex.Message, null, LinuxVersion.Repo + "/releases", null, false);
        }
    }

    public static async Task<string> DownloadAsync(Asset asset, string dest, CancellationToken ct = default)
    {
        using var http = Create(TimeSpan.FromMinutes(5));
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CuktechTray-Linux/" + LinuxVersion.Current);
        await using var net = await http.GetStreamAsync(asset.Url, ct).ConfigureAwait(false);
        string tmp = dest + ".partial";
        await using (var file = File.Create(tmp))
        {
            await net.CopyToAsync(file, ct).ConfigureAwait(false);
        }
        var info = new FileInfo(tmp);
        if (asset.Size > 0 && info.Length != asset.Size)
        {
            File.Delete(tmp);
            throw new InvalidOperationException("字节数对不上：下到 " + info.Length + "，发布页是 " + asset.Size);
        }
        string hash;
        await using (var read = File.OpenRead(tmp))
            hash = Convert.ToHexString(await SHA256.HashDataAsync(read, ct).ConfigureAwait(false)).ToLowerInvariant();
        if (!hash.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(tmp);
            throw new InvalidOperationException("SHA256 对不上");
        }
        if (File.Exists(dest)) File.Delete(dest);
        File.Move(tmp, dest);
        return dest;
    }

    public static string Describe(Check check)
    {
        if (!check.Ok) return "这次没问成：" + check.Error;
        if (check.File is null)
            return "最新发行版还没有 Linux 包（CuktechTray-<版本>-linux-x64.tar.gz）。"
                + "检查更新不会去下 Windows 的 exe。发布页：" + check.ReleaseUrl;
        if (!check.Newer)
            return "Linux 包 " + check.File.Value.Version + " 不比这一版（" + LinuxVersion.Current + "）新。";
        return "有 Linux " + check.File.Value.Version + "（" + check.File.Value.Name + "）。";
    }

    private static HttpClient Create(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(8) };
        var proxy = Environment.GetEnvironmentVariable("https_proxy")
            ?? Environment.GetEnvironmentVariable("HTTPS_PROXY")
            ?? Environment.GetEnvironmentVariable("http_proxy")
            ?? Environment.GetEnvironmentVariable("HTTP_PROXY");
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            handler.Proxy = new WebProxy(proxy);
            handler.UseProxy = true;
        }
        else handler.UseProxy = false;
        return new HttpClient(handler) { Timeout = timeout };
    }

    private static bool TryVersion(string name, out Version version)
    {
        version = new Version(0, 0);
        const string prefix = "CuktechTray-";
        const string suffix = "-linux-x64.tar.gz";
        if (name.Length <= prefix.Length + suffix.Length) return false;
        string middle = name[prefix.Length..^suffix.Length];
        return Version.TryParse(middle, out version!);
    }

    private static string Digest(JsonElement asset)
    {
        if (!asset.TryGetProperty("digest", out var d) || d.ValueKind != JsonValueKind.String) return "";
        string raw = d.GetString() ?? "";
        int colon = raw.IndexOf(':');
        if (colon <= 0) return "";
        if (!raw[..colon].Equals("sha256", StringComparison.OrdinalIgnoreCase)) return "";
        return raw[(colon + 1)..].Trim().ToLowerInvariant();
    }

    private static bool IsSha256(string s)
    {
        if (s.Length != 64) return false;
        foreach (char c in s)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    private static string Str(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";
}

internal static class LinuxVersion
{
    public const string Repo = "https://github.com/Blank2007/cuktech-ultra-tray";

    public static Version Current
    {
        get
        {
            var v = typeof(LinuxVersion).Assembly.GetName().Version;
            if (v is null) return new Version(0, 1, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }
}
