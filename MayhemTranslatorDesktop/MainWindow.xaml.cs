using System.Diagnostics;
using System.IO;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MayhemTranslatorDesktop;

public partial class MainWindow : Window
{
    private const int MaxLength = 9;
    private const string AppVersion = "v1.3";
    private const string LastUpdated = "Dec 19, 2026 · 12:13 AM EST";
    private static readonly Version CurrentVersion = new(1, 3);
    private const int DefaultRate = 2;
    private const int DefaultVolume = 100;

    private static readonly string SettingsPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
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
        public int Rate { get; set; } = DefaultRate;
        public int Volume { get; set; } = DefaultVolume;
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

    private readonly List<Border> _slotBorders = new();
    private readonly List<TextBlock> _slotLabels = new();
    private readonly List<Button> _keyButtons = new();
    private readonly List<SnowFlake> _snowFlakes = new();
    private readonly List<string> _installedVoices = new();
    private readonly Random _rng = new();
    private readonly SpeechSynthesizer? _synth;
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

        VersionText.Text = $"{AppVersion} · Last updated {LastUpdated}";
        _settings = LoadSettings();

        try
        {
            _synth = new SpeechSynthesizer();
            _synth.SetOutputToDefaultAudioDevice();
            foreach (var voice in _synth.GetInstalledVoices().Where(v => v.Enabled))
            {
                _installedVoices.Add(voice.VoiceInfo.Name);
            }
        }
        catch
        {
            _synth = null;
            SoundBtn.Visibility = Visibility.Collapsed;
            VoiceBtn.Visibility = Visibility.Collapsed;
        }

        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            CopyBtn.Content = "Copy";
        };

        _snowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _snowTimer.Tick += SnowTimer_Tick;

        InitVoiceUi();
        ApplyVoiceSettings();
        BuildSlots();
        BuildKeyGrid();
        BuildGuideMiniKey();
        SetActiveTab(ActiveTab.Translator);
        UpdateOutput();

        _isInitialized = true;

        Loaded += async (_, _) =>
        {
            InitSnow();
            _snowTimer.Start();
            CodeInput.Focus();
            await CheckForUpdatesAsync(silentIfUpToDate: true);
        };

        Closed += (_, _) =>
        {
            _snowTimer.Stop();
            _synth?.Dispose();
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
                    loaded.Rate = Math.Clamp(loaded.Rate, -5, 6);
                    loaded.Volume = Math.Clamp(loaded.Volume, 0, 100);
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
            // Ignore settings write errors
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
                    string? current = _synth?.Voice?.Name;
                    VoiceCombo.SelectedItem = (current is not null && _installedVoices.Contains(current))
                        ? current
                        : _installedVoices[0];
                    _settings.VoiceName = VoiceCombo.SelectedItem as string;
                }
            }

            RateSlider.Value = _settings.Rate;
            RateValueText.Text = FormatRate(_settings.Rate);

            VolumeSlider.Value = _settings.Volume;
            VolumeValueText.Text = $"{_settings.Volume}%";

            UpdateSoundButtonUi();
        }
        finally
        {
            _isSyncingVoiceUi = false;
        }
    }

    private void ApplyVoiceSettings()
    {
        if (_synth is null)
            return;

        try
        {
            if (!string.IsNullOrEmpty(_settings.VoiceName) && _installedVoices.Contains(_settings.VoiceName))
            {
                _synth.SelectVoice(_settings.VoiceName);
            }
            _synth.Rate = _settings.Rate;
            _synth.Volume = _settings.Volume;
        }
        catch
        {
            // Ignore unsupported voice errors
        }
    }

    private void UpdateSoundButtonUi()
    {
        SoundBtn.Content = _settings.SoundEnabled ? "Sound: On" : "Sound: Off";
        SoundBtn.Foreground = (Brush)FindResource(_settings.SoundEnabled ? "MutedBrush" : "DimBrush");
    }

    private static string FormatRate(int rate) => rate > 0 ? $"+{rate}" : rate.ToString();

    private void InitSnow()
    {
        SnowCanvas.Children.Clear();
        _snowFlakes.Clear();

        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;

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
        double w = SnowCanvas.ActualWidth > 0 ? SnowCanvas.ActualWidth : ActualWidth;
        double h = SnowCanvas.ActualHeight > 0 ? SnowCanvas.ActualHeight : ActualHeight;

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
                FontFamily = new FontFamily("Consolas"),
                FontSize = 19,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("DimBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var border = new Border
            {
                Height = 44,
                Margin = new Thickness(i == 0 ? 0 : 2.5, 0, i == MaxLength - 1 ? 0 : 2.5, 0),
                Background = (Brush)FindResource("BgBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushDark"),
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
                FontFamily = new FontFamily("Consolas"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
            });
            topGrid.Children.Add(new TextBlock
            {
                Text = entry.Digit.ToString(),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 14,
                Foreground = (Brush)FindResource("AccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Right,
            });

            var content = new StackPanel();
            content.Children.Add(topGrid);
            content.Children.Add(new TextBlock
            {
                Text = entry.Word,
                FontSize = 11.5,
                Foreground = (Brush)FindResource("MutedBrush"),
                Margin = new Thickness(0, 2, 0, 0),
            });

            var btn = new Button
            {
                Style = (Style)FindResource("KeyCardButton"),
                Margin = new Thickness(3.5),
                Content = content,
                Tag = entry,
            };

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
                Foreground = (Brush)FindResource("MutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
            });
            row.Children.Add(new TextBlock
            {
                Text = entry.Digit.ToString(),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Right,
            });

            GuideMiniKey.Children.Add(new Border
            {
                Background = (Brush)FindResource("BgBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushDark"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 5, 9, 5),
                Margin = new Thickness(3),
                Child = row,
            });
        }
    }

    private static string Sanitize(string input)
    {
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
        if (CodeInput.Text != clean)
        {
            _isUpdatingInput = true;
            CodeInput.Text = clean;
            CodeInput.CaretIndex = clean.Length;
            _isUpdatingInput = false;
        }

        PlaceholderText.Visibility = string.IsNullOrEmpty(clean)
            ? Visibility.Visible
            : Visibility.Collapsed;

        var outputBuilder = new StringBuilder(clean.Length);
        foreach (char ch in clean)
        {
            outputBuilder.Append(LetterToDigit[ch]);
        }
        _currentOutput = outputBuilder.ToString();

        CounterText.Text = $"{clean.Length} / {MaxLength}";
        CounterText.Foreground = (Brush)FindResource(clean.Length == MaxLength ? "OkBrush" : "MutedBrush");

        var accentBrush = (Brush)FindResource("AccentBrush");
        var dimBrush = (Brush)FindResource("DimBrush");
        var borderDark = (Brush)FindResource("BorderBrushDark");
        var filledBorder = new SolidColorBrush(Color.FromRgb(0x36, 0x4D, 0x68));

        for (int i = 0; i < MaxLength; i++)
        {
            if (i < _currentOutput.Length)
            {
                _slotLabels[i].Text = _currentOutput[i].ToString();
                _slotLabels[i].Foreground = accentBrush;
                _slotBorders[i].BorderBrush = filledBorder;
            }
            else
            {
                _slotLabels[i].Text = "·";
                _slotLabels[i].Foreground = dimBrush;
                _slotBorders[i].BorderBrush = borderDark;
            }
        }

        CopyBtn.IsEnabled = _currentOutput.Length > 0;

        bool atLimit = clean.Length >= MaxLength;
        foreach (var btn in _keyButtons)
        {
            btn.IsEnabled = !atLimit;
        }
    }

    private void Speak(string word, bool force = false)
    {
        if ((!_settings.SoundEnabled && !force) || _synth is null)
            return;

        try
        {
            _synth.SpeakAsyncCancelAll();
            _synth.SpeakAsync(word);
        }
        catch
        {
            // Ignore audio device errors
        }
    }

    private void CopyCurrentOutput()
    {
        if (string.IsNullOrEmpty(_currentOutput))
            return;

        Clipboard.SetText(_currentOutput);
        CopyBtn.Content = "Copied";
        _copyResetTimer.Stop();
        _copyResetTimer.Start();
    }

    private void SetActiveTab(ActiveTab tab)
    {
        TranslatorView.Visibility = tab == ActiveTab.Translator ? Visibility.Visible : Visibility.Collapsed;
        GuideView.Visibility = tab == ActiveTab.Guide ? Visibility.Visible : Visibility.Collapsed;
        ChangelogView.Visibility = tab == ActiveTab.Changelog ? Visibility.Visible : Visibility.Collapsed;
        DisclaimerView.Visibility = tab == ActiveTab.Disclaimer ? Visibility.Visible : Visibility.Collapsed;

        var surface = (Brush)FindResource("SurfaceBrush");
        var border = (Brush)FindResource("BorderBrushDark");
        var text = (Brush)FindResource("TextBrush");
        var muted = (Brush)FindResource("MutedBrush");

        void StyleTab(Button btn, bool active)
        {
            btn.Background = active ? surface : Brushes.Transparent;
            btn.BorderBrush = active ? border : Brushes.Transparent;
            btn.Foreground = active ? text : muted;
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
            UpdateStatusText.Foreground = (Brush)FindResource("MutedBrush");
        }

        var update = await UpdateService.CheckForUpdateAsync(CurrentVersion);
        CheckUpdatesBtn.IsEnabled = true;

        if (update is not null)
        {
            _pendingUpdate = update;
            UpdateStatusText.Text = $"{update.TagName} available";
            UpdateStatusText.Foreground = (Brush)FindResource("OkBrush");
            ShowUpdatePrompt(update);
        }
        else if (!silentIfUpToDate)
        {
            UpdateStatusText.Text = "Up to date";
            UpdateStatusText.Foreground = (Brush)FindResource("MutedBrush");
        }
    }

    private void ShowUpdatePrompt(UpdateInfo update)
    {
        UpdateVersionLine.Text = $"{AppVersion} → {update.TagName}";
        UpdateNotesText.Text = string.IsNullOrWhiteSpace(update.Notes)
            ? "A new version is ready to install."
            : update.Notes;
        UpdateProgressText.Visibility = Visibility.Collapsed;
        UpdateProgressText.Text = string.Empty;
        UpdateInstallBtn.IsEnabled = true;
        UpdateLaterBtn.IsEnabled = true;
        UpdateCloseBtn.IsEnabled = true;
        UpdateOverlay.Visibility = Visibility.Visible;
    }

    private void SetVoiceOverlayVisible(bool visible)
    {
        VoiceOverlay.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        VoiceBtn.Foreground = (Brush)FindResource(visible ? "AccentBrush" : "MutedBrush");
        VoiceBtn.BorderBrush = (Brush)FindResource(visible ? "BorderFocusBrush" : "BorderBrushDark");
        if (!visible && TranslatorView.Visibility == Visibility.Visible)
            CodeInput.Focus();
    }

    private void CodeInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingInput)
            return;
        UpdateOutput();
    }

    private void KeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CipherEntry entry })
            return;
        if (CodeInput.Text.Length >= MaxLength)
            return;

        CodeInput.Text = Sanitize(CodeInput.Text + entry.Letter);
        CodeInput.CaretIndex = CodeInput.Text.Length;
        Speak(entry.Spoken);
        CodeInput.Focus();
    }

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        CodeInput.Text = string.Empty;
        _synth?.SpeakAsyncCancelAll();
        CodeInput.Focus();
    }

    private void CopyBtn_Click(object sender, RoutedEventArgs e) => CopyCurrentOutput();

    private void SlotsGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => CopyCurrentOutput();

    private void OpacityBtn_Click(object sender, RoutedEventArgs e)
    {
        _opacityIndex = (_opacityIndex + 1) % OpacitySteps.Length;
        Opacity = OpacitySteps[_opacityIndex];
        OpacityBtn.Content = $"{(int)(Opacity * 100)}%";
        OpacityBtn.Foreground = (Brush)FindResource(_opacityIndex == 0 ? "MutedBrush" : "AccentBrush");
    }

    private void PinBtn_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        PinBtn.Content = Topmost ? "Pin: On" : "Pin: Off";
        PinBtn.Foreground = (Brush)FindResource(Topmost ? "OkBrush" : "MutedBrush");
        PinBtn.BorderBrush = Topmost
            ? new SolidColorBrush(Color.FromArgb(0x70, 0x5E, 0xEA, 0xD4))
            : (Brush)FindResource("BorderBrushDark");
    }

    private void SoundBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.SoundEnabled = !_settings.SoundEnabled;
        if (!_settings.SoundEnabled)
            _synth?.SpeakAsyncCancelAll();
        UpdateSoundButtonUi();
        SaveSettings();
    }

    private void VoiceBtn_Click(object sender, RoutedEventArgs e)
    {
        SetVoiceOverlayVisible(VoiceOverlay.Visibility != Visibility.Visible);
    }

    private void VoiceCloseBtn_Click(object sender, RoutedEventArgs e) => SetVoiceOverlayVisible(false);

    private void VoiceOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => SetVoiceOverlayVisible(false);

    private void VoiceCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void VoiceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || _isSyncingVoiceUi)
            return;
        if (VoiceCombo.SelectedItem is string voiceName)
        {
            _settings.VoiceName = voiceName;
            ApplyVoiceSettings();
            SaveSettings();
        }
    }

    private void RateSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isInitialized || _isSyncingVoiceUi)
            return;
        int rate = (int)Math.Round(e.NewValue);
        _settings.Rate = rate;
        RateValueText.Text = FormatRate(rate);
        ApplyVoiceSettings();
        SaveSettings();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isInitialized || _isSyncingVoiceUi)
            return;
        int volume = (int)Math.Round(e.NewValue);
        _settings.Volume = volume;
        VolumeValueText.Text = $"{volume}%";
        ApplyVoiceSettings();
        SaveSettings();
    }

    private void TestVoiceBtn_Click(object sender, RoutedEventArgs e)
    {
        Speak("Alpha, Imminent, Juliet", force: true);
    }

    private void ResetVoiceBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.VoiceName = _installedVoices.FirstOrDefault();
        _settings.Rate = DefaultRate;
        _settings.Volume = DefaultVolume;
        InitVoiceUi();
        ApplyVoiceSettings();
        SaveSettings();
    }

    private void TabTranslatorBtn_Click(object sender, RoutedEventArgs e) => SetActiveTab(ActiveTab.Translator);

    private void TabGuideBtn_Click(object sender, RoutedEventArgs e) => SetActiveTab(ActiveTab.Guide);

    private void TabChangelogBtn_Click(object sender, RoutedEventArgs e) => SetActiveTab(ActiveTab.Changelog);

    private void TabDisclaimerBtn_Click(object sender, RoutedEventArgs e) => SetActiveTab(ActiveTab.Disclaimer);

    private async void CheckUpdatesBtn_Click(object sender, RoutedEventArgs e) =>
        await CheckForUpdatesAsync(silentIfUpToDate: false);

    private void UpdateLaterBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloadingUpdate)
            return;
        UpdateOverlay.Visibility = Visibility.Collapsed;
    }

    private void UpdateOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isDownloadingUpdate)
            UpdateOverlay.Visibility = Visibility.Collapsed;
    }

    private void UpdateCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void UpdateOpenGithubBtn_Click(object sender, RoutedEventArgs e)
    {
        string url = _pendingUpdate?.ReleaseUrl ?? "https://github.com/Komiynthoni/mayhem-tools/releases";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser errors
        }
    }

    private async void UpdateInstallBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null || _isDownloadingUpdate)
            return;

        _isDownloadingUpdate = true;
        UpdateInstallBtn.IsEnabled = false;
        UpdateLaterBtn.IsEnabled = false;
        UpdateCloseBtn.IsEnabled = false;
        UpdateProgressText.Foreground = (Brush)FindResource("OkBrush");
        UpdateProgressText.Text = "Downloading update... 0%";
        UpdateProgressText.Visibility = Visibility.Visible;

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
            UpdateProgressText.Foreground = (Brush)FindResource("DangerBrush");
            UpdateProgressText.Text = "Download failed. Try opening GitHub instead.";
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void GitHubLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch errors
        }
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        if (UpdateOverlay.Visibility == Visibility.Visible)
        {
            if (!_isDownloadingUpdate)
                UpdateOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        if (VoiceOverlay.Visibility == Visibility.Visible)
        {
            SetVoiceOverlayVisible(false);
            e.Handled = true;
            return;
        }

        if (TranslatorView.Visibility == Visibility.Visible)
        {
            CodeInput.Text = string.Empty;
            _synth?.SpeakAsyncCancelAll();
            CodeInput.Focus();
        }
    }
}
