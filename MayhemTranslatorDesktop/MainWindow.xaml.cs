using System.Speech.Synthesis;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MayhemTranslatorDesktop;

public partial class MainWindow : Window
{
    private const int MaxLength = 9;
    private const string AppVersion = "v1.1";
    private const string LastUpdated = "Dec 18, 2026 · 9:12 PM EST";
    private const double SprintDurationSeconds = 60.0;

    private sealed record CipherEntry(char Letter, string Word, string Spoken, char Digit);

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
    private readonly Random _rng = new();
    private readonly SpeechSynthesizer? _synth;
    private readonly DispatcherTimer _copyResetTimer;
    private readonly DispatcherTimer _snowTimer;
    private readonly DispatcherTimer _sprintTimer;

    private bool _soundEnabled = true;
    private bool _isUpdatingInput;
    private int _opacityIndex;
    private string _currentOutput = string.Empty;

    private double _sprintRemaining = SprintDurationSeconds;
    private DateTime _sprintLastTick;
    private bool _sprintRunning;
    private bool _announced30;
    private bool _announced10;

    public MainWindow()
    {
        InitializeComponent();

        VersionText.Text = $"{AppVersion} · Winter Edition · Last updated {LastUpdated}";

        try
        {
            _synth = new SpeechSynthesizer { Rate = 2 };
            _synth.SetOutputToDefaultAudioDevice();
        }
        catch
        {
            _synth = null;
            SoundBtn.Visibility = Visibility.Collapsed;
        }

        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            CopyBtn.Content = "Copy";
        };

        _snowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _snowTimer.Tick += SnowTimer_Tick;

        _sprintTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _sprintTimer.Tick += SprintTimer_Tick;

        BuildSlots();
        BuildKeyGrid();
        BuildGuideMiniKey();
        SetActiveTab(showGuide: false);
        UpdateOutput();
        UpdateTimerUI();

        Loaded += (_, _) =>
        {
            InitSnow();
            _snowTimer.Start();
            CodeInput.Focus();
        };

        Closed += (_, _) =>
        {
            _snowTimer.Stop();
            _sprintTimer.Stop();
            _synth?.Dispose();
        };
    }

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

    private void SprintTimer_Tick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        double delta = (now - _sprintLastTick).TotalSeconds;
        _sprintLastTick = now;

        _sprintRemaining = Math.Max(0, _sprintRemaining - delta);

        if (!_announced30 && _sprintRemaining <= 30.0 && _sprintRemaining > 29.0)
        {
            _announced30 = true;
            Speak("30 seconds");
        }
        else if (!_announced10 && _sprintRemaining <= 10.0 && _sprintRemaining > 9.0)
        {
            _announced10 = true;
            Speak("10 seconds");
        }

        if (_sprintRemaining <= 0)
        {
            _sprintRunning = false;
            _sprintTimer.Stop();
            Speak("Time is up");
        }

        UpdateTimerUI();
    }

    private void UpdateTimerUI()
    {
        var ts = TimeSpan.FromSeconds(_sprintRemaining);
        TimerDisplay.Text = $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 100}";

        if (_sprintRemaining <= 0)
        {
            TimerDisplay.Foreground = (Brush)FindResource("DangerBrush");
            TimerStartBtn.Content = "Restart";
        }
        else if (_sprintRemaining <= 15.0)
        {
            TimerDisplay.Foreground = (Brush)FindResource("WarnBrush");
            TimerStartBtn.Content = _sprintRunning ? "Pause" : "Resume";
        }
        else
        {
            TimerDisplay.Foreground = (Brush)FindResource(_sprintRunning ? "OkBrush" : "TextBrush");
            TimerStartBtn.Content = _sprintRunning
                ? "Pause"
                : (_sprintRemaining < SprintDurationSeconds ? "Resume" : "Start 60s");
        }
    }

    private void TimerStartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_sprintRemaining <= 0)
        {
            _sprintRemaining = SprintDurationSeconds;
            _announced30 = false;
            _announced10 = false;
        }

        if (_sprintRunning)
        {
            _sprintRunning = false;
            _sprintTimer.Stop();
        }
        else
        {
            _sprintRunning = true;
            _sprintLastTick = DateTime.UtcNow;
            _sprintTimer.Start();
        }

        UpdateTimerUI();
    }

    private void TimerResetBtn_Click(object sender, RoutedEventArgs e)
    {
        _sprintRunning = false;
        _sprintTimer.Stop();
        _sprintRemaining = SprintDurationSeconds;
        _announced30 = false;
        _announced10 = false;
        UpdateTimerUI();
    }

    private void Speak(string word)
    {
        if (!_soundEnabled || _synth is null)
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

    private void SetActiveTab(bool showGuide)
    {
        TranslatorView.Visibility = showGuide ? Visibility.Collapsed : Visibility.Visible;
        GuideView.Visibility = showGuide ? Visibility.Visible : Visibility.Collapsed;

        var surface = (Brush)FindResource("SurfaceBrush");
        var border = (Brush)FindResource("BorderBrushDark");
        var text = (Brush)FindResource("TextBrush");
        var muted = (Brush)FindResource("MutedBrush");

        TabTranslatorBtn.Background = showGuide ? Brushes.Transparent : surface;
        TabTranslatorBtn.BorderBrush = showGuide ? Brushes.Transparent : border;
        TabTranslatorBtn.Foreground = showGuide ? muted : text;

        TabGuideBtn.Background = showGuide ? surface : Brushes.Transparent;
        TabGuideBtn.BorderBrush = showGuide ? border : Brushes.Transparent;
        TabGuideBtn.Foreground = showGuide ? text : muted;

        if (!showGuide)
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
        _soundEnabled = !_soundEnabled;
        if (!_soundEnabled)
            _synth?.SpeakAsyncCancelAll();
        SoundBtn.Content = _soundEnabled ? "Sound: On" : "Sound: Off";
        SoundBtn.Foreground = (Brush)FindResource(_soundEnabled ? "MutedBrush" : "DimBrush");
    }

    private void TabTranslatorBtn_Click(object sender, RoutedEventArgs e) => SetActiveTab(showGuide: false);

    private void TabGuideBtn_Click(object sender, RoutedEventArgs e) => SetActiveTab(showGuide: true);

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && TranslatorView.Visibility == Visibility.Visible)
        {
            CodeInput.Text = string.Empty;
            _synth?.SpeakAsyncCancelAll();
            CodeInput.Focus();
        }
    }
}
