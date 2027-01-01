using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Properties of the controller across arbitrary text, events and app ids.</summary>
public class DictationControllerProperties
{
    private static void WaitIdle(ControllerHarness harness)
    {
        for (int i = 0; i < 2000; i++)
        {
            if (harness.Controller.IsIdle)
            {
                return;
            }

            Thread.Sleep(1);
        }

        Assert.Fail("controller did not become idle within 2 s");
    }

    [Property(MaxTest = 40)]
    public bool ArbitraryTextIsDeliveredVerbatim(bool holdMode, string? text)
    {
        string input = text ?? string.Empty;
        ShortcutMode mode = holdMode ? ShortcutMode.Hold : ShortcutMode.Toggle;
        using var harness = new ControllerHarness(mode: mode);
        FakeEngine engine = new();
        harness.Loader.Factory = (_, _) => engine;
        Task<string> done = harness.Status.WaitForNext(
            s => s.StartsWith("Pasted", StringComparison.Ordinal)
                || s.StartsWith("No text", StringComparison.Ordinal)
                || s.StartsWith("Error", StringComparison.Ordinal));

        harness.Shortcut.RaisePress();
        engine.Complete(input);

        string status = done.GetAwaiter().GetResult();
        Assert.StartsWith(string.IsNullOrWhiteSpace(input) ? "No text" : "Pasted", status, StringComparison.Ordinal);
        if (string.IsNullOrWhiteSpace(input))
        {
            Assert.Empty(harness.Injector.Received);
            Assert.Empty(harness.Clipboard);
        }
        else
        {
            Assert.Equal([input], harness.Injector.Received);
            Assert.Empty(harness.Clipboard);
        }

        WaitIdle(harness);
        return true;
    }

    [Property(MaxTest = 60)]
    public bool EventsAfterDisposeNeverLoadOrInject(int seed)
    {
        var harness = new ControllerHarness();
        harness.Dispose();

        int events = 1 + ((seed & 0x7FFFFFFF) % 6);
        for (int i = 0; i < events; i++)
        {
            switch ((seed >> (i + 1)) & 3)
            {
                case 0:
                    harness.Shortcut.RaisePress();
                    break;
                case 1:
                    harness.Shortcut.RaiseRelease();
                    break;
                case 2:
                    harness.Controller.Toggle();
                    break;
                default:
                    harness.Shortcut.RaiseStatus("after dispose");
                    break;
            }
        }

        Assert.Empty(harness.Loader.Paths);
        Assert.Empty(harness.Injector.Received);
        Assert.Empty(harness.Clipboard);
        return true;
    }

    [Property(MaxTest = 40)]
    public bool FocusAppIdDrivesPerAppRules(string? appId)
    {
        var app = new AppRuleSet("code", [new ReplacementRule("foo", "bar")]);
        var pipeline = new TextPipeline(new TextPipelineConfig(1, new CleanupOptions(), [], [app]));
        using var harness = new ControllerHarness(pipeline: pipeline);
        harness.Focus.Get = () => appId;
        FakeEngine engine = new();
        harness.Loader.Factory = (_, _) => engine;
        Task<string> done = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));

        harness.Shortcut.RaisePress();
        engine.Complete("foo");

        done.GetAwaiter().GetResult();
        string expected = string.Equals(appId, "code", StringComparison.OrdinalIgnoreCase) ? "bar" : "foo";
        Assert.Equal([expected], harness.Injector.Received);
        WaitIdle(harness);
        return true;
    }

    [Property(MaxTest = 40)]
    public bool TryUpdateModelWhileIdleAcceptsAnyNonBlankPath(string? modelPath, string? language)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            return true;
        }

        using var harness = new ControllerHarness();
        Assert.True(harness.Controller.TryUpdateModel(modelPath, language));
        Assert.Equal(modelPath, harness.Controller.ModelPath);
        Assert.Equal(language, harness.Controller.Language);
        return true;
    }
}
