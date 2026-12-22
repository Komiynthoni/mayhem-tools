using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace IntersToolsMac;

internal sealed record UpdateInfo(
    string TagName,
    Version Version,
    string DownloadUrl,
    string ReleaseUrl,
    string Notes);

internal static class UpdateService
{
    private const string ReleasesApiUrl = "https://api.github.com/repos/Komiynthoni/mayhem-tools/releases";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("IntersTools-macOS");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<UpdateInfo?> CheckForUpdateAsync(Version currentVersion)
    {
        try
        {
            using var response = await Http.GetAsync(ReleasesApiUrl);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            UpdateInfo? best = null;

            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
                    continue;
                if (release.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean())
                    continue;

                string tag = release.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
                if (!TryParseTagVersion(tag, out var version) || version <= currentVersion)
                    continue;

                string? downloadUrl = null;
                if (release.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assetsProp.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                            name.Contains("mac", StringComparison.OrdinalIgnoreCase))
                        {
                            downloadUrl = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                            break;
                        }
                    }
                }

                if (string.IsNullOrEmpty(downloadUrl))
                    continue;

                string releaseUrl = release.TryGetProperty("html_url", out var htmlProp)
                    ? htmlProp.GetString() ?? "https://github.com/Komiynthoni/mayhem-tools/releases"
                    : "https://github.com/Komiynthoni/mayhem-tools/releases";

                string notes = release.TryGetProperty("body", out var bodyProp)
                    ? (bodyProp.GetString() ?? "").Trim()
                    : "";

                if (best is null || version > best.Version)
                    best = new UpdateInfo(tag, version, downloadUrl, releaseUrl, notes);
            }

            return best;
        }
        catch
        {
            return null;
        }
    }

    public static async Task DownloadAndInstallAsync(UpdateInfo update, IProgress<int>? progress = null)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            throw new PlatformNotSupportedException("Self-update is only supported on macOS.");

        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"IntersToolsUpdate-{update.TagName}");
        string zipPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"IntersTools-{update.TagName}.zip");
        string scriptPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "interstools_apply_update.sh");

        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
        Directory.CreateDirectory(tempDir);

        using (var downloadClient = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
        {
            downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("IntersTools-macOS");
            using var resp = await downloadClient.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();

            long? totalBytes = resp.Content.Headers.ContentLength;
            await using var input = await resp.Content.ReadAsStreamAsync();
            await using var output = File.Create(zipPath);

            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read));
                received += read;
                if (totalBytes is > 0)
                    progress?.Report((int)Math.Clamp(received * 100 / totalBytes.Value, 0, 100));
            }
        }

        progress?.Report(100);

        // Extract with macOS ditto to preserve bundle metadata/permissions
        using (var unzip = Process.Start(new ProcessStartInfo
        {
            FileName = "/usr/bin/ditto",
            ArgumentList = { "-x", "-k", zipPath, tempDir },
            UseShellExecute = false,
            CreateNoWindow = true,
        }))
        {
            if (unzip is not null)
                await unzip.WaitForExitAsync();
        }

        string? extractedApp = Directory.GetDirectories(tempDir, "*.app").FirstOrDefault();
        string? currentBundle = FindEnclosingAppBundle(Environment.ProcessPath);

        if (!string.IsNullOrEmpty(currentBundle) && !string.IsNullOrEmpty(extractedApp) && Directory.Exists(extractedApp))
        {
            string escapedCurrent = currentBundle.Replace("'", "'\\''");
            string escapedNew = extractedApp.Replace("'", "'\\''");
            string escapedZip = zipPath.Replace("'", "'\\''");
            string escapedTemp = tempDir.Replace("'", "'\\''");

            string script = $"""
                #!/bin/sh
                sleep 2
                rm -rf '{escapedCurrent}'
                mv '{escapedNew}' '{escapedCurrent}'
                xattr -cr '{escapedCurrent}' 2>/dev/null || true
                rm -f '{escapedZip}'
                rm -rf '{escapedTemp}'
                open '{escapedCurrent}'
                rm -f "$0"
                """;

            await File.WriteAllTextAsync(scriptPath, script);

            Process.Start(new ProcessStartInfo
            {
                FileName = "/bin/sh",
                ArgumentList = { scriptPath },
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        else
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "/usr/bin/open",
                ArgumentList = { tempDir },
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
    }

    private static string? FindEnclosingAppBundle(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath))
            return null;

        var dir = Directory.GetParent(exePath);
        while (dir is not null)
        {
            if (dir.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    private static bool TryParseTagVersion(string tag, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(tag))
            return false;

        string cleaned = tag.TrimStart('v', 'V');
        int dash = cleaned.IndexOf('-');
        if (dash >= 0)
            cleaned = cleaned[..dash];

        return Version.TryParse(cleaned, out version!);
    }
}
