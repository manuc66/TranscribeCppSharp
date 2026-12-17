using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace TranscribeCppSharp.UI.Controls;

/// <summary>Raised when the reader clicks the waveform at a media position.</summary>
public sealed class WaveformSeekEventArgs : EventArgs
{
    public WaveformSeekEventArgs(TimeSpan position)
    {
        Position = position;
    }

    /// <summary>The requested position in the audio file's timeline.</summary>
    public TimeSpan Position { get; }
}

/// <summary>
/// Draws the review waveform from precomputed peaks and turns a click into a
/// seek request. It is an ordinary Avalonia control with no new package, no
/// audio device and no decoder of its own; the view model supplies the peaks and
/// decides what a seek means for the player.
/// </summary>
public sealed class WaveformControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<float>?> PeaksProperty =
        AvaloniaProperty.Register<WaveformControl, IReadOnlyList<float>?>(nameof(Peaks));

    public static readonly StyledProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.Register<WaveformControl, TimeSpan>(nameof(Duration));

    public static readonly StyledProperty<TimeSpan> PositionProperty =
        AvaloniaProperty.Register<WaveformControl, TimeSpan>(nameof(Position));

    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<WaveformControl, IBrush?>(nameof(Background));

    public static readonly StyledProperty<IBrush?> WaveBrushProperty =
        AvaloniaProperty.Register<WaveformControl, IBrush?>(nameof(WaveBrush), Brushes.SteelBlue);

    public static readonly StyledProperty<IBrush?> CursorBrushProperty =
        AvaloniaProperty.Register<WaveformControl, IBrush?>(nameof(CursorBrush), Brushes.OrangeRed);

    static WaveformControl()
    {
        AffectsRender<WaveformControl>(
            PeaksProperty,
            DurationProperty,
            PositionProperty,
            BackgroundProperty,
            WaveBrushProperty,
            CursorBrushProperty);
    }

    /// <summary>The peak amplitudes, 0..1, or null when no waveform is loaded.</summary>
    public IReadOnlyList<float>? Peaks
    {
        get => GetValue(PeaksProperty);
        set => SetValue(PeaksProperty, value);
    }

    /// <summary>The audio file's length, used to map a click to a time.</summary>
    public TimeSpan Duration
    {
        get => GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    /// <summary>The position of the playback cursor, from the player's clock.</summary>
    public TimeSpan Position
    {
        get => GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public IBrush? WaveBrush
    {
        get => GetValue(WaveBrushProperty);
        set => SetValue(WaveBrushProperty, value);
    }

    public IBrush? CursorBrush
    {
        get => GetValue(CursorBrushProperty);
        set => SetValue(CursorBrushProperty, value);
    }

    /// <summary>Raised on a left click while a positive duration is known.</summary>
    public event EventHandler<WaveformSeekEventArgs>? SeekRequested;

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        Rect bounds = new(Bounds.Size);
        context.FillRectangle(Background ?? Brushes.Transparent, bounds);

        double middle = bounds.Height / 2;
        IReadOnlyList<float>? peaks = Peaks;
        if (peaks is not { Count: > 0 })
        {
            var baseline = new Pen(WaveBrush ?? Brushes.SteelBlue, 1);
            context.DrawLine(baseline, new Point(0, middle), new Point(bounds.Width, middle));
            return;
        }

        int columns = Math.Max(1, (int)Math.Floor(bounds.Width));
        var wavePen = new Pen(WaveBrush ?? Brushes.SteelBlue, 1);
        for (int x = 0; x < columns; x++)
        {
            int start = (int)((long)x * peaks.Count / columns);
            int end = (int)((long)(x + 1) * peaks.Count / columns);
            if (end <= start)
            {
                end = start + 1;
            }

            float peak = 0;
            for (int i = start; i < end && i < peaks.Count; i++)
            {
                peak = Math.Max(peak, peaks[i]);
            }

            double half = Math.Clamp(peak, 0f, 1f) * (middle - 1);
            if (half < 0.5)
            {
                half = 0.5;
            }

            context.DrawLine(
                wavePen,
                new Point(x + 0.5, middle - half),
                new Point(x + 0.5, middle + half));
        }

        if (Duration > TimeSpan.Zero)
        {
            double fraction = Math.Clamp(
                Position.TotalSeconds / Duration.TotalSeconds,
                0,
                1);
            double x = fraction * bounds.Width;
            var cursorPen = new Pen(CursorBrush ?? Brushes.OrangeRed, 1);
            context.DrawLine(cursorPen, new Point(x, 0), new Point(x, bounds.Height));
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEffectivelyEnabled
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || Duration <= TimeSpan.Zero
            || Bounds.Width <= 0)
        {
            return;
        }

        double fraction = Math.Clamp(e.GetPosition(this).X / Bounds.Width, 0, 1);
        TimeSpan position = TimeSpan.FromTicks((long)(Duration.Ticks * fraction));
        SeekRequested?.Invoke(this, new WaveformSeekEventArgs(position));
        e.Handled = true;
    }
}
