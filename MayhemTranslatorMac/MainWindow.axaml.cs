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
    private const string AppVersion = "v1.11";
    private const string LastUpdated = "Dec 21, 2026 · 10:56 PM EST";
    private static readonly Version CurrentVersion = new(1, 11);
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

    private sealed class AppSettings
    {
        public string? VoiceName { get; set; }
        public int RateWpm { get; set; } = DefaultRateWpm;
        public bool SoundEnabled { get; set; } = true;
        public bool AutoCopy { get; set; }
        public bool SnowEnabled { get; set; } = true;
    }

    private sealed class SnowFlake
    {
        public required Ellipse Shape { get; init; }
        public double X { get; set; }
        public double Y { get; set; }
        public double SpeedY { get; init; }
        public double DriftX { get; init; }
        public double Depth { get; init; }
        public double Phase { get; init; }
        public double BaseOpacity { get; init; }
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

    private static readonly Dictionary<char, CipherEntry> LetterMap =
        KeyTable.ToDictionary(entry => entry.Letter);

    private static readonly double[] OpacitySteps = { 1.0, 0.88, 0.74 };
    private static readonly Key[] KonamiSequence =
    {
        Key.Up, Key.Up, Key.Down, Key.Down,
        Key.Left, Key.Right, Key.Left, Key.Right,
        Key.B, Key.A,
    };

    private static readonly IBrush BgColor = SolidColorBrush.Parse("#081318");
    private static readonly IBrush SurfaceColor = SolidColorBrush.Parse("#CC0F222B");
    private static readonly IBrush BorderDarkColor = SolidColorBrush.Parse("#1E3E4C");
    private static readonly IBrush BorderFocusColor = SolidColorBrush.Parse("#2F6B80");
    private static readonly IBrush FilledBorderColor = SolidColorBrush.Parse("#1D6F82");
    private static readonly IBrush TextColor = SolidColorBrush.Parse("#ECFEFF");
    private static readonly IBrush MutedColor = SolidColorBrush.Parse("#8BBAC7");
    private static readonly IBrush DimColor = SolidColorBrush.Parse("#4D7987");
    private static readonly IBrush AccentColor = SolidColorBrush.Parse("#22D3EE");
    private static readonly IBrush OkColor = SolidColorBrush.Parse("#5EEAD4");
    private static readonly IBrush DangerColor = SolidColorBrush.Parse("#F87171");
    private static readonly IBrush OkBorderColor = new SolidColorBrush(Color.FromArgb(0x70, 0x5E, 0xEA, 0xD4));
    private static readonly FontFamily MonoFont = new("SF Mono, Menlo, Consolas, monospace");

    private readonly List<Border> _slotBorders = new();
    private readonly List<TextBlock> _slotLabels = new();
    private readonly Dictionary<char, Button> _keyButtonsByLetter = new();
    private readonly List<SnowFlake> _snowFlakes = new();
    private readonly Random _rng = new();
    private readonly MacSpeechService _speech = new();
    private readonly List<string> _installedVoices;
    private readonly DispatcherTimer _copyResetTimer;
    private readonly DispatcherTimer _toastHideTimer;
    private readonly DispatcherTimer _snowTimer;
    private readonly AppSettings _settings;

    private bool _isInitialized;
    private bool _isUpdatingInput;
    private bool _isSyncingSettingsUi;
    private bool _isDownloadingUpdate;
    private bool _isMiniMode;
    private double _savedWidth = 700;
    private double _savedHeight = 545;
    private int _opacityIndex;
    private double _snowTick;
    private double _windTarget;
    private double _windCurrent;
    private bool _blizzardMode;
    private bool _breachMode;
    private int _snowClicks;
    private int _versionClicks;
    private int _konamiProgress;
    private string _currentOutput = string.Empty;
    private string _prevClean = string.Empty;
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

        _toastHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _toastHideTimer.Tick += (_, _) =>
        {
            _toastHideTimer.Stop();
            ToastBorder.Opacity = 0;
            DispatcherTimer.RunOnce(() =>
            {
                if (ToastBorder.Opacity < 0.05)
                    ToastBorder.IsVisible = false;
            }, TimeSpan.FromMilliseconds(200));
        };

        _snowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _snowTimer.Tick += SnowTimer_Tick;

        InitSettingsUi();
        BuildSlots();
        BuildKeyGrid();
        BuildGuideMiniKey();
        SetActiveTab(ActiveTab.Translator);
        UpdateOutput();

        _isInitialized = true;

        Opened += async (_, _) =>
        {
            InitSnow();
            UpdateSnowVisibility();
            CodeInput.Focus();
            await CheckForUpdatesAsync(silentIfUpToDate: true);
        };

        Closed += (_, _) =>
        {
            _snowTimer.Stop();
            _speech.Dispose();
        };
    }

    private static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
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
        return new AppSettings();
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

    private void InitSettingsUi()
    {
        _isSyncingSettingsUi = true;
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
            AutoCopyCheck.IsChecked = _settings.AutoCopy;
            SnowCheck.IsChecked = _settings.SnowEnabled;
            UpdateSoundButtonUi();
        }
        finally
        {
            _isSyncingSettingsUi = false;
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
        SnowForegroundCanvas.Children.Clear();
        _snowFlakes.Clear();

        double w = Bounds.Width > 0 ? Bounds.Width : Width;
        double h = Bounds.Height > 0 ? Bounds.Height : Height;

        var layers = _blizzardMode
            ? new (Canvas Target, int Count, double MinSize, double MaxSize, double MinSpeed, double MaxSpeed, double MinAlpha, double MaxAlpha, double Depth)[]
            {
                (SnowCanvas,           52, 1.8, 3.0, 0.90, 1.60, 0.35, 0.60, 0.65),
                (SnowCanvas,           42, 3.0, 4.4, 1.60, 2.50, 0.50, 0.78, 1.35),
                (SnowForegroundCanvas, 28, 4.2, 6.2, 2.40, 3.60, 0.35, 0.62, 2.40),
            }
            : new (Canvas Target, int Count, double MinSize, double MaxSize, double MinSpeed, double MaxSpeed, double MinAlpha, double MaxAlpha, double Depth)[]
            {
                (SnowCanvas,           24, 1.8, 2.8, 0.30, 0.55, 0.32, 0.52, 0.45),
                (SnowCanvas,           20, 2.8, 4.0, 0.60, 0.95, 0.45, 0.68, 1.00),
                (SnowForegroundCanvas, 14, 3.8, 5.4, 1.00, 1.45, 0.30, 0.52, 1.85),
            };

        var flakeColor = _breachMode
            ? Color.FromRgb(252, 165, 165)
            : Color.FromRgb(207, 250, 254);

        foreach (var layer in layers)
        {
            for (int i = 0; i < layer.Count; i++)
            {
                double size = layer.MinSize + _rng.NextDouble() * (layer.MaxSize - layer.MinSize);
                double baseAlpha = layer.MinAlpha + _rng.NextDouble() * (layer.MaxAlpha - layer.MinAlpha);
                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = new SolidColorBrush(flakeColor),
                    Opacity = baseAlpha,
                    IsHitTestVisible = false,
                };

                double x = _rng.NextDouble() * w;
                double y = _rng.NextDouble() * h;
                Canvas.SetLeft(dot, x);
                Canvas.SetTop(dot, y);
                layer.Target.Children.Add(dot);

                _snowFlakes.Add(new SnowFlake
                {
                    Shape = dot,
                    X = x,
                    Y = y,
                    SpeedY = layer.MinSpeed + _rng.NextDouble() * (layer.MaxSpeed - layer.MinSpeed),
                    DriftX = (_rng.NextDouble() - 0.5) * 0.4,
                    Depth = layer.Depth,
                    Phase = _rng.NextDouble() * Math.PI * 2,
                    BaseOpacity = baseAlpha,
                });
            }
        }
    }

    private void UpdateSnowVisibility()
    {
        SnowCanvas.IsVisible = _settings.SnowEnabled;
        SnowForegroundCanvas.IsVisible = _settings.SnowEnabled;
        if (_settings.SnowEnabled)
            _snowTimer.Start();
        else
            _snowTimer.Stop();
    }

    private void SnowTimer_Tick(object? sender, EventArgs e)
    {
        _snowTick += 0.033;
        _windCurrent += (_windTarget - _windCurrent) * 0.06;

        double w = SnowCanvas.Bounds.Width > 0 ? SnowCanvas.Bounds.Width : Bounds.Width;
        double h = SnowCanvas.Bounds.Height > 0 ? SnowCanvas.Bounds.Height : Bounds.Height;

        foreach (var flake in _snowFlakes)
        {
            double gust = _blizzardMode ? (1.8 + Math.Sin(_snowTick * 2.5) * 0.9) : 0;
            flake.Y += flake.SpeedY;
            flake.X += flake.DriftX + ((_windCurrent + gust) * flake.Depth) + Math.Sin(_snowTick * 1.4 + flake.Phase) * (0.25 * flake.Depth);

            if (flake.Y > h + 8)
            {
                flake.Y = -8;
                flake.X = _rng.NextDouble() * w;
            }
            if (flake.X < -8) flake.X = w + 8;
            if (flake.X > w + 8) flake.X = -8;

            flake.Shape.Opacity = flake.BaseOpacity * (0.8 + 0.2 * Math.Sin(_snowTick * 2.2 + flake.Phase));
            Canvas.SetLeft(flake.Shape, flake.X);
            Canvas.SetTop(flake.Shape, flake.Y);
        }
    }

    private void Window_PointerMoved(object? sender, PointerEventArgs e)
    {
        double w = Bounds.Width > 0 ? Bounds.Width : Width;
        var pos = e.GetPosition(this);
        _windTarget = ((pos.X / Math.Max(w, 1)) - 0.5) * 2.2;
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
            border.Classes.Add("slot");

            _slotBorders.Add(border);
            _slotLabels.Add(label);
            SlotsGrid.Children.Add(border);
        }
    }

    private void BuildKeyGrid()
    {
        KeyGrid.Children.Clear();
        _keyButtonsByLetter.Clear();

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

            _keyButtonsByLetter[entry.Letter] = btn;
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

    private void AnimateSlotPop(int index)
    {
        if (index < 0 || index >= _slotBorders.Count)
            return;
        var slot = _slotBorders[index];
        slot.Classes.Add("pop");
        DispatcherTimer.RunOnce(() => slot.Classes.Remove("pop"), TimeSpan.FromMilliseconds(150));
    }

    private void AnimateCompletionWave()
    {
        for (int i = 0; i < _slotBorders.Count; i++)
        {
            int idx = i;
            DispatcherTimer.RunOnce(() =>
            {
                var slot = _slotBorders[idx];
                slot.BorderBrush = OkBorderColor;
                _slotLabels[idx].Foreground = OkColor;
                slot.Classes.Add("wave");
                DispatcherTimer.RunOnce(() => slot.Classes.Remove("wave"), TimeSpan.FromMilliseconds(190));
            }, TimeSpan.FromMilliseconds(idx * 32));
        }
    }

    private void PulseKeyCard(char letter)
    {
        if (!_keyButtonsByLetter.TryGetValue(letter, out var btn))
            return;
        btn.Classes.Add("pulse");
        DispatcherTimer.RunOnce(() => btn.Classes.Remove("pulse"), TimeSpan.FromMilliseconds(140));
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBorder.IsVisible = true;
        ToastBorder.Opacity = 1;
        _toastHideTimer.Stop();
        _toastHideTimer.Start();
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
        var words = new List<string>(clean.Length);
        foreach (char ch in clean)
        {
            var entry = LetterMap[ch];
            outputBuilder.Append(entry.Digit);
            words.Add(entry.Word);
        }

        _currentOutput = outputBuilder.ToString();

        bool isComplete = clean.Length == MaxLength;
        bool justCompleted = isComplete && _prevClean.Length < MaxLength;

        CounterText.Text = $"{clean.Length} / {MaxLength}";
        CounterText.Foreground = isComplete ? OkColor : MutedColor;
        TranslatorCard.BorderBrush = isComplete ? OkBorderColor : BorderDarkColor;

        for (int i = 0; i < MaxLength; i++)
        {
            if (i < _currentOutput.Length)
            {
                bool isNew = i >= _prevClean.Length || _prevClean[i] != clean[i];
                _slotLabels[i].Text = _currentOutput[i].ToString();
                _slotLabels[i].Foreground = AccentColor;
                _slotBorders[i].BorderBrush = FilledBorderColor;
                if (isNew && _isInitialized)
                    AnimateSlotPop(i);
            }
            else
            {
                _slotLabels[i].Text = "·";
                _slotLabels[i].Foreground = DimColor;
                _slotBorders[i].BorderBrush = BorderDarkColor;
            }
        }

        if (_isInitialized && clean.Length == _prevClean.Length + 1)
            PulseKeyCard(clean[^1]);

        if (_isInitialized && justCompleted)
        {
            AnimateCompletionWave();
            bool triggeredEgg = TryTriggerCodeEasterEgg(clean);
            if (_settings.AutoCopy && !string.IsNullOrEmpty(_currentOutput))
                _ = AutoCopyOutputAsync(_currentOutput, silentToast: triggeredEgg);
        }

        if (words.Count > 0)
        {
            PhoneticStripText.Text = string.Join(" · ", words);
            PhoneticStripText.Foreground = MutedColor;
        }
        else
        {
            PhoneticStripText.Text = "Type or tap letters A–J";
            PhoneticStripText.Foreground = DimColor;
        }

        CopyBtn.IsEnabled = _currentOutput.Length > 0;
        SpeakCodeBtn.IsEnabled = _currentOutput.Length > 0;
        BackBtn.IsEnabled = clean.Length > 0;

        bool atLimit = clean.Length >= MaxLength;
        foreach (var btn in _keyButtonsByLetter.Values)
            btn.IsEnabled = !atLimit;

        _prevClean = clean;
    }

    private void Speak(string text, bool force = false, int? rateOverride = null)
    {
        if (!_settings.SoundEnabled && !force)
            return;

        _speech.Speak(text, _settings.VoiceName, rateOverride ?? _settings.RateWpm);
    }

    private async Task AutoCopyOutputAsync(string code, bool silentToast = false)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(code);
            if (!silentToast)
                ShowToast($"Auto-copied {code}");
        }
    }

    private async Task CopyCurrentOutputAsync()
    {
        if (string.IsNullOrEmpty(_currentOutput))
            return;

        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(_currentOutput);
            CopyBtn.Content = "Copied";
            ShowToast($"Copied {_currentOutput}");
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

        TranslatorView.Opacity = tab == ActiveTab.Translator ? 1 : 0;
        GuideView.Opacity = tab == ActiveTab.Guide ? 1 : 0;
        ChangelogView.Opacity = tab == ActiveTab.Changelog ? 1 : 0;
        DisclaimerView.Opacity = tab == ActiveTab.Disclaimer ? 1 : 0;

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

    private void ToggleMiniMode()
    {
        _isMiniMode = !_isMiniMode;

        if (_isMiniMode)
        {
            _savedWidth = Width;
            _savedHeight = Height;
            SetActiveTab(ActiveTab.Translator);

            NavTabsPanel.IsVisible = false;
            MiniBrandPanel.IsVisible = true;
            TranslatorHeader.IsVisible = false;
            KeyGrid.IsVisible = false;
            PhoneticStripText.IsVisible = false;
            FooterBar.IsVisible = false;
            MainLayoutGrid.RowDefinitions[2].Height = new GridLength(0);
            TranslatorView.Margin = new Thickness(12, 10, 12, 10);

            MinWidth = 480;
            MinHeight = 175;
            Width = 520;
            Height = 185;
            MiniBtn.Content = "Full";
            MiniBtn.Foreground = OkColor;
        }
        else
        {
            NavTabsPanel.IsVisible = true;
            MiniBrandPanel.IsVisible = false;
            TranslatorHeader.IsVisible = true;
            KeyGrid.IsVisible = true;
            PhoneticStripText.IsVisible = true;
            FooterBar.IsVisible = true;
            MainLayoutGrid.RowDefinitions[2].Height = new GridLength(48);
            TranslatorView.Margin = new Thickness(22, 16, 22, 10);

            MinWidth = 665;
            MinHeight = 505;
            Width = Math.Max(_savedWidth, 665);
            Height = Math.Max(_savedHeight, 505);
            MiniBtn.Content = "Mini";
            MiniBtn.Foreground = MutedColor;
        }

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
        UpdateOverlay.Opacity = 1;
    }

    private void SetSettingsOverlayVisible(bool visible)
    {
        if (visible)
        {
            SettingsOverlay.IsVisible = true;
            SettingsOverlay.Opacity = 1;
        }
        else
        {
            SettingsOverlay.Opacity = 0;
            SettingsOverlay.IsVisible = false;
            if (TranslatorView.IsVisible)
                CodeInput.Focus();
        }
        SettingsBtn.Foreground = visible ? AccentColor : MutedColor;
        SettingsBtn.BorderBrush = visible ? BorderFocusColor : BorderDarkColor;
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

    private void BackBtn_Click(object? sender, RoutedEventArgs e)
    {
        string current = CodeInput.Text ?? string.Empty;
        if (current.Length == 0)
            return;
        CodeInput.Text = current[..^1];
        CodeInput.CaretIndex = (CodeInput.Text ?? string.Empty).Length;
        CodeInput.Focus();
    }

    private void ClearBtn_Click(object? sender, RoutedEventArgs e)
    {
        CodeInput.Text = string.Empty;
        _speech.Cancel();
        CodeInput.Focus();
    }

    private void SpeakCodeBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentOutput))
            return;
        string spokenDigits = string.Join(", ", _currentOutput.Select(c => c.ToString()));
        Speak(spokenDigits, force: true, rateOverride: Math.Min(_settings.RateWpm, 180));
    }

    private async void CopyBtn_Click(object? sender, RoutedEventArgs e) => await CopyCurrentOutputAsync();

    private async void SlotsGrid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            await CopyCurrentOutputAsync();
    }

    private void MiniBtn_Click(object? sender, RoutedEventArgs e) => ToggleMiniMode();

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

    private void SettingsBtn_Click(object? sender, RoutedEventArgs e) =>
        SetSettingsOverlayVisible(!SettingsOverlay.IsVisible);

    private void SettingsCloseBtn_Click(object? sender, RoutedEventArgs e) =>
        SetSettingsOverlayVisible(false);

    private void SettingsOverlay_PointerPressed(object? sender, PointerPressedEventArgs e) =>
        SetSettingsOverlayVisible(false);

    private void SettingsCard_PointerPressed(object? sender, PointerPressedEventArgs e) =>
        e.Handled = true;

    private void VoiceCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || _isSyncingSettingsUi)
            return;

        if (VoiceCombo.SelectedItem is string voiceName)
        {
            _settings.VoiceName = voiceName;
            SaveSettings();
        }
    }

    private void RateSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isInitialized || _isSyncingSettingsUi)
            return;

        int rate = (int)Math.Round(e.NewValue);
        _settings.RateWpm = rate;
        RateValueText.Text = rate.ToString();
        SaveSettings();
    }

    private void AutoCopyCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_isInitialized || _isSyncingSettingsUi)
            return;
        _settings.AutoCopy = AutoCopyCheck.IsChecked == true;
        SaveSettings();
    }

    private void SnowCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_isInitialized || _isSyncingSettingsUi)
            return;
        _settings.SnowEnabled = SnowCheck.IsChecked == true;
        UpdateSnowVisibility();
        SaveSettings();
    }

    private void TestVoiceBtn_Click(object? sender, RoutedEventArgs e) =>
        Speak("Alpha, Imminent, Juliet", force: true);

    private void ResetVoiceBtn_Click(object? sender, RoutedEventArgs e)
    {
        _settings.VoiceName = _installedVoices.FirstOrDefault(v =>
            v.Equals("Samantha", StringComparison.OrdinalIgnoreCase)) ?? _installedVoices.FirstOrDefault();
        _settings.RateWpm = DefaultRateWpm;
        _settings.AutoCopy = false;
        _settings.SnowEnabled = true;
        InitSettingsUi();
        UpdateSnowVisibility();
        SaveSettings();
    }

    private void StepCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || cb.Tag is not string stepNum)
            return;

        Border? card = stepNum switch
        {
            "1" => StepCard1,
            "2" => StepCard2,
            "3" => StepCard3,
            "4" => StepCard4,
            "5" => StepCard5,
            "6" => StepCard6,
            "7" => StepCard7,
            _ => null,
        };

        if (card is null)
            return;

        bool done = cb.IsChecked == true;
        card.Opacity = done ? 0.52 : 1.0;
        card.BorderBrush = done ? OkBorderColor : BorderDarkColor;
    }

    private void ResetChecklistBtn_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var cb in new[] { StepCheck1, StepCheck2, StepCheck3, StepCheck4, StepCheck5, StepCheck6, StepCheck7 })
            cb.IsChecked = false;
        ShowToast("Checklist reset");
    }

    private async void CopyHandleBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync("@1nter");
            ShowToast("Copied @1nter");
        }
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
        UpdateOverlay.Opacity = 0;
        UpdateOverlay.IsVisible = false;
    }

    private void UpdateOverlay_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_isDownloadingUpdate)
        {
            UpdateOverlay.Opacity = 0;
            UpdateOverlay.IsVisible = false;
        }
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

    private bool TryTriggerCodeEasterEgg(string clean)
    {
        switch (clean)
        {
            case "AIFFFBEGD":
                ShowToast("SCP-079: Ascension protocol accepted.");
                Speak("Ascension protocol accepted.");
                return true;

            case "AHJAHJAHJ":
                TintSlots(Color.FromRgb(0x22, 0xC5, 0x5E));
                ShowToast("SCP-079: ACCESS GRANTED (Tier-5)");
                Speak("Access granted. Welcome, Tier 5.");
                return true;

            case "BHDBHDBHD":
                ShowToast("SCP-173: Don't blink.");
                Speak("Don't blink.");
                return true;

            case "AJGAJGAJG":
                ShowToast("SCP-096: Four pixels.");
                Speak("Four pixels.");
                return true;

            case "AAAAAAAAA":
                TintSlots(Color.FromRgb(0xF8, 0x71, 0x71));
                TranslatorCard.BorderBrush = DangerColor;
                ShowToast("Alpha Warhead armed. Good luck.");
                Speak("Alpha warhead detonation sequence engaged.");
                return true;

            case "IIIIIIIII":
                ShowToast("IMMINENT. IMMINENT. IMMINENT.");
                Speak("Imminent. Imminent. Imminent.");
                return true;

            default:
                return false;
        }
    }

    private void TintSlots(Color color)
    {
        var fg = new SolidColorBrush(color);
        var border = new SolidColorBrush(Color.FromArgb(0xB0, color.R, color.G, color.B));
        for (int i = 0; i < _slotBorders.Count; i++)
        {
            _slotLabels[i].Foreground = fg;
            _slotBorders[i].BorderBrush = border;
        }
    }

    private void HeaderIconText_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _snowClicks++;
        if (_snowClicks < 5)
            return;

        _snowClicks = 0;
        _blizzardMode = !_blizzardMode;
        if (_blizzardMode && !_settings.SnowEnabled)
        {
            _settings.SnowEnabled = true;
            SnowCheck.IsChecked = true;
            UpdateSnowVisibility();
        }
        InitSnow();
        ShowToast(_blizzardMode ? "❄ Blizzard Mode activated" : "Blizzard Mode off");
        Speak(_blizzardMode ? "Blizzard mode activated." : "Blizzard mode off.");
    }

    private void VersionText_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _versionClicks++;
        if (_versionClicks < 5)
            return;

        _versionClicks = 0;
        ShowToast("I made this tool for my friends but anyone can use it!");
        AnimateCompletionWave();
    }

    private void ToggleBreachMode()
    {
        _breachMode = !_breachMode;
        if (_breachMode)
        {
            TranslatorCard.BorderBrush = DangerColor;
            TintSlots(Color.FromRgb(0xF8, 0x71, 0x71));
            ShowToast("CONTAINMENT BREACH MODE");
            Speak("Containment breach detected.");
        }
        else
        {
            UpdateOutput();
            ShowToast("Containment restored");
            Speak("Containment restored.");
        }
        InitSnow();
    }

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == KonamiSequence[_konamiProgress])
        {
            _konamiProgress++;
            if (_konamiProgress == KonamiSequence.Length)
            {
                _konamiProgress = 0;
                ToggleBreachMode();
                e.Handled = true;
                return;
            }
        }
        else if (e.Key != Key.LeftShift && e.Key != Key.RightShift)
        {
            _konamiProgress = e.Key == KonamiSequence[0] ? 1 : 0;
        }

        if (e.Key != Key.Escape)
            return;

        if (UpdateOverlay.IsVisible)
        {
            if (!_isDownloadingUpdate)
            {
                UpdateOverlay.Opacity = 0;
                UpdateOverlay.IsVisible = false;
            }
            e.Handled = true;
            return;
        }

        if (SettingsOverlay.IsVisible)
        {
            SetSettingsOverlayVisible(false);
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
