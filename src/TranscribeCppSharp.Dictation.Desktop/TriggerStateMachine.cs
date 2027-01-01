namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>How the global shortcut drives dictation.</summary>
internal enum ShortcutMode
{
    /// <summary>One activation starts dictation, the next one stops it.</summary>
    Toggle,

    /// <summary>Holding the shortcut dictates; releasing it stops dictation.</summary>
    Hold,
}

/// <summary>An activation reported by the shortcut backend or the tray.</summary>
internal enum TriggerEvent
{
    /// <summary>The shortcut key (or chord) was pressed.</summary>
    Press,

    /// <summary>The shortcut key (or chord) was released.</summary>
    Release,

    /// <summary>The tray/menu requested a toggle.</summary>
    Toggle,
}

/// <summary>What the controller should do in response to a trigger.</summary>
internal enum TriggerAction
{
    /// <summary>Nothing to do.</summary>
    None,

    /// <summary>Start a dictation run.</summary>
    Start,

    /// <summary>Stop the current dictation run and finalise its text.</summary>
    Stop,
}

/// <summary>
/// Pure toggle/hold state machine. Not thread-safe: the controller serialises
/// calls under its own lock.
/// </summary>
internal sealed class TriggerStateMachine
{
    public TriggerStateMachine(ShortcutMode mode)
    {
        Mode = mode;
    }

    public ShortcutMode Mode { get; }

    public bool IsActive { get; private set; }

    public TriggerAction Handle(TriggerEvent trigger)
    {
        switch (trigger)
        {
            case TriggerEvent.Press when Mode == ShortcutMode.Hold:
                if (IsActive)
                {
                    return TriggerAction.None;
                }

                IsActive = true;
                return TriggerAction.Start;

            case TriggerEvent.Release when Mode == ShortcutMode.Hold:
                if (!IsActive)
                {
                    return TriggerAction.None;
                }

                IsActive = false;
                return TriggerAction.Stop;

            case TriggerEvent.Press:
            case TriggerEvent.Toggle:
                if (IsActive)
                {
                    IsActive = false;
                    return TriggerAction.Stop;
                }

                IsActive = true;
                return TriggerAction.Start;

            default:
                // Toggle mode ignores releases; hold mode ignores nothing else.
                return TriggerAction.None;
        }
    }

    /// <summary>
    /// Marks the run as finished after an error, a timeout or a natural end so
    /// the next activation starts cleanly.
    /// </summary>
    public void Reset() => IsActive = false;
}
