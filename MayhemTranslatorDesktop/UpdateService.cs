using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace MayhemTranslatorDesktop;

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
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MayhemTranslator-Windows");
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
                if (tag.Contains("macos", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!TryParseTagVersion(tag, out var version) || version <= currentVersion)
                    continue;

                string? downloadUrl = null;
                if (release.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assetsProp.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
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
        string? currentExe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(currentExe) || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Cannot locate current executable path.");

        string tempExe = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"MayhemTranslator-{update.TagName}.exe");
        string scriptPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mayhem_apply_update.cmd");

        using (var downloadClient = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
        {
            downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("MayhemTranslator-Windows");
            using var resp = await downloadClient.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();

            long? totalBytes = resp.Content.Headers.ContentLength;
            await using var input = await resp.Content.ReadAsStreamAsync();
            await using var output = File.Create(tempExe);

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

        string script = $"""
            @echo off
            timeout /t 2 /nobreak >nul
            :retry
            move /y "{tempExe}" "{currentExe}" >nul 2>&1
            if errorlevel 1 (
                timeout /t 1 /nobreak >nul
                goto retry
            )
            start "" "{currentExe}"
            del "%~f0"
            """;

        await File.WriteAllTextAsync(scriptPath, script);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{scriptPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
        });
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
