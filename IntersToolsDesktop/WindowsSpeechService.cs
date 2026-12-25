using System.IO;
using System.Media;
using System.Speech.Synthesis;
using Windows.Media.SpeechSynthesis;
using WinRtSynthesizer = Windows.Media.SpeechSynthesis.SpeechSynthesizer;
using SapiSynthesizer = System.Speech.Synthesis.SpeechSynthesizer;

namespace IntersToolsDesktop;

internal sealed class WindowsSpeechService : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, VoiceInformation> _oneCoreVoices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _sapiVoices = new(StringComparer.OrdinalIgnoreCase);

    private WinRtSynthesizer? _winRtSynth;
    private SapiSynthesizer? _sapiSynth;
    private SoundPlayer? _player;
    private MemoryStream? _activeStream;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public bool IsAvailable => _oneCoreVoices.Count > 0 || _sapiVoices.Count > 0;

    public WindowsSpeechService()
    {
        try
        {
            _winRtSynth = new WinRtSynthesizer();
        }
        catch
        {
            _winRtSynth = null;
        }

        try
        {
            _sapiSynth = new SapiSynthesizer();
            _sapiSynth.SetOutputToDefaultAudioDevice();
        }
        catch
        {
            _sapiSynth = null;
        }

        RefreshVoices();
    }

    public List<string> RefreshVoices()
    {
        var english = new List<string>();
        var other = new List<string>();

        lock (_gate)
        {
            _oneCoreVoices.Clear();
            _sapiVoices.Clear();

            var seenBaseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_winRtSynth is not null)
            {
                try
                {
                    foreach (var voice in WinRtSynthesizer.AllVoices)
                    {
                        string displayName = voice.DisplayName.Trim();
                        if (string.IsNullOrEmpty(displayName) || _oneCoreVoices.ContainsKey(displayName))
                            continue;

                        _oneCoreVoices[displayName] = voice;
                        seenBaseNames.Add(NormalizeVoiceName(displayName));

                        if (voice.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                            english.Add(displayName);
                        else
                            other.Add(displayName);
                    }
                }
                catch
                {
                    // Fall back to SAPI5 voices
                }
            }

            if (_sapiSynth is not null)
            {
                try
                {
                    foreach (var installed in _sapiSynth.GetInstalledVoices().Where(v => v.Enabled))
                    {
                        string name = installed.VoiceInfo.Name.Trim();
                        if (string.IsNullOrEmpty(name))
                            continue;

                        // Skip SAPI5 Desktop duplicates when the OneCore version is already listed
                        if (seenBaseNames.Contains(NormalizeVoiceName(name)))
                            continue;

                        if (_sapiVoices.Add(name))
                        {
                            if (installed.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase))
                                english.Add(name);
                            else
                                other.Add(name);
                        }
                    }
                }
                catch
                {
                    // Ignore SAPI5 enumeration errors
                }
            }
        }

        english.Sort(StringComparer.OrdinalIgnoreCase);
        other.Sort(StringComparer.OrdinalIgnoreCase);
        english.AddRange(other);
        return english;
    }

    public string? ResolveVoiceName(string? savedVoice, IReadOnlyList<string> available)
    {
        if (available.Count == 0)
            return null;

        if (!string.IsNullOrWhiteSpace(savedVoice))
        {
            if (available.Contains(savedVoice))
                return savedVoice;

            string normalized = NormalizeVoiceName(savedVoice);
            string? migrated = available.FirstOrDefault(v =>
                NormalizeVoiceName(v).Equals(normalized, StringComparison.OrdinalIgnoreCase));
            if (migrated is not null)
                return migrated;
        }

        return available[0];
    }

    public void Speak(string text, string? voiceName, int rate, int volume)
    {
        if (string.IsNullOrWhiteSpace(text) || _disposed)
            return;

        VoiceInformation? oneCoreVoice = null;
        string? sapiVoice = null;
        CancellationToken token;

        lock (_gate)
        {
            StopLocked();
            _cts = new CancellationTokenSource();
            token = _cts.Token;

            if (!string.IsNullOrWhiteSpace(voiceName))
            {
                if (_oneCoreVoices.TryGetValue(voiceName, out var foundOneCore))
                {
                    oneCoreVoice = foundOneCore;
                }
                else if (_sapiVoices.Contains(voiceName))
                {
                    sapiVoice = voiceName;
                }
                else
                {
                    string norm = NormalizeVoiceName(voiceName);
                    oneCoreVoice = _oneCoreVoices
                        .FirstOrDefault(kv => NormalizeVoiceName(kv.Key).Equals(norm, StringComparison.OrdinalIgnoreCase))
                        .Value;
                }
            }

            if (oneCoreVoice is null && sapiVoice is null && _oneCoreVoices.Count > 0)
                oneCoreVoice = _oneCoreVoices.Values.First();
        }

        if (oneCoreVoice is not null && _winRtSynth is not null)
        {
            _ = SpeakOneCoreAsync(text, oneCoreVoice, rate, volume, token);
            return;
        }

        if (_sapiSynth is not null)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(sapiVoice))
                    _sapiSynth.SelectVoice(sapiVoice);
                _sapiSynth.Rate = Math.Clamp(rate, -10, 10);
                _sapiSynth.Volume = Math.Clamp(volume, 0, 100);
                _sapiSynth.SpeakAsyncCancelAll();
                _sapiSynth.SpeakAsync(text);
            }
            catch
            {
                // Ignore audio device errors
            }
        }
    }

    private async Task SpeakOneCoreAsync(string text, VoiceInformation voice, int rate, int volume, CancellationToken token)
    {
        try
        {
            byte[] wavBytes;
            using (var synth = new WinRtSynthesizer())
            {
                synth.Voice = voice;
                synth.Options.SpeakingRate = Math.Clamp(1.0 + (rate * 0.14), 0.5, 2.2);

                using var speechStream = await synth.SynthesizeTextToStreamAsync(text).AsTask(token);
                if (token.IsCancellationRequested)
                    return;

                using var netStream = speechStream.AsStreamForRead();
                using var ms = new MemoryStream();
                await netStream.CopyToAsync(ms, token);
                wavBytes = ms.ToArray();
            }

            if (token.IsCancellationRequested || wavBytes.Length < 44)
                return;

            double gain = Math.Clamp(volume / 100.0, 0.0, 1.0);
            if (gain < 0.999)
                ScalePcm16WavInPlace(wavBytes, gain);

            lock (_gate)
            {
                if (token.IsCancellationRequested || _disposed)
                    return;

                _player?.Stop();
                _player?.Dispose();
                _activeStream?.Dispose();

                _activeStream = new MemoryStream(wavBytes, writable: false);
                _player = new SoundPlayer(_activeStream);
                _player.Play();
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced by newer speech request
        }
        catch
        {
            // Fall back to SAPI5 if WinRT synthesis fails on an older system
            if (!token.IsCancellationRequested && _sapiSynth is not null)
            {
                try
                {
                    _sapiSynth.Rate = Math.Clamp(rate, -10, 10);
                    _sapiSynth.Volume = Math.Clamp(volume, 0, 100);
                    _sapiSynth.SpeakAsyncCancelAll();
                    _sapiSynth.SpeakAsync(text);
                }
                catch
                {
                    // Ignore
                }
            }
        }
    }

    private static void ScalePcm16WavInPlace(byte[] wav, double gain)
    {
        // Standard RIFF/WAVE PCM 16-bit scaling: locate the "data" subchunk
        int pos = 12;
        while (pos + 8 <= wav.Length)
        {
            bool isData = wav[pos] == (byte)'d' && wav[pos + 1] == (byte)'a' &&
                          wav[pos + 2] == (byte)'t' && wav[pos + 3] == (byte)'a';
            int chunkSize = BitConverter.ToInt32(wav, pos + 4);
            int dataStart = pos + 8;

            if (isData)
            {
                int dataEnd = Math.Min(wav.Length, dataStart + Math.Max(0, chunkSize));
                for (int i = dataStart; i + 1 < dataEnd; i += 2)
                {
                    short sample = (short)(wav[i] | (wav[i + 1] << 8));
                    int scaled = (int)Math.Round(sample * gain);
                    short clamped = (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
                    wav[i] = (byte)(clamped & 0xFF);
                    wav[i + 1] = (byte)((clamped >> 8) & 0xFF);
                }
                return;
            }

            if (chunkSize < 0)
                return;
            pos = dataStart + chunkSize + (chunkSize & 1);
        }
    }

    private static string NormalizeVoiceName(string name)
    {
        string trimmed = name.Trim();
        if (trimmed.EndsWith(" Desktop", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^" Desktop".Length].Trim();
        return trimmed;
    }

    public void Cancel()
    {
        lock (_gate)
        {
            StopLocked();
        }
    }

    private void StopLocked()
    {
        try
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }
        catch { }
        _cts = null;

        try
        {
            _player?.Stop();
            _player?.Dispose();
        }
        catch { }
        _player = null;

        try
        {
            _activeStream?.Dispose();
        }
        catch { }
        _activeStream = null;

        try
        {
            _sapiSynth?.SpeakAsyncCancelAll();
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            StopLocked();

            try { _winRtSynth?.Dispose(); } catch { }
            try { _sapiSynth?.Dispose(); } catch { }
            _winRtSynth = null;
            _sapiSynth = null;
        }
    }
}
