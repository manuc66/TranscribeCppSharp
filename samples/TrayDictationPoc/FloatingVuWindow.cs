using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace TrayDictationPoc;

/// <summary>Visual state shown by the floating dictation indicator.</summary>
internal enum DictationUiState
{
    Idle,
    Loading,
    Listening,
    Processing,
    Copied,
    NoText,
    Error,
}

/// <summary>
/// Small always-on-top floating icon with a state label and a VU meter. Left
/// click toggles dictation, right-drag moves the window.
/// </summary>
internal sealed class FloatingVuWindow : Window
{
    private readonly VuMeter _vu = new() { Width = 52, Height = 10, VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _dot = new()
    {
        Width = 8,
        Height = 8,
        Fill = Brushes.Gray,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly TextBlock _label = new()
    {
        Text = "🎙️ PRÊT",
        FontSize = 10,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _resetTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private float _targetLevel;
    private float _shownLevel;

    public event EventHandler? ToggleRequested;

    public FloatingVuWindow()
    {
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        ToolTip.SetTip(this, "TranscribeCppSharp Dictation — click to toggle, right-drag to move");

        var icon = new Image
        {
            Width = 16,
            Height = 16,
            Source = new Bitmap(AssetLoader.Open(new Uri("avares://TrayDictationPoc/Assets/icon.png"))),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, _dot, _label, _vu },
        };
        Content = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F01F1F1F")),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(8, 6, 10, 6),
            Child = stack,
        };

        _timer.Tick += (_, _) =>
        {
            _shownLevel = MathF.Max(_targetLevel, _shownLevel * 0.85f);
            _vu.Level = _shownLevel;
        };
        _resetTimer.Tick += (_, _) =>
        {
            _resetTimer.Stop();
            SetState(DictationUiState.Idle, 0f);
        };
    }

    public void SetState(DictationUiState state, float rms)
    {
        Dispatcher.UIThread.Post(() =>
        {
            (_label.Text, _dot.Fill) = state switch
            {
                DictationUiState.Listening => ("🎤 PARLEZ", Brushes.LimeGreen),
                DictationUiState.Loading => ("⏳ CHARGEMENT…", Brushes.Orange),
                DictationUiState.Processing => ("⚙️ FINALISATION…", Brushes.DodgerBlue),
                DictationUiState.Copied => ("✅ COPIÉ", Brushes.DeepSkyBlue),
                DictationUiState.NoText => ("🔇 AUCUN TEXTE", Brushes.Goldenrod),
                DictationUiState.Error => ("❌ ERREUR", Brushes.Red),
                _ => ("🎙️ PRÊT", Brushes.Gray),
            };
            _targetLevel = state == DictationUiState.Listening ? ToLevel(rms) : 0f;

            _resetTimer.Stop();
            if (state is DictationUiState.Copied or DictationUiState.NoText or DictationUiState.Error)
            {
                _resetTimer.Start();
            }
        });
    }

    public void SetStatus(string status)
    {
        Dispatcher.UIThread.Post(() => ToolTip.SetTip(this, $"TranscribeCppSharp Dictation — {status}"));
    }

    private static float ToLevel(float rms)
    {
        if (rms <= 1e-6f)
        {
            return 0f;
        }

        float db = 20f * MathF.Log10(rms);
        return Math.Clamp((db + 48f) / 48f, 0f, 1f);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Screens.Primary is { } screen)
        {
            PixelRect area = screen.WorkingArea;
            Position = new PixelPoint(Math.Max(area.X, area.Right - 190), area.Y + 24);
        }

        _timer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _resetTimer.Stop();
        base.OnClosed(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPoint point = e.GetCurrentPoint(this);
        if (point.Properties.IsLeftButtonPressed)
        {
            ToggleRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (point.Properties.IsRightButtonPressed)
        {
            BeginMoveDrag(e);
            e.Handled = true;
        }
    }
}

internal sealed class VuMeter : Control
{
    public static readonly StyledProperty<float> LevelProperty =
        AvaloniaProperty.Register<VuMeter, float>(nameof(Level));

    static VuMeter()
    {
        AffectsRender<VuMeter>(LevelProperty);
    }

    public float Level
    {
        get => GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        Rect bounds = new(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#2A2D31")), bounds);
        double width = Math.Clamp(Level, 0f, 1f) * bounds.Width;
        if (width <= 0)
        {
            return;
        }

        IBrush brush = Level > 0.85f
            ? Brushes.OrangeRed
            : Level > 0.65f ? Brushes.Gold : Brushes.LimeGreen;
        context.FillRectangle(brush, new Rect(0, 0, width, bounds.Height));
    }
}
