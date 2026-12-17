using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace StealYourVoice;

/// <summary>
/// Self-updater: checks GitHub Releases, downloads the new exe next to the current one,
/// then swaps them (a running exe can be renamed on Windows) and restarts.
/// </summary>
public sealed class Updater
{
    private const string Api = "https://api.github.com/repos/SevereClaw/StealYourVoice/releases/latest";
    private const string AssetName = "StealYourVoice.exe";
    private const string ZipName = "StealYourVoice-win-x64.zip";

    private static readonly HttpClient Http = CreateClient();

    public static Version Current =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    public Version? Latest { get; private set; }
    public string? ReleaseUrl { get; private set; }
    /// <summary>"What's new" of the latest release (its body on GitHub), cleaned of Markdown. Null if empty.</summary>
    public string? Notes { get; private set; }
    public bool Ready => _downloadedPath != null && File.Exists(_downloadedPath);

    private string? _downloadedPath;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("StealYourVoice-Updater");
        return c;
    }

    private static string ExePath => Environment.ProcessPath ?? "";

    /// <summary>Remove leftovers of the previous update.</summary>
    public static void CleanupOld()
    {
        var old = ExePath + ".old";
        for (int i = 0; i < 10; i++)
        {
            try { if (File.Exists(old)) File.Delete(old); return; }
            catch { System.Threading.Thread.Sleep(300); }
        }
    }

    /// <summary>Checks for a newer release and downloads it. Returns true if an update is ready to apply.</summary>
    public async Task<bool> CheckAndDownloadAsync(IProgress<int>? progress = null)
    {
        Latest = null;
        try
        {
            if (string.IsNullOrEmpty(ExePath) || !ExePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return false;

            using var doc = JsonDocument.Parse(await Http.GetStringAsync(Api));
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            ReleaseUrl = root.TryGetProperty("html_url", out var hu) ? hu.GetString() : null;
            Notes = root.TryGetProperty("body", out var bd) && bd.ValueKind == JsonValueKind.String ? CleanNotes(bd.GetString()) : null;
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return false;
            Latest = latest;
            if (Normalize(latest) <= Normalize(Current)) return false;

            // prefer the zip: the exe inside is the same, but the download is less than half the size
            string? url = null, zipUrl = null, hash = null, zipHash = null;
            long size = 0, zipSize = 0;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString();
                if (name == AssetName)
                {
                    url = a.GetProperty("browser_download_url").GetString();
                    size = a.GetProperty("size").GetInt64();
                    hash = Sha256Of(a);
                }
                else if (name == ZipName)
                {
                    zipUrl = a.GetProperty("browser_download_url").GetString();
                    zipSize = a.GetProperty("size").GetInt64();
                    zipHash = Sha256Of(a);
                }
            }
            if (url == null && zipUrl == null) return false;

            var target = ExePath + ".new";
            bool viaZip = zipUrl != null;
            var file = viaZip ? ExePath + ".new.zip" : target;
            long expect = viaZip ? zipSize : size;
            string? expectHash = viaZip ? zipHash : hash;

            using (var resp = await Http.GetAsync(viaZip ? zipUrl : url, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(file);
                var buf = new byte[81920];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    done += n;
                    if (expect > 0) progress?.Report((int)(done * 100 / expect));
                }
            }

            if (expect > 0 && new FileInfo(file).Length != expect)
            {
                Log.Warn($"обновление v{latest}: скачалось {new FileInfo(file).Length} байт вместо {expect}, пропускаю");
                File.Delete(file);
                return false;
            }

            // GitHub computes a SHA-256 of every release file: the download must match it byte for byte
            if (expectHash != null)
            {
                string got;
                await using (var fs = File.OpenRead(file))
                    got = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs)).ToLowerInvariant();
                if (got != expectHash)
                {
                    Log.Warn($"обновление v{latest}: SHA-256 не совпал (ждал {expectHash}, получил {got}), файл удалён");
                    File.Delete(file);
                    return false;
                }
            }
            else Log.Warn($"обновление v{latest}: у релиза нет SHA-256, проверяю только размер");

            if (viaZip)
            {
                try
                {
                    using (var zip = System.IO.Compression.ZipFile.OpenRead(file))
                    {
                        var entry = zip.GetEntry(AssetName);
                        if (entry == null) return false;
                        System.IO.Compression.ZipFileExtensions.ExtractToFile(entry, target, true);
                        if (new FileInfo(target).Length != entry.Length) { File.Delete(target); return false; }
                    }
                }
                finally { try { File.Delete(file); } catch { /* ignore */ } }
            }

            _downloadedPath = target;
            Log.Info($"скачано обновление v{latest}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"проверка обновлений не удалась: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Swap executables and start the new one. Returns false if it could not (e.g. no write access).</summary>
    public bool ApplyAndRestart()
    {
        if (!Ready) return false;
        var exe = ExePath;
        var old = exe + ".old";
        try
        {
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try
            {
                File.Move(_downloadedPath!, exe);
            }
            catch
            {
                File.Move(old, exe); // roll back
                throw;
            }

            Process.Start(new ProcessStartInfo(exe, "--updated") { UseShellExecute = false });
            Log.Info($"обновляюсь до v{Latest}, перезапуск");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("не удалось установить обновление", ex);
            return false;
        }
    }

    /// <summary>The asset's "digest" field ("sha256:abc…") → lowercase hex, or null if GitHub didn't give one.</summary>
    private static string? Sha256Of(JsonElement asset)
    {
        if (!asset.TryGetProperty("digest", out var d) || d.ValueKind != JsonValueKind.String) return null;
        var v = d.GetString() ?? "";
        if (!v.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
        var hex = v[7..].Trim().ToLowerInvariant();
        return hex.Length == 64 ? hex : null;
    }

    /// <summary>Release body → plain lines for a tooltip: no headings marks, "- " becomes "• ", no auto-generated footer.</summary>
    private static string? CleanNotes(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var sb = new System.Text.StringBuilder();
        foreach (var raw in body.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("**Full Changelog**") || line.StartsWith("<!--")) continue;
            if (line.StartsWith("#")) line = line.TrimStart('#').Trim();
            if (line.StartsWith("- ") || line.StartsWith("* ")) line = "• " + line[2..];
            line = line.Replace("**", "").Replace("`", "");
            if (line.Length == 0 && (sb.Length == 0 || sb.ToString().EndsWith("\n\n"))) continue;
            sb.Append(line).Append('\n');
        }
        var text = sb.ToString().Trim();
        if (text.Length > 900) text = text[..900].TrimEnd() + "…";
        return text.Length == 0 ? null : text;
    }

    private static Version Normalize(Version v) =>
        new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));
}
