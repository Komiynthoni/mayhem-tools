using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace MayhemTranslatorMac;

public partial class MainWindow : Window
{
    private const int MaxLength = 9;
    private const string AppVersion = "v1.4";
    private const string LastUpdated = "Dec 19, 2026 · 12:19 AM EST";
    private static readonly Version CurrentVersion = new(1, 4);
    private const int DefaultRateWpm = 210;

    private static readonly string SettingsPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "MayhemTranslator",
        "settings.json");

    private enum ActiveTab
    {
        Translator,
        Guide,
        Changelog,
        Disclaimer,
    }

    private sealed record CipherEntry(char Letter, string Word, string Spoken, char Digit);

    private sealed class VoiceSettings
    {
        public string? VoiceName { get; set; }
        public int RateWpm { get; set; } = DefaultRateWpm;
        public bool SoundEnabled { get; set; } = true;
    }

    private sealed class SnowFlake
    {
        public required Ellipse Shape { get; init; }
        public double X { get; set; }
        public double Y { get; set; }
        public double SpeedY { get; init; }
        public double DriftX { get; init; }
        public double Phase { get; init; }
    }

    private static readonly CipherEntry[] KeyTable =
    {
        new('A', "Alpha", "Alpha", '0'),
        new('B', "Bravo", "Bravo", '1'),
        new('C', "Charlie", "Charlie", '2'),
        new('D', "Delta", "Delta", '3'),
        new('E', "Echo", "Echo", '4'),
        new('F', "Foxtrot", "Foxtrot", '5'),
        new('G', "Golf", "Golf", '6'),
        new('H', "Hotel", "Hotel", '7'),
        new('I', "Imminent", "Imminent", '8'),
        new('J', "Juliett", "Juliet", '9'),
    };

    private static readonly Dictionary<char, char> LetterToDigit =
        KeyTable.ToDictionary(entry => entry.Letter, entry => entry.Digit);

    private static readonly double[] OpacitySteps = { 1.0, 0.88, 0.74 };

    private static readonly IBrush BgColor = SolidColorBrush.Parse("#0E131B");
    private static readonly IBrush SurfaceColor = SolidColorBrush.Parse("#EB151D29");
    private static readonly IBrush BorderDarkColor = SolidColorBrush.Parse("#273549");
    private static readonly IBrush BorderFocusColor = SolidColorBrush.Parse("#4C6B8A");
    private static readonly IBrush FilledBorderColor = SolidColorBrush.Parse("#364D68");
    private static readonly IBrush TextColor = SolidColorBrush.Parse("#F0F6FC");
    private static readonly IBrush MutedColor = SolidColorBrush.Parse("#8FA5BD");
    private static readonly IBrush DimColor = SolidColorBrush.Parse("#53677E");
    private static readonly IBrush AccentColor = SolidColorBrush.Parse("#BAE6FD");
    private static readonly IBrush OkColor = SolidColorBrush.Parse("#5EEAD4");
    private static readonly IBrush DangerColor = SolidColorBrush.Parse("#F87171");
    private static readonly IBrush OkBorderColor = new SolidColorBrush(Color.FromArgb(0x70, 0x5E, 0xEA, 0xD4));
    private static readonly FontFamily MonoFont = new("SF Mono, Menlo, Consolas, monospace");

    private readonly List<Border> _slotBorders = new();
    private readonly List<TextBlock> _slotLabels = new();
    private readonly List<Button> _keyButtons = new();
    private readonly List<SnowFlake> _snowFlakes = new();
    private readonly Random _rng = new();
    private readonly MacSpeechService _speech = new();
    private readonly List<string> _installedVoices;
    private readonly DispatcherTimer _copyResetTimer;
    private readonly DispatcherTimer _snowTimer;
    private readonly VoiceSettings _settings;

    private bool _isInitialized;
    private bool _isUpdatingInput;
    private bool _isSyncingVoiceUi;
    private bool _isDownloadingUpdate;
    private int _opacityIndex;
    private string _currentOutput = string.Empty;
    private UpdateInfo? _pendingUpdate;

    public MainWindow()
    {
        InitializeComponent();

        VersionText.Text = $"{AppVersion} · Apple Silicon · Last updated {LastUpdated}";
        _settings = LoadSettings();
        _installedVoices = _speech.GetInstalledVoices();

        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            CopyBtn.Content = "Copy";
        };

        _snowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _snowTimer.Tick += SnowTimer_Tick;

        InitVoiceUi();
        BuildSlots();
        BuildKeyGrid();
        BuildGuideMiniKey();
        SetActiveTab(ActiveTab.Translator);
        UpdateOutput();

        _isInitialized = true;

        Opened += async (_, _) =>
        {
            InitSnow();
            _snowTimer.Start();
            CodeInput.Focus();
            await CheckForUpdatesAsync(silentIfUpToDate: true);
        };

        Closed += (_, _) =>
        {
            _snowTimer.Stop();
            _speech.Dispose();
        };
    }

    private static VoiceSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<VoiceSettings>(json);
                if (loaded is not null)
                {
                    loaded.RateWpm = Math.Clamp(loaded.RateWpm, 140, 280);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults
        }
        return new VoiceSettings();
    }

    private void SaveSettings()
    {
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Ignore write errors
        }
    }

    private void InitVoiceUi()
    {
        _isSyncingVoiceUi = true;
        try
        {
            VoiceCombo.ItemsSource = _installedVoices;
            if (_installedVoices.Count > 0)
            {
                if (!string.IsNullOrEmpty(_settings.VoiceName) && _installedVoices.Contains(_settings.VoiceName))
                {
                    VoiceCombo.SelectedItem = _settings.VoiceName;
                }
                else
                {
                    string preferred = _installedVoices.FirstOrDefault(v =>
                        v.Equals("Samantha", StringComparison.OrdinalIgnoreCase)) ?? _installedVoices[0];
                    VoiceCombo.SelectedItem = preferred;
                    _settings.VoiceName = preferred;
                }
            }

            RateSlider.Value = _settings.RateWpm;
            RateValueText.Text = _settings.RateWpm.ToString();
            UpdateSoundButtonUi();
        }
        finally
        {
            _isSyncingVoiceUi = false;
        }
    }

    private void UpdateSoundButtonUi()
    {
        SoundBtn.Content = _settings.SoundEnabled ? "Sound: On" : "Sound: Off";
        SoundBtn.Foreground = _settings.SoundEnabled ? MutedColor : DimColor;
    }

    private void InitSnow()
    {
        SnowCanvas.Children.Clear();
        _snowFlakes.Clear();

        double w = Bounds.Width > 0 ? Bounds.Width : Width;
        double h = Bounds.Height > 0 ? Bounds.Height : Height;

        for (int i = 0; i < 32; i++)
        {
            double size = 1.8 + _rng.NextDouble() * 2.6;
            byte alpha = (byte)(36 + _rng.Next(64));
            var dot = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = new SolidColorBrush(Color.FromArgb(alpha, 214, 234, 252)),
                IsHitTestVisible = false,
            };

            double x = _rng.NextDouble() * w;
            double y = _rng.NextDouble() * h;
            Canvas.SetLeft(dot, x);
            Canvas.SetTop(dot, y);
            SnowCanvas.Children.Add(dot);

            _snowFlakes.Add(new SnowFlake
            {
                Shape = dot,
                X = x,
                Y = y,
                SpeedY = 0.35 + _rng.NextDouble() * 0.7,
                DriftX = (_rng.NextDouble() - 0.5) * 0.35,
                Phase = _rng.NextDouble() * Math.PI * 2,
            });
        }
    }

    private void SnowTimer_Tick(object? sender, EventArgs e)
    {
        double w = SnowCanvas.Bounds.Width > 0 ? SnowCanvas.Bounds.Width : Bounds.Width;
        double h = SnowCanvas.Bounds.Height > 0 ? SnowCanvas.Bounds.Height : Bounds.Height;

        foreach (var flake in _snowFlakes)
        {
            flake.Y += flake.SpeedY;
            flake.X += flake.DriftX + Math.Sin(flake.Y * 0.02 + flake.Phase) * 0.18;

            if (flake.Y > h + 4)
            {
                flake.Y = -4;
                flake.X = _rng.NextDouble() * w;
            }
            if (flake.X < -4) flake.X = w + 4;
            if (flake.X > w + 4) flake.X = -4;

            Canvas.SetLeft(flake.Shape, flake.X);
            Canvas.SetTop(flake.Shape, flake.Y);
        }
    }

    private void BuildSlots()
    {
        SlotsGrid.Children.Clear();
        _slotBorders.Clear();
        _slotLabels.Clear();

        for (int i = 0; i < MaxLength; i++)
        {
            var label = new TextBlock
            {
                Text = "·",
                FontFamily = MonoFont,
                FontSize = 19,
                FontWeight = FontWeight.SemiBold,
                Foreground = DimColor,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var border = new Border
            {
                Height = 44,
                Margin = new Thickness(i == 0 ? 0 : 2.5, 0, i == MaxLength - 1 ? 0 : 2.5, 0),
                Background = BgColor,
                BorderBrush = BorderDarkColor,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = label,
            };

            _slotBorders.Add(border);
            _slotLabels.Add(label);
            SlotsGrid.Children.Add(border);
        }
    }

    private void BuildKeyGrid()
    {
        KeyGrid.Children.Clear();
        _keyButtons.Clear();

        foreach (var entry in KeyTable)
        {
            var topGrid = new Grid();
            topGrid.Children.Add(new TextBlock
            {
                Text = entry.Letter.ToString(),
                FontFamily = MonoFont,
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                Foreground = TextColor,
                HorizontalAlignment = HorizontalAlignment.Left,
            });
            topGrid.Children.Add(new TextBlock
            {
                Text = entry.Digit.ToString(),
                FontFamily = MonoFont,
                FontSize = 14,
                Foreground = AccentColor,
                HorizontalAlignment = HorizontalAlignment.Right,
            });

            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(topGrid);
            content.Children.Add(new TextBlock
            {
                Text = entry.Word,
                FontSize = 11.5,
                Foreground = MutedColor,
            });

            var btn = new Button
            {
                Margin = new Thickness(3.5),
                Content = content,
                Tag = entry,
            };
            btn.Classes.Add("keycard");
            btn.Click += KeyButton_Click;

            _keyButtons.Add(btn);
            KeyGrid.Children.Add(btn);
        }
    }

    private void BuildGuideMiniKey()
    {
        GuideMiniKey.Children.Clear();

        foreach (var entry in KeyTable)
        {
            var row = new Grid();
            row.Children.Add(new TextBlock
            {
                Text = entry.Word,
                FontSize = 12,
                Foreground = MutedColor,
                HorizontalAlignment = HorizontalAlignment.Left,
            });
            row.Children.Add(new TextBlock
            {
                Text = entry.Digit.ToString(),
                FontFamily = MonoFont,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = AccentColor,
                HorizontalAlignment = HorizontalAlignment.Right,
            });

            GuideMiniKey.Children.Add(new Border
            {
                Background = BgColor,
                BorderBrush = BorderDarkColor,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 5, 9, 5),
                Margin = new Thickness(3),
                Child = row,
            });
        }
    }

    private static string Sanitize(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(MaxLength);
        foreach (char raw in input)
        {
            char upper = char.ToUpperInvariant(raw);
            if (upper >= 'A' && upper <= 'J')
            {
                sb.Append(upper);
                if (sb.Length == MaxLength)
                    break;
            }
        }
        return sb.ToString();
    }

    private void UpdateOutput()
    {
        string clean = Sanitize(CodeInput.Text);
        if ((CodeInput.Text ?? string.Empty) != clean)
        {
            _isUpdatingInput = true;
            CodeInput.Text = clean;
            CodeInput.CaretIndex = clean.Length;
            _isUpdatingInput = false;
        }

        var outputBuilder = new StringBuilder(clean.Length);
        foreach (char ch in clean)
            outputBuilder.Append(LetterToDigit[ch]);

        _currentOutput = outputBuilder.ToString();

        CounterText.Text = $"{clean.Length} / {MaxLength}";
        CounterText.Foreground = clean.Length == MaxLength ? OkColor : MutedColor;

        for (int i = 0; i < MaxLength; i++)
        {
            if (i < _currentOutput.Length)
            {
                _slotLabels[i].Text = _currentOutput[i].ToString();
                _slotLabels[i].Foreground = AccentColor;
                _slotBorders[i].BorderBrush = FilledBorderColor;
            }
            else
            {
                _slotLabels[i].Text = "·";
                _slotLabels[i].Foreground = DimColor;
                _slotBorders[i].BorderBrush = BorderDarkColor;
            }
        }

        CopyBtn.IsEnabled = _currentOutput.Length > 0;

        bool atLimit = clean.Length >= MaxLength;
        foreach (var btn in _keyButtons)
            btn.IsEnabled = !atLimit;
    }

    private void Speak(string word, bool force = false)
    {
        if (!_settings.SoundEnabled && !force)
            return;

        _speech.Speak(word, _settings.VoiceName, _settings.RateWpm);
    }

    private async Task CopyCurrentOutputAsync()
    {
        if (string.IsNullOrEmpty(_currentOutput))
            return;

        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(_currentOutput);
            CopyBtn.Content = "Copied";
            _copyResetTimer.Stop();
            _copyResetTimer.Start();
        }
    }

    private void SetActiveTab(ActiveTab tab)
    {
        TranslatorView.IsVisible = tab == ActiveTab.Translator;
        GuideView.IsVisible = tab == ActiveTab.Guide;
        ChangelogView.IsVisible = tab == ActiveTab.Changelog;
        DisclaimerView.IsVisible = tab == ActiveTab.Disclaimer;

        void StyleTab(Button btn, bool active)
        {
            btn.Background = active ? SurfaceColor : Brushes.Transparent;
            btn.BorderBrush = active ? BorderDarkColor : Brushes.Transparent;
            btn.Foreground = active ? TextColor : MutedColor;
        }

        StyleTab(TabTranslatorBtn, tab == ActiveTab.Translator);
        StyleTab(TabGuideBtn, tab == ActiveTab.Guide);
        StyleTab(TabChangelogBtn, tab == ActiveTab.Changelog);
        StyleTab(TabDisclaimerBtn, tab == ActiveTab.Disclaimer);

        if (tab == ActiveTab.Translator)
            CodeInput.Focus();
    }

    private async Task CheckForUpdatesAsync(bool silentIfUpToDate)
    {
        CheckUpdatesBtn.IsEnabled = false;
        if (!silentIfUpToDate)
        {
            UpdateStatusText.Text = "Checking...";
            UpdateStatusText.Foreground = MutedColor;
        }

        var update = await UpdateService.CheckForUpdateAsync(CurrentVersion);
        CheckUpdatesBtn.IsEnabled = true;

        if (update is not null)
        {
            _pendingUpdate = update;
            UpdateStatusText.Text = $"{update.TagName} available";
            UpdateStatusText.Foreground = OkColor;
            ShowUpdatePrompt(update);
        }
        else if (!silentIfUpToDate)
        {
            UpdateStatusText.Text = "Up to date";
            UpdateStatusText.Foreground = MutedColor;
        }
    }

    private void ShowUpdatePrompt(UpdateInfo update)
    {
        UpdateVersionLine.Text = $"{AppVersion} → {update.TagName}";
        UpdateNotesText.Text = string.IsNullOrWhiteSpace(update.Notes)
            ? "A new version is ready to install."
            : update.Notes;
        UpdateProgressText.IsVisible = false;
        UpdateProgressText.Text = string.Empty;
        UpdateInstallBtn.IsEnabled = true;
        UpdateLaterBtn.IsEnabled = true;
        UpdateCloseBtn.IsEnabled = true;
        UpdateOverlay.IsVisible = true;
    }

    private void SetVoiceOverlayVisible(bool visible)
    {
        VoiceOverlay.IsVisible = visible;
        VoiceBtn.Foreground = visible ? AccentColor : MutedColor;
        VoiceBtn.BorderBrush = visible ? BorderFocusColor : BorderDarkColor;
        if (!visible && TranslatorView.IsVisible)
            CodeInput.Focus();
    }

    private void CodeInput_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isUpdatingInput)
            return;
        UpdateOutput();
    }

    private void KeyButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CipherEntry entry })
            return;

        string current = CodeInput.Text ?? string.Empty;
        if (current.Length >= MaxLength)
            return;

        CodeInput.Text = Sanitize(current + entry.Letter);
        CodeInput.CaretIndex = (CodeInput.Text ?? string.Empty).Length;
        Speak(entry.Spoken);
        CodeInput.Focus();
    }

    private void ClearBtn_Click(object? sender, RoutedEventArgs e)
    {
        CodeInput.Text = string.Empty;
        _speech.Cancel();
        CodeInput.Focus();
    }

    private async void CopyBtn_Click(object? sender, RoutedEventArgs e) => await CopyCurrentOutputAsync();

    private async void SlotsGrid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            await CopyCurrentOutputAsync();
    }

    private void OpacityBtn_Click(object? sender, RoutedEventArgs e)
    {
        _opacityIndex = (_opacityIndex + 1) % OpacitySteps.Length;
        Opacity = OpacitySteps[_opacityIndex];
        OpacityBtn.Content = $"{(int)(Opacity * 100)}%";
        OpacityBtn.Foreground = _opacityIndex == 0 ? MutedColor : AccentColor;
    }

    private void PinBtn_Click(object? sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        PinBtn.Content = Topmost ? "Pin: On" : "Pin: Off";
        PinBtn.Foreground = Topmost ? OkColor : MutedColor;
        PinBtn.BorderBrush = Topmost ? OkBorderColor : BorderDarkColor;
    }

    private void SoundBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.SoundEnabled = !_settings.SoundEnabled;
        if (!_settings.SoundEnabled)
            _speech.Cancel();
        UpdateSoundButtonUi();
        SaveSettings();
    }

    private void VoiceBtn_Click(object? sender, RoutedEventArgs e) =>
        SetVoiceOverlayVisible(!VoiceOverlay.IsVisible);

    private void VoiceCloseBtn_Click(object? sender, RoutedEventArgs e) =>
        SetVoiceOverlayVisible(false);

    private void VoiceOverlay_PointerPressed(object? sender, PointerPressedEventArgs e) =>
        SetVoiceOverlayVisible(false);

    private void VoiceCard_PointerPressed(object? sender, PointerPressedEventArgs e) =>
        e.Handled = true;

    private void VoiceCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || _isSyncingVoiceUi)
            return;

        if (VoiceCombo.SelectedItem is string voiceName)
        {
            _settings.VoiceName = voiceName;
            SaveSettings();
        }
    }

    private void RateSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isInitialized || _isSyncingVoiceUi)
            return;

        int rate = (int)Math.Round(e.NewValue);
        _settings.RateWpm = rate;
        RateValueText.Text = rate.ToString();
        SaveSettings();
    }

    private void TestVoiceBtn_Click(object? sender, RoutedEventArgs e) =>
        Speak("Alpha, Imminent, Juliet", force: true);

    private void ResetVoiceBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.VoiceName = _installedVoices.FirstOrDefault(v =>
            v.Equals("Samantha", StringComparison.OrdinalIgnoreCase)) ?? _installedVoices.FirstOrDefault();
        _settings.RateWpm = DefaultRateWpm;
        InitVoiceUi();
        SaveSettings();
    }

    private void TabTranslatorBtn_Click(object? sender, RoutedEventArgs e) => SetActiveTab(ActiveTab.Translator);

    private void TabGuideBtn_Click(object? sender, RoutedEventArgs e) => SetActiveTab(ActiveTab.Guide);

    private void TabChangelogBtn_Click(object? sender, RoutedEventArgs e) => SetActiveTab(ActiveTab.Changelog);

    private void TabDisclaimerBtn_Click(object? sender, RoutedEventArgs e) => SetActiveTab(ActiveTab.Disclaimer);

    private async void CheckUpdatesBtn_Click(object? sender, RoutedEventArgs e) =>
        await CheckForUpdatesAsync(silentIfUpToDate: false);

    private void UpdateLaterBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_isDownloadingUpdate)
            return;
        UpdateOverlay.IsVisible = false;
    }

    private void UpdateOverlay_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_isDownloadingUpdate)
            UpdateOverlay.IsVisible = false;
    }

    private void UpdateCard_PointerPressed(object? sender, PointerPressedEventArgs e) => e.Handled = true;

    private async void UpdateOpenGithubBtn_Click(object? sender, RoutedEventArgs e)
    {
        string url = _pendingUpdate?.ReleaseUrl ?? "https://github.com/Komiynthoni/mayhem-tools/releases";
        try
        {
            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(new Uri(url));
        }
        catch
        {
            // Ignore browser errors
        }
    }

    private async void UpdateInstallBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null || _isDownloadingUpdate)
            return;

        _isDownloadingUpdate = true;
        UpdateInstallBtn.IsEnabled = false;
        UpdateLaterBtn.IsEnabled = false;
        UpdateCloseBtn.IsEnabled = false;
        UpdateProgressText.Foreground = OkColor;
        UpdateProgressText.Text = "Downloading update... 0%";
        UpdateProgressText.IsVisible = true;

        var progress = new Progress<int>(pct =>
        {
            UpdateProgressText.Text = pct >= 100
                ? "Installing and restarting..."
                : $"Downloading update... {pct}%";
        });

        try
        {
            await UpdateService.DownloadAndInstallAsync(_pendingUpdate, progress);
            Close();
        }
        catch
        {
            _isDownloadingUpdate = false;
            UpdateInstallBtn.IsEnabled = true;
            UpdateLaterBtn.IsEnabled = true;
            UpdateCloseBtn.IsEnabled = true;
            UpdateProgressText.Foreground = DangerColor;
            UpdateProgressText.Text = "Download failed. Try opening GitHub instead.";
        }
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void MinimizeBtn_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseBtn_Click(object? sender, RoutedEventArgs e) => Close();

    private async void GitHubLink_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(new Uri("https://github.com/Komiynthoni/mayhem-tools"));
        }
        catch
        {
            // Ignore browser launch errors
        }
    }

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        if (UpdateOverlay.IsVisible)
        {
            if (!_isDownloadingUpdate)
                UpdateOverlay.IsVisible = false;
            e.Handled = true;
            return;
        }

        if (VoiceOverlay.IsVisible)
        {
            SetVoiceOverlayVisible(false);
            e.Handled = true;
            return;
        }

        if (TranslatorView.IsVisible)
        {
            CodeInput.Text = string.Empty;
            _speech.Cancel();
            CodeInput.Focus();
        }
    }
}
