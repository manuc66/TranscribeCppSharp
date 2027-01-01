using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>
/// Properties of the trigger state machine over arbitrary event sequences.
/// </summary>
public class TriggerStateMachineProperties
{
    private static TriggerEvent EventFor(int seed) => ((seed & 0x7FFFFFFF) % 3) switch
    {
        0 => TriggerEvent.Press,
        1 => TriggerEvent.Release,
        _ => TriggerEvent.Toggle,
    };

    [Property(MaxTest = 300)]
    public bool AnySequenceOnlyEmitsActionThatMatchesTheTransition(bool hold, int[] seeds)
    {
        var mode = hold ? ShortcutMode.Hold : ShortcutMode.Toggle;
        var machine = new TriggerStateMachine(mode);

        foreach (int seed in seeds)
        {
            bool before = machine.IsActive;
            TriggerAction action = machine.Handle(EventFor(seed));
            bool after = machine.IsActive;

            if (action == TriggerAction.Start)
            {
                Assert.False(before, "Start emitted while already active");
                Assert.True(after, "Start must leave the machine active");
            }
            else if (action == TriggerAction.Stop)
            {
                Assert.True(before, "Stop emitted while idle");
                Assert.False(after, "Stop must leave the machine idle");
            }
            else
            {
                Assert.Equal(before, after);
            }
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool ToggleModeReleasesNeverChangeState(int[] seeds)
    {
        var machine = new TriggerStateMachine(ShortcutMode.Toggle);

        foreach (int seed in seeds)
        {
            TriggerEvent trigger = EventFor(seed);
            if (trigger != TriggerEvent.Release)
            {
                machine.Handle(trigger);
                continue;
            }

            bool before = machine.IsActive;
            Assert.Equal(TriggerAction.None, machine.Handle(trigger));
            Assert.Equal(before, machine.IsActive);
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool ToggleModeStartsAndStopsAlternate(int[] seeds)
    {
        var machine = new TriggerStateMachine(ShortcutMode.Toggle);
        int activeStarts = 0;
        bool active = false;

        foreach (int seed in seeds)
        {
            TriggerEvent trigger = EventFor(seed);
            if (trigger == TriggerEvent.Release)
            {
                continue;
            }

            TriggerAction action = machine.Handle(trigger);
            if (active)
            {
                Assert.Equal(TriggerAction.Stop, action);
                active = false;
            }
            else
            {
                Assert.Equal(TriggerAction.Start, action);
                active = true;
                activeStarts++;
            }
        }

        Assert.Equal(active, machine.IsActive);
        Assert.InRange(activeStarts - (active ? 1 : 0), 0, activeStarts);

        return true;
    }

    [Property(MaxTest = 200)]
    public bool HoldModePressIsTheOnlyWayToStartAndReleaseOnlyStopsWhileHeld(int[] seeds)
    {
        var machine = new TriggerStateMachine(ShortcutMode.Hold);

        foreach (int seed in seeds)
        {
            TriggerEvent trigger = EventFor(seed);
            bool before = machine.IsActive;
            switch (trigger)
            {
                case TriggerEvent.Release:
                    Assert.Equal(before ? TriggerAction.Stop : TriggerAction.None, machine.Handle(trigger));
                    Assert.False(machine.IsActive);
                    break;
                case TriggerEvent.Press:
                    Assert.Equal(before ? TriggerAction.None : TriggerAction.Start, machine.Handle(trigger));
                    Assert.True(machine.IsActive);
                    break;
                default:
                    Assert.Equal(before ? TriggerAction.Stop : TriggerAction.Start, machine.Handle(trigger));
                    Assert.Equal(!before, machine.IsActive);
                    break;
            }
        }

        return true;
    }

    [Property(MaxTest = 100)]
    public bool ResetAlwaysReturnsToIdle(bool hold, int[] seeds)
    {
        var machine = new TriggerStateMachine(hold ? ShortcutMode.Hold : ShortcutMode.Toggle);
        TriggerEvent[] events = seeds.Select(EventFor).ToArray();
        if (events.Length > 0 && events[^1] == TriggerEvent.Release && machine.IsActive)
        {
            machine.Handle(TriggerEvent.Release);
        }

        foreach (TriggerEvent trigger in events)
        {
            machine.Handle(trigger);
        }

        machine.Reset();
        Assert.False(machine.IsActive);
        Assert.Equal(TriggerAction.Start, machine.Handle(TriggerEvent.Press));

        return true;
    }
}
