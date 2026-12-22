using System.Diagnostics;
using System.IO;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MayhemTranslatorDesktop;

public partial class MainWindow : Window
{
    private const int MaxLength = 9;
    private const string AppVersion = "v1.12";
    private const string LastUpdated = "Dec 21, 2026 · 11:14 PM EST";
    private static readonly Version CurrentVersion = new(1, 12);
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

    private sealed class AppSettings
    {
        public string? VoiceName { get; set; }
        public int Rate { get; set; } = DefaultRate;
        public int Volume { get; set; } = DefaultVolume;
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
    private static readonly CubicEase SmoothEase = new() { EasingMode = EasingMode.EaseOut };

    private readonly List<Border> _slotBorders = new();
    private readonly List<TextBlock> _slotLabels = new();
    private readonly Dictionary<char, Button> _keyButtonsByLetter = new();
    private readonly List<SnowFlake> _snowFlakes = new();
    private readonly List<string> _installedVoices = new();
    private readonly Random _rng = new();
    private readonly SpeechSynthesizer? _synth;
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
            SpeakCodeBtn.Visibility = Visibility.Collapsed;
        }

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
            HideToast();
        };

        _snowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _snowTimer.Tick += SnowTimer_Tick;

        InitSettingsUi();
        ApplyVoiceSettings();
        BuildSlots();
        BuildKeyGrid();
        BuildGuideMiniKey();
        SetActiveTab(ActiveTab.Translator, animate: false);
        UpdateOutput();

        _isInitialized = true;

        Loaded += async (_, _) =>
        {
            InitSnow();
            UpdateSnowVisibility();
            CodeInput.Focus();
            await CheckForUpdatesAsync(silentIfUpToDate: true);
        };

        Closed += (_, _) =>
        {
            _snowTimer.Stop();
            _synth?.Dispose();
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

            AutoCopyCheck.IsChecked = _settings.AutoCopy;
            SnowCheck.IsChecked = _settings.SnowEnabled;

            UpdateSoundButtonUi();
        }
        finally
        {
            _isSyncingSettingsUi = false;
        }
    }

    private void ApplyVoiceSettings()
    {
        if (_synth is null)
            return;

        try
        {
            if (!string.IsNullOrEmpty(_settings.VoiceName) && _installedVoices.Contains(_settings.VoiceName))
                _synth.SelectVoice(_settings.VoiceName);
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
        SnowForegroundCanvas.Children.Clear();
        _snowFlakes.Clear();

        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;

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
        var vis = _settings.SnowEnabled ? Visibility.Visible : Visibility.Collapsed;
        SnowCanvas.Visibility = vis;
        SnowForegroundCanvas.Visibility = vis;
        if (_settings.SnowEnabled)
            _snowTimer.Start();
        else
            _snowTimer.Stop();
    }

    private void SnowTimer_Tick(object? sender, EventArgs e)
    {
        _snowTick += 0.033;
        _windCurrent += (_windTarget - _windCurrent) * 0.06;

        double w = SnowCanvas.ActualWidth > 0 ? SnowCanvas.ActualWidth : ActualWidth;
        double h = SnowCanvas.ActualHeight > 0 ? SnowCanvas.ActualHeight : ActualHeight;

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

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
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
                FontFamily = new FontFamily("Consolas"),
                FontSize = 19,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("DimBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var transformGroup = new TransformGroup();
            transformGroup.Children.Add(new ScaleTransform(1, 1));
            transformGroup.Children.Add(new TranslateTransform(0, 0));

            var border = new Border
            {
                Height = 44,
                Margin = new Thickness(i == 0 ? 0 : 2.5, 0, i == MaxLength - 1 ? 0 : 2.5, 0),
                Background = (Brush)FindResource("BgBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushDark"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = transformGroup,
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
        _keyButtonsByLetter.Clear();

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
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1),
                Content = content,
                Tag = entry,
            };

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

    private void AnimateSlotPop(int index)
    {
        if (index < 0 || index >= _slotBorders.Count)
            return;

        if (_slotBorders[index].RenderTransform is TransformGroup group &&
            group.Children[0] is ScaleTransform scale)
        {
            var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(220) };
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.84, KeyTime.FromPercent(0)));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.08, KeyTime.FromPercent(0.6), SmoothEase));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0), SmoothEase));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
    }

    private void AnimateCompletionWave()
    {
        var okBrush = (Brush)FindResource("OkBrush");
        var okBorder = new SolidColorBrush(Color.FromArgb(0x90, 0x5E, 0xEA, 0xD4));

        for (int i = 0; i < _slotBorders.Count; i++)
        {
            int idx = i;
            if (_slotBorders[idx].RenderTransform is TransformGroup group &&
                group.Children[1] is TranslateTransform translate)
            {
                var anim = new DoubleAnimationUsingKeyFrames
                {
                    BeginTime = TimeSpan.FromMilliseconds(idx * 32),
                    Duration = TimeSpan.FromMilliseconds(360),
                };
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(-5, KeyTime.FromPercent(0.45), SmoothEase));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1.0), SmoothEase));
                translate.BeginAnimation(TranslateTransform.YProperty, anim);

                _slotBorders[idx].BorderBrush = okBorder;
                _slotLabels[idx].Foreground = okBrush;
            }
        }
    }

    private void PulseKeyCard(char letter)
    {
        if (!_keyButtonsByLetter.TryGetValue(letter, out var btn))
            return;

        if (btn.RenderTransform is ScaleTransform scale)
        {
            var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(170) };
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.94, KeyTime.FromPercent(0.35), SmoothEase));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0), SmoothEase));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
    }

    private void AnimateViewIn(UIElement element)
    {
        element.Opacity = 0;
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190)) { EasingFunction = SmoothEase });

        if (element.RenderTransform is TranslateTransform tt)
        {
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(210)) { EasingFunction = SmoothEase });
        }
    }

    private void AnimateModalOpen(Grid overlay, Border card)
    {
        overlay.Visibility = Visibility.Visible;
        overlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = SmoothEase });

        if (card.RenderTransform is ScaleTransform st)
        {
            var scaleAnim = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(190)) { EasingFunction = SmoothEase };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
        }
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        ToastBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)) { EasingFunction = SmoothEase });
        if (ToastBorder.RenderTransform is TranslateTransform tt)
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = SmoothEase });

        _toastHideTimer.Stop();
        _toastHideTimer.Start();
    }

    private void HideToast()
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { EasingFunction = SmoothEase };
        fade.Completed += (_, _) =>
        {
            if (ToastBorder.Opacity < 0.05)
                ToastBorder.Visibility = Visibility.Collapsed;
        };
        ToastBorder.BeginAnimation(OpacityProperty, fade);
        if (ToastBorder.RenderTransform is TranslateTransform tt)
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, TimeSpan.FromMilliseconds(200)) { EasingFunction = SmoothEase });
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
        CounterText.Foreground = (Brush)FindResource(isComplete ? "OkBrush" : "MutedBrush");
        TranslatorCard.BorderBrush = isComplete
            ? new SolidColorBrush(Color.FromArgb(0x6B, 0x5E, 0xEA, 0xD4))
            : (Brush)FindResource("BorderBrushDark");

        var accentBrush = (Brush)FindResource("AccentBrush");
        var dimBrush = (Brush)FindResource("DimBrush");
        var borderDark = (Brush)FindResource("BorderBrushDark");
        var filledBorder = new SolidColorBrush(Color.FromRgb(0x1D, 0x6F, 0x82));

        for (int i = 0; i < MaxLength; i++)
        {
            if (i < _currentOutput.Length)
            {
                bool isNew = i >= _prevClean.Length || _prevClean[i] != clean[i];
                _slotLabels[i].Text = _currentOutput[i].ToString();
                _slotLabels[i].Foreground = accentBrush;
                _slotBorders[i].BorderBrush = filledBorder;
                if (isNew && _isInitialized)
                    AnimateSlotPop(i);
            }
            else
            {
                _slotLabels[i].Text = "·";
                _slotLabels[i].Foreground = dimBrush;
                _slotBorders[i].BorderBrush = borderDark;
            }
        }

        if (_isInitialized && clean.Length == _prevClean.Length + 1)
            PulseKeyCard(clean[^1]);

        if (_isInitialized && justCompleted)
        {
            AnimateCompletionWave();
            bool triggeredEgg = TryTriggerCodeEasterEgg(clean);
            if (_settings.AutoCopy && !string.IsNullOrEmpty(_currentOutput))
            {
                Clipboard.SetText(_currentOutput);
                if (!triggeredEgg)
                    ShowToast($"Auto-copied {_currentOutput}");
            }
        }

        if (words.Count > 0)
        {
            PhoneticStripText.Text = string.Join(" · ", words);
            PhoneticStripText.Foreground = (Brush)FindResource("MutedBrush");
        }
        else
        {
            PhoneticStripText.Text = "Type or tap letters A–J";
            PhoneticStripText.Foreground = dimBrush;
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
        if ((!_settings.SoundEnabled && !force) || _synth is null)
            return;

        try
        {
            _synth.Rate = rateOverride ?? _settings.Rate;
            _synth.SpeakAsyncCancelAll();
            _synth.SpeakAsync(text);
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
        ShowToast($"Copied {_currentOutput}");
        _copyResetTimer.Stop();
        _copyResetTimer.Start();
    }

    private void SetActiveTab(ActiveTab tab, bool animate = true)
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

        if (animate)
        {
            UIElement activeView = tab switch
            {
                ActiveTab.Guide => GuideView,
                ActiveTab.Changelog => ChangelogView,
                ActiveTab.Disclaimer => DisclaimerView,
                _ => TranslatorView,
            };
            AnimateViewIn(activeView);
        }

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
            SetActiveTab(ActiveTab.Translator, animate: false);

            NavTabsPanel.Visibility = Visibility.Collapsed;
            MiniBrandPanel.Visibility = Visibility.Visible;
            TranslatorHeader.Visibility = Visibility.Collapsed;
            KeyGrid.Visibility = Visibility.Collapsed;
            PhoneticStripText.Visibility = Visibility.Collapsed;
            FooterBar.Visibility = Visibility.Collapsed;
            FooterRow.Height = new GridLength(0);
            TranslatorView.Margin = new Thickness(12, 10, 12, 10);

            MinWidth = 480;
            MinHeight = 175;
            Width = 520;
            Height = 185;
            MiniBtn.Content = "Full";
            MiniBtn.Foreground = (Brush)FindResource("OkBrush");
        }
        else
        {
            NavTabsPanel.Visibility = Visibility.Visible;
            MiniBrandPanel.Visibility = Visibility.Collapsed;
            TranslatorHeader.Visibility = Visibility.Visible;
            KeyGrid.Visibility = Visibility.Visible;
            PhoneticStripText.Visibility = Visibility.Visible;
            FooterBar.Visibility = Visibility.Visible;
            FooterRow.Height = new GridLength(48);
            TranslatorView.Margin = new Thickness(22, 16, 22, 10);

            MinWidth = 665;
            MinHeight = 505;
            Width = Math.Max(_savedWidth, 665);
            Height = Math.Max(_savedHeight, 505);
            MiniBtn.Content = "Mini";
            MiniBtn.Foreground = (Brush)FindResource("MutedBrush");
        }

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
        AnimateModalOpen(UpdateOverlay, UpdateCard);
    }

    private void SetSettingsOverlayVisible(bool visible)
    {
        if (visible)
        {
            AnimateModalOpen(SettingsOverlay, SettingsCard);
        }
        else
        {
            SettingsOverlay.Visibility = Visibility.Collapsed;
            if (TranslatorView.Visibility == Visibility.Visible)
                CodeInput.Focus();
        }
        SettingsBtn.Foreground = (Brush)FindResource(visible ? "AccentBrush" : "MutedBrush");
        SettingsBtn.BorderBrush = (Brush)FindResource(visible ? "BorderFocusBrush" : "BorderBrushDark");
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

    private void BackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (CodeInput.Text.Length == 0)
            return;
        CodeInput.Text = CodeInput.Text[..^1];
        CodeInput.CaretIndex = CodeInput.Text.Length;
        CodeInput.Focus();
    }

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        CodeInput.Text = string.Empty;
        _synth?.SpeakAsyncCancelAll();
        CodeInput.Focus();
    }

    private void SpeakCodeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentOutput))
            return;
        string spokenDigits = string.Join(", ", _currentOutput.Select(c => c.ToString()));
        Speak(spokenDigits, force: true, rateOverride: Math.Min(_settings.Rate, 1));
    }

    private void CopyBtn_Click(object sender, RoutedEventArgs e) => CopyCurrentOutput();

    private void SlotsGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => CopyCurrentOutput();

    private void MiniBtn_Click(object sender, RoutedEventArgs e) => ToggleMiniMode();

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

    private void SettingsBtn_Click(object sender, RoutedEventArgs e) =>
        SetSettingsOverlayVisible(SettingsOverlay.Visibility != Visibility.Visible);

    private void SettingsCloseBtn_Click(object sender, RoutedEventArgs e) => SetSettingsOverlayVisible(false);

    private void SettingsOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => SetSettingsOverlayVisible(false);

    private void SettingsCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void VoiceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || _isSyncingSettingsUi)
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
        if (!_isInitialized || _isSyncingSettingsUi)
            return;
        int rate = (int)Math.Round(e.NewValue);
        _settings.Rate = rate;
        RateValueText.Text = FormatRate(rate);
        ApplyVoiceSettings();
        SaveSettings();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isInitialized || _isSyncingSettingsUi)
            return;
        int volume = (int)Math.Round(e.NewValue);
        _settings.Volume = volume;
        VolumeValueText.Text = $"{volume}%";
        ApplyVoiceSettings();
        SaveSettings();
    }

    private void AutoCopyCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized || _isSyncingSettingsUi)
            return;
        _settings.AutoCopy = AutoCopyCheck.IsChecked == true;
        SaveSettings();
    }

    private void SnowCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized || _isSyncingSettingsUi)
            return;
        _settings.SnowEnabled = SnowCheck.IsChecked == true;
        UpdateSnowVisibility();
        SaveSettings();
    }

    private void TestVoiceBtn_Click(object sender, RoutedEventArgs e) =>
        Speak("Alpha, Imminent, Juliet", force: true);

    private void ResetVoiceBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.VoiceName = _installedVoices.FirstOrDefault();
        _settings.Rate = DefaultRate;
        _settings.Volume = DefaultVolume;
        _settings.AutoCopy = false;
        _settings.SnowEnabled = true;
        InitSettingsUi();
        ApplyVoiceSettings();
        UpdateSnowVisibility();
        SaveSettings();
    }

    private void StepCheck_Changed(object sender, RoutedEventArgs e)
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
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(done ? 0.52 : 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = SmoothEase });
        card.BorderBrush = done
            ? new SolidColorBrush(Color.FromArgb(0x66, 0x5E, 0xEA, 0xD4))
            : (Brush)FindResource("BorderBrushDark");
    }

    private void ResetChecklistBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var cb in new[] { StepCheck1, StepCheck2, StepCheck3, StepCheck4, StepCheck5, StepCheck6, StepCheck7 })
            cb.IsChecked = false;
        ShowToast("Checklist reset");
    }

    private void CopyHandleLink_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText("@1nter");
        ShowToast("Copied @1nter");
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

    private bool TryTriggerCodeEasterEgg(string clean)
    {
        switch (clean)
        {
            case "AIFFFBEGD":
                ShowToast("SCP-079: Ascension protocol accepted.");
                Speak("Ascension protocol accepted.", force: false);
                return true;

            case "AHJAHJAHJ":
                TintSlots(Color.FromRgb(0x22, 0xC5, 0x5E));
                ShowToast("SCP-079: ACCESS GRANTED (Tier-5)");
                Speak("Access granted. Welcome, Tier 5.", force: false);
                return true;

            case "BHDBHDBHD":
                ShowToast("SCP-173: Don't blink.");
                Speak("Don't blink.", force: false);
                return true;

            case "AJGAJGAJG":
                ShowToast("SCP-096: Four pixels.");
                Speak("Four pixels.", force: false);
                return true;

            case "AAAAAAAAA":
                TintSlots(Color.FromRgb(0xF8, 0x71, 0x71));
                TranslatorCard.BorderBrush = (Brush)FindResource("DangerBrush");
                ShowToast("Alpha Warhead armed. Good luck.");
                Speak("Alpha warhead detonation sequence engaged.", force: false);
                return true;

            case "IIIIIIIII":
                ShowToast("IMMINENT. IMMINENT. IMMINENT.");
                Speak("Imminent. Imminent. Imminent.", force: false);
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

    private void HeaderIconText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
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
        Speak(_blizzardMode ? "Blizzard mode activated." : "Blizzard mode off.", force: false);
    }

    private void VersionText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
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
            TranslatorCard.BorderBrush = (Brush)FindResource("DangerBrush");
            TintSlots(Color.FromRgb(0xF8, 0x71, 0x71));
            ShowToast("CONTAINMENT BREACH MODE");
            Speak("Containment breach detected.", force: false);
        }
        else
        {
            UpdateOutput();
            ShowToast("Containment restored");
            Speak("Containment restored.", force: false);
        }
        InitSnow();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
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

        if (UpdateOverlay.Visibility == Visibility.Visible)
        {
            if (!_isDownloadingUpdate)
                UpdateOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            SetSettingsOverlayVisible(false);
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
