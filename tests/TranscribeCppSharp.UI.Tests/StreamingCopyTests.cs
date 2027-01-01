using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using TranscribeCppSharp.UI.Views;
using Xunit;

// Interop has its own Task; the one this file means is the system one.
using Task = System.Threading.Tasks.Task;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// The Streaming tab's Copy button puts the two panels on the clipboard: the
/// committed text first, then the tentative part, concatenated the way the native
/// stream composes its full text.
/// </summary>
[Collection("UiGlobalState")]
public class StreamingCopyTests
{
    [AvaloniaFact]
    public async Task CopyPutsTheVisibleStreamedTextOnTheClipboard()
    {
        string? previous = ModelStore.CacheRootOverride;
        ModelStore.CacheRootOverride = Path.Combine(
            Path.GetTempPath(), "tcsharp-stream-copy-" + Guid.NewGuid().ToString("N"));
        using var settings = new UiSettingsScope();
        try
        {
            var viewModel = WithEmptyCache(new StubTranscriptionService());
            viewModel.CommittedText = "hello world";
            viewModel.TentativeText = " te";
            var view = new StreamingView { DataContext = viewModel };
            var window = new Window { Content = view, Width = 1100, Height = 900 };
            window.Show();

            var copy = view.GetLogicalDescendants()
                .OfType<Button>()
                .First(b => AutomationProperties.GetAutomationId(b) == "streaming-copy");

            Assert.True(copy.IsEnabled);
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, copy));

            // The handler is async void: give its continuation a turn before
            // reading the clipboard and the status line it sets.
            for (int i = 0; i < 10 && viewModel.StatusMessage.Length == 0; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            Assert.NotNull(window.Clipboard);
            Assert.Equal("hello world te", await window.Clipboard.TryGetTextAsync());
            Assert.Contains("clipboard", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            ModelStore.CacheRootOverride = previous;
        }
    }

    [AvaloniaFact]
    public void CopyIsDisabledWhenNothingHasBeenTranscribed()
    {
        using var settings = new UiSettingsScope();
        var viewModel = WithEmptyCache(new StubTranscriptionService());

        Assert.False(viewModel.CanCopyText);
        Assert.Equal(string.Empty, viewModel.BuildCopyText());

        viewModel.CommittedText = "done";
        Assert.True(viewModel.CanCopyText);
    }

    /// <summary>
    /// A cache whose probe never loads weights, whatever is on disk: the default
    /// alias may be downloaded on the machine running the tests.
    /// </summary>
    private static StreamingViewModel WithEmptyCache(ITranscriptionService service)
        => new(service, new SettingsViewModel(), new ModelCapabilityCache
        {
            Probe = _ => new ModelCapabilitySnapshot(
                Architecture: "moonshine_streaming",
                Variant: "test",
                Roles: TranscribeRole.Asr,
                SupportsTranslate: false,
                SupportsLanguageDetect: false,
                SupportsStreaming: true,
                SupportsSpecDecode: false,
                Features: new HashSet<Feature>(),
                Languages: [],
                TranslateTargetLanguages: []),
        });
}
