using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>Visual state shown by the floating dictation indicator.</summary>
internal enum DictationUiState
{
    Idle,
    Loading,
    Listening,
    Processing,
    Pasted,
    Copied,
    NoText,
    Error,
}

/// <summary>
/// Small always-on-top floating icon with a state label and a VU meter. Drag
/// the pill to move it, click the icon to toggle dictation, click × to hide it
/// to the tray.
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
    private readonly DispatcherTimer _savePositionTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly FloatingIndicatorPosition? _savedPosition;
    private readonly Action<FloatingIndicatorPosition>? _savePosition;
    private PixelPoint? _lastPosition;
    private bool _positionInitialized;
    private float _targetLevel;
    private float _shownLevel;

    public event EventHandler? ToggleRequested;
    public event EventHandler? HideRequested;

    public FloatingVuWindow(
        FloatingIndicatorPosition? savedPosition = null,
        Action<FloatingIndicatorPosition>? savePosition = null)
    {
        _savedPosition = savedPosition;
        _savePosition = savePosition;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        // Prevent the indicator from stealing focus from the target app before auto-paste.
        ShowActivated = false;
        Focusable = false;
        ToolTip.SetTip(this, "Glisser pour déplacer · icône = dicter · × = masquer vers le tray");

        var icon = new Image
        {
            Width = 16,
            Height = 16,
            Source = new Bitmap(AssetLoader.Open(new Uri("avares://TranscribeCppSharp.Dictation.Desktop/Assets/icon.png"))),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(icon, "Dicter / arrêter");
        icon.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(icon).Properties.IsLeftButtonPressed)
            {
                ToggleRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
            }
        };

        var close = new TextBlock
        {
            Text = "×",
            FontSize = 14,
            Foreground = Brushes.LightGray,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(close, "Masquer vers le tray");
        close.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(close).Properties.IsLeftButtonPressed)
            {
                HideRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
            }
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, _dot, _label, _vu, close },
        };
        var border = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F01F1F1F")),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(8, 6, 8, 6),
            Child = stack,
        };
        border.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(border).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
                e.Handled = true;
            }
        };
        Content = border;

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
        _savePositionTimer.Tick += (_, _) =>
        {
            _savePositionTimer.Stop();
            PersistPosition();
        };
        PositionChanged += (_, e) =>
        {
            if (!_positionInitialized)
            {
                return;
            }

            _lastPosition = e.Point;
            _savePositionTimer.Stop();
            _savePositionTimer.Start();
        };
    }

    /// <summary>Flush the current position (called before hiding or closing).</summary>
    public void FlushPosition()
    {
        _savePositionTimer.Stop();
        PersistPosition();
    }

    private void PersistPosition()
    {
        if (_lastPosition is { } point)
        {
            _savePosition?.Invoke(new FloatingIndicatorPosition(point.X, point.Y));
        }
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
                DictationUiState.Pasted => ("✅ COLLÉ", Brushes.LimeGreen),
                DictationUiState.Copied => ("✅ COPIÉ", Brushes.DeepSkyBlue),
                DictationUiState.NoText => ("🔇 AUCUN TEXTE", Brushes.Goldenrod),
                DictationUiState.Error => ("❌ ERREUR", Brushes.Red),
                _ => ("🎙️ PRÊT", Brushes.Gray),
            };
            _targetLevel = state == DictationUiState.Listening ? ToLevel(rms) : 0f;

            _resetTimer.Stop();
            if (state is DictationUiState.Pasted or DictationUiState.Copied or DictationUiState.NoText or DictationUiState.Error)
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
        if (!_positionInitialized)
        {
            PixelPoint target = _lastPosition
                ?? (_savedPosition is { } saved && IsOnAnyScreen(new PixelPoint(saved.X, saved.Y))
                    ? new PixelPoint(saved.X, saved.Y)
                    : DefaultPosition());
            Position = target;
            _lastPosition = target;
            _positionInitialized = true;
        }
        else if (_lastPosition is { } last)
        {
            Position = last;
        }

        _timer.Start();

        // KWin can drop _NET_WM_STATE_ABOVE when the window is unmapped and
        // mapped again (Hide/Show); reassign the property after the map.
        Dispatcher.UIThread.Post(
            () =>
            {
                Topmost = false;
                Topmost = true;
            },
            DispatcherPriority.Background);
    }

    protected override void OnClosed(EventArgs e)
    {
        FlushPosition();
        _timer.Stop();
        _resetTimer.Stop();
        base.OnClosed(e);
    }

    private PixelPoint DefaultPosition()
    {
        if (Screens.Primary is { } screen)
        {
            PixelRect area = screen.WorkingArea;
            return new PixelPoint(Math.Max(area.X, area.Right - 190), area.Y + 24);
        }

        return new PixelPoint(100, 100);
    }

    private bool IsOnAnyScreen(PixelPoint point)
        => Screens.All.Any(screen =>
        {
            PixelRect area = screen.WorkingArea;
            return point.X >= area.X - 40
                && point.X < area.Right - 40
                && point.Y >= area.Y - 40
                && point.Y < area.Bottom - 40;
        });

    private void ApplyNoActivateHint()
    {
        // Best effort: avoid stealing focus from the app being dictated into.
        // ShowActivated/Focusable are set in the constructor; on Windows we also
        // set WS_EX_NOACTIVATE so clicks do not activate the window.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            IPlatformHandle? handle = TryGetPlatformHandle();
            if (handle is null || handle.Handle == IntPtr.Zero)
            {
                return;
            }

            const int gwlExStyle = -20;
            const nint wsExNoActivate = 0x08000000;
            nint style = GetWindowLongPtr(handle.Handle, gwlExStyle);
            _ = SetWindowLongPtr(handle.Handle, gwlExStyle, style | wsExNoActivate);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Non-Windows desktop or unexpected platform handle: ignore.
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(IntPtr hWnd, int nIndex, nint dwNewLong);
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
