using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MayhemTranslatorMac;

internal sealed class MacSpeechService : IDisposable
{
    private readonly object _gate = new();
    private Process? _activeProcess;

    public bool IsSupported => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

    public List<string> GetInstalledVoices()
    {
        var englishVoices = new List<string>();
        var otherVoices = new List<string>();

        if (!IsSupported)
        {
            return new List<string> { "Samantha (macOS)", "Daniel (macOS)", "Alex (macOS)" };
        }

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "/usr/bin/say",
                    Arguments = "-v ?",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                }
            };
            proc.Start();
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int hashIdx = line.IndexOf('#');
                string meta = hashIdx >= 0 ? line[..hashIdx].TrimEnd() : line.TrimEnd();
                if (string.IsNullOrWhiteSpace(meta))
                    continue;

                int lastSpace = meta.LastIndexOf(' ');
                if (lastSpace <= 0)
                    continue;

                string locale = meta[(lastSpace + 1)..].Trim();
                string voiceName = meta[..lastSpace].Trim();
                if (string.IsNullOrWhiteSpace(voiceName) || !seen.Add(voiceName))
                    continue;

                if (locale.StartsWith("en_", StringComparison.OrdinalIgnoreCase) ||
                    locale.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
                {
                    englishVoices.Add(voiceName);
                }
                else
                {
                    otherVoices.Add(voiceName);
                }
            }
        }
        catch
        {
            // Fall back to system default voice
        }

        var combined = new List<string>(englishVoices.Count + otherVoices.Count);
        combined.AddRange(englishVoices);
        combined.AddRange(otherVoices);

        if (combined.Count == 0)
            combined.Add("Samantha");

        return combined;
    }

    public void Speak(string text, string? voiceName, int wordsPerMinute)
    {
        if (!IsSupported || string.IsNullOrWhiteSpace(text))
            return;

        Cancel();

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/usr/bin/say",
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            if (!string.IsNullOrWhiteSpace(voiceName))
            {
                psi.ArgumentList.Add("-v");
                psi.ArgumentList.Add(voiceName);
            }

            psi.ArgumentList.Add("-r");
            psi.ArgumentList.Add(Math.Clamp(wordsPerMinute, 120, 320).ToString());
            psi.ArgumentList.Add(text);

            var proc = Process.Start(psi);
            lock (_gate)
            {
                _activeProcess = proc;
            }
        }
        catch
        {
            // Ignore speech execution errors
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            if (_activeProcess is null)
                return;

            try
            {
                if (!_activeProcess.HasExited)
                    _activeProcess.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore if already exited
            }
            finally
            {
                _activeProcess.Dispose();
                _activeProcess = null;
            }
        }
    }

    public void Dispose() => Cancel();
}
