namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Pure mapping from shortcut modifiers to X11 modifier masks, including the
/// CapsLock/NumLock variants an <c>XGrabKey</c> call needs.
/// </summary>
internal static class X11ModifierMasks
{
    internal const int ShiftMask = 1 << 0;
    internal const int LockMask = 1 << 1;
    internal const int ControlMask = 1 << 2;
    internal const int Mod1Mask = 1 << 3;
    internal const int Mod2Mask = 1 << 4;
    internal const int Mod4Mask = 1 << 6;

    internal static int ToMask(KeyModifiers modifiers)
    {
        int mask = 0;
        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            mask |= ShiftMask;
        }

        if (modifiers.HasFlag(KeyModifiers.Ctrl))
        {
            mask |= ControlMask;
        }

        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            mask |= Mod1Mask;
        }

        if (modifiers.HasFlag(KeyModifiers.Super))
        {
            mask |= Mod4Mask;
        }

        return mask;
    }

    /// <summary>
    /// Returns the four masks that match the chord whatever the state of CapsLock
    /// (LockMask) and NumLock (Mod2Mask): base, base|Lock, base|Mod2 and both.
    /// </summary>
    internal static int[] WithLockVariants(int baseMask)
    {
        int[] variants =
        [
            baseMask,
            baseMask | LockMask,
            baseMask | Mod2Mask,
            baseMask | LockMask | Mod2Mask,
        ];

        return variants.Distinct().ToArray();
    }
}
