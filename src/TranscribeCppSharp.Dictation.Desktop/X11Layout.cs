namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Layout constants of the Xlib event buffer used by <see cref="X11Shortcut"/>.
/// <c>XEvent</c> is 24 <c>long</c>s; <c>XKeyEvent.keycode</c> sits at byte
/// offset 84 on LP64 and 52 on ILP32.
/// </summary>
internal static class X11Layout
{
    internal static int EventBufferSize(int pointerSize) => pointerSize switch
    {
        4 or 8 => 24 * pointerSize,
        _ => throw new ArgumentOutOfRangeException(nameof(pointerSize), pointerSize, "Unsupported pointer size for the X11 event layout."),
    };

    internal static int KeycodeOffset(int pointerSize) => pointerSize switch
    {
        8 => 84,
        4 => 52,
        _ => throw new ArgumentOutOfRangeException(nameof(pointerSize), pointerSize, "Unsupported pointer size for the X11 event layout."),
    };
}
