using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using TranscribeCppSharp.UI.ViewModels;

namespace TranscribeCppSharp.UI.Views;

public partial class StreamingView : UserControl
{
    public StreamingView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>
    /// Copies the two text panels as they stand. The clipboard comes from the top
    /// level rather than a cached field, so the handler works wherever the control
    /// is hosted; the status line reports the outcome, as on the Transcription tab.
    /// </summary>
    private async void OnCopyText(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not StreamingViewModel viewModel)
        {
            return;
        }

        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            viewModel.StatusMessage = "This window has no clipboard to copy to.";
            return;
        }

        string text = viewModel.BuildCopyText();
        if (string.IsNullOrEmpty(text))
        {
            viewModel.StatusMessage = "There is no streamed text to copy yet.";
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            viewModel.StatusMessage = "Copied the streamed text to the clipboard.";
        }
        catch (Exception ex)
        {
            viewModel.StatusMessage = $"Could not copy the streamed text: {ex.Message}";
        }
    }
}
