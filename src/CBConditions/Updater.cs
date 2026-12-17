using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace CBConditions;

/// <summary>Checks GitHub Releases for a newer installer and runs it silently.</summary>
public static class Updater
{
    public const string Repo = "lewispickles/CBConditions";
    public static string RepoUrl => $"https://github.com/{Repo}";

    public record Release(Version Version, string Tag, string AssetName, string AssetUrl);

    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static async Task<Release?> CheckAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var res = await DataService.Http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return null;   // 404 = no releases yet

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;

        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) return null;
        ver = new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build));
        if (ver <= Current) return null;

        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                name.Contains("setup", StringComparison.OrdinalIgnoreCase))
            {
                return new Release(ver, tag, name, a.GetProperty("browser_download_url").GetString() ?? "");
            }
        }
        return null;
    }

    /// <summary>Downloads the installer, starts it in silent update mode and returns; the caller should then exit.</summary>
    public static async Task DownloadAndRunAsync(Release r, IProgress<double>? progress = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "CBConditions-update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Path.GetFileName(r.AssetName));

        using (var res = await DataService.Http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            res.EnsureSuccessStatusCode();
            var total = res.Content.Headers.ContentLength ?? -1;
            await using var src = await res.Content.ReadAsStreamAsync();
            await using var dst = File.Create(path);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }

        // /update=1 tells the installer to wait for us to exit and relaunch the widget afterwards.
        Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART /update=1")
        {
            UseShellExecute = true,
        });
    }
}
