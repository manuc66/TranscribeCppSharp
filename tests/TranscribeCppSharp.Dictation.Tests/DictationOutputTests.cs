using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for paste-then-clipboard fallback delivery.</summary>
public class DictationOutputTests
{
    private sealed class FakeInjector : ITextInjector
    {
        private readonly bool _success;
        private readonly string? _error;
        private readonly Exception? _throw;

        public FakeInjector(bool success, string? error = null, Exception? toThrow = null)
        {
            _success = success;
            _error = error;
            _throw = toThrow;
        }

        public string? Received { get; private set; }

        public bool TryInject(string text, out string? error)
        {
            Received = text;
            if (_throw is not null)
            {
                throw _throw;
            }

            error = _success ? null : _error ?? "inject failed";
            return _success;
        }
    }

    [Fact]
    public void EmptyTextDoesNothing()
    {
        var injector = new FakeInjector(true);
        var clipboard = new List<string>();
        var output = new DictationOutput(injector, clipboard.Add, "reason");

        OutputResult result = output.Deliver("   ");

        Assert.Equal(OutputKind.Empty, result.Kind);
        Assert.Null(injector.Received);
        Assert.Empty(clipboard);
    }

    [Fact]
    public void SuccessfulInjectionDoesNotClobberClipboard()
    {
        var injector = new FakeInjector(true);
        var clipboard = new List<string>();
        var output = new DictationOutput(injector, clipboard.Add, "reason");

        OutputResult result = output.Deliver("hello world");

        Assert.Equal(OutputKind.Pasted, result.Kind);
        Assert.Equal("hello world", injector.Received);
        Assert.Empty(clipboard);
        Assert.Contains("Pasted", result.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void InjectionFailureFallsBackToClipboardWithExactText()
    {
        var injector = new FakeInjector(false, "wtype exited 1");
        var clipboard = new List<string>();
        var output = new DictationOutput(injector, clipboard.Add, "wtype");

        OutputResult result = output.Deliver("bonjour");

        Assert.Equal(OutputKind.ClipboardOnly, result.Kind);
        Assert.Equal("bonjour", Assert.Single(clipboard));
        Assert.Contains("wtype exited 1", result.Status, StringComparison.Ordinal);
        Assert.Contains("clipboard", result.Status, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InjectedExceptionIsTreatedAsFailureAndFallsBack()
    {
        var injector = new FakeInjector(false, toThrow: new InvalidOperationException("sendinput refused"));
        var clipboard = new List<string>();
        var output = new DictationOutput(injector, clipboard.Add, "sendinput");

        OutputResult result = output.Deliver("texte");

        Assert.Equal(OutputKind.ClipboardOnly, result.Kind);
        Assert.Equal("texte", Assert.Single(clipboard));
        Assert.Contains("sendinput refused", result.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void ClipboardFailureIsReportedTruthfully()
    {
        var injector = new FakeInjector(false, "no wtype");
        var output = new DictationOutput(
            injector,
            _ => throw new InvalidOperationException("no trusted clipboard tool found"),
            "wtype");

        OutputResult result = output.Deliver("texte");

        Assert.Equal(OutputKind.Failed, result.Kind);
        Assert.Contains("no wtype", result.Status, StringComparison.Ordinal);
        Assert.Contains("no trusted clipboard tool found", result.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void ClipboardOnlyModeUsesClipboardAndExplainsWhy()
    {
        var clipboard = new List<string>();
        var output = new DictationOutput(null, clipboard.Add, "wtype not found");

        OutputResult result = output.Deliver("texte");

        Assert.Equal(OutputKind.ClipboardOnly, result.Kind);
        Assert.Equal("texte", Assert.Single(clipboard));
        Assert.Contains("wtype not found", result.Status, StringComparison.Ordinal);
    }
}
