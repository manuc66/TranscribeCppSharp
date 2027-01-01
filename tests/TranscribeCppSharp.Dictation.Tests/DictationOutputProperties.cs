using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Properties of paste delivery and clipboard fallback.</summary>
public class DictationOutputProperties
{
    private sealed class FakeInjector : ITextInjector
    {
        private readonly bool _success;
        private readonly string? _error;

        public FakeInjector(bool success, string? error)
        {
            _success = success;
            _error = error;
        }

        public string? Received { get; private set; }

        public bool TryInject(string text, out string? error)
        {
            Received = text;
            error = _success ? null : _error;
            return _success;
        }
    }

    [Property(MaxTest = 300)]
    public bool NonEmptyTextIsDeliveredVerbatim(bool hasInjector, bool injectorSucceeds, string? text, string? reason)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var injector = hasInjector ? new FakeInjector(injectorSucceeds, reason ?? "fail") : null;
        var clipboard = new List<string>();
        var output = new DictationOutput(injector, clipboard.Add, reason ?? "clipboard reason");

        OutputResult result = output.Deliver(text);

        if (hasInjector && injectorSucceeds)
        {
            Assert.Equal(OutputKind.Pasted, result.Kind);
            Assert.Equal(text, injector!.Received);
            Assert.Empty(clipboard);
        }
        else if (hasInjector)
        {
            Assert.Equal(OutputKind.ClipboardOnly, result.Kind);
            Assert.Equal(text, Assert.Single(clipboard));
            Assert.Equal(text, injector!.Received);
            string expectedReason = string.IsNullOrWhiteSpace(reason) ? "unknown error" : reason!;
            Assert.Contains(expectedReason, result.Status, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(OutputKind.ClipboardOnly, result.Kind);
            Assert.Equal(text, Assert.Single(clipboard));
            string expectedClipboardReason = string.IsNullOrWhiteSpace(reason) ? "auto-paste unavailable" : reason!;
            Assert.Contains(expectedClipboardReason, result.Status, StringComparison.Ordinal);
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool WhitespaceTextIsNeverPastedOrCopied(string? text, bool hasInjector, bool injectorSucceeds)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var injector = hasInjector ? new FakeInjector(injectorSucceeds, "fail") : null;
        var clipboard = new List<string>();
        var output = new DictationOutput(injector, clipboard.Add, "reason");

        OutputResult result = output.Deliver(text);

        Assert.Equal(OutputKind.Empty, result.Kind);
        Assert.Null(injector?.Received);
        Assert.Empty(clipboard);
        return true;
    }

    [Property(MaxTest = 200)]
    public bool SimultaneousInjectorAndClipboardFailureIsReportedAsFailed(string text, string injectReason, string clipboardReason)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var injector = new FakeInjector(false, injectReason);
        var output = new DictationOutput(injector, _ => throw new InvalidOperationException(clipboardReason), "reason");

        OutputResult result = output.Deliver(text);

        Assert.Equal(OutputKind.Failed, result.Kind);
        string expectedInjectReason = string.IsNullOrWhiteSpace(injectReason) ? "unknown error" : injectReason;
        Assert.Contains(expectedInjectReason, result.Status, StringComparison.Ordinal);
        Assert.Contains(clipboardReason, result.Status, StringComparison.Ordinal);
        return true;
    }
}
