using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>
/// Example tests for the toggle/hold trigger state machine.
/// </summary>
public class TriggerStateMachineTests
{
    [Fact]
    public void ToggleModePressStartsThenStops()
    {
        var machine = new TriggerStateMachine(ShortcutMode.Toggle);

        Assert.Equal(TriggerAction.Start, machine.Handle(TriggerEvent.Press));
        Assert.True(machine.IsActive);
        Assert.Equal(TriggerAction.Stop, machine.Handle(TriggerEvent.Press));
        Assert.False(machine.IsActive);
    }

    [Fact]
    public void ToggleModeReleaseIsIgnored()
    {
        var machine = new TriggerStateMachine(ShortcutMode.Toggle);

        Assert.Equal(TriggerAction.None, machine.Handle(TriggerEvent.Release));
        Assert.Equal(TriggerAction.Start, machine.Handle(TriggerEvent.Press));
        Assert.Equal(TriggerAction.None, machine.Handle(TriggerEvent.Release));
        Assert.True(machine.IsActive);
    }

    [Fact]
    public void HoldModePressStartsReleaseStops()
    {
        var machine = new TriggerStateMachine(ShortcutMode.Hold);

        Assert.Equal(TriggerAction.Start, machine.Handle(TriggerEvent.Press));
        Assert.Equal(TriggerAction.Stop, machine.Handle(TriggerEvent.Release));
        Assert.False(machine.IsActive);
    }

    [Fact]
    public void HoldModeRepeatedPressAndIdleReleaseAreIgnored()
    {
        var machine = new TriggerStateMachine(ShortcutMode.Hold);

        Assert.Equal(TriggerAction.None, machine.Handle(TriggerEvent.Release));
        Assert.Equal(TriggerAction.Start, machine.Handle(TriggerEvent.Press));
        Assert.Equal(TriggerAction.None, machine.Handle(TriggerEvent.Press));
        Assert.Equal(TriggerAction.Stop, machine.Handle(TriggerEvent.Release));
        Assert.Equal(TriggerAction.None, machine.Handle(TriggerEvent.Release));
    }

    [Fact]
    public void HoldModeToggleFromTrayStillToggles()
    {
        var machine = new TriggerStateMachine(ShortcutMode.Hold);

        Assert.Equal(TriggerAction.Start, machine.Handle(TriggerEvent.Toggle));
        Assert.Equal(TriggerAction.Stop, machine.Handle(TriggerEvent.Toggle));
    }

    [Fact]
    public void ResetReturnsToIdle()
    {
        var machine = new TriggerStateMachine(ShortcutMode.Hold);
        machine.Handle(TriggerEvent.Press);

        machine.Reset();

        Assert.False(machine.IsActive);
        Assert.Equal(TriggerAction.Start, machine.Handle(TriggerEvent.Press));
    }
}
