using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using TranscribeCppSharp.UI.ViewModels;

namespace TranscribeCppSharp.UI.Views;

public partial class StreamingView : UserControl
{
    /// <summary>How close to the bottom counts as reading the end of the transcript.</summary>
    private const double FollowThreshold = 24;

    private StreamingViewModel? _viewModel;

    public StreamingView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
        AttachedToVisualTree += (_, _) => AttachViewModel();
        DetachedFromVisualTree += (_, _) => DetachViewModel();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private SelectableTextBlock? TranscriptBlock
        => this.FindControl<SelectableTextBlock>("TranscriptText");

    private ScrollViewer? TranscriptScroll
        => this.FindControl<ScrollViewer>("TranscriptScroller");

    private void AttachViewModel()
    {
        if (!ReferenceEquals(_viewModel, DataContext))
        {
            DetachViewModel();
            _viewModel = DataContext as StreamingViewModel;
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
        }

        UpdateTranscript();
    }

    private void DetachViewModel()
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }
    }

    /// <summary>
    /// Rebuilds the transcript runs: committed text in the normal style, the
    /// tentative part in italics and the hint colour. Keeps the view at the end
    /// of the transcript when it was already there, so a live run does not push
    /// new text out of sight, while a reader who scrolled up stays put.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(StreamingViewModel.CommittedText)
            or nameof(StreamingViewModel.TentativeText)))
        {
            return;
        }

        bool wasAtEnd = IsAtEnd();
        UpdateTranscript();
        if (wasAtEnd)
        {
            // Posted after layout: the new text has to be measured before the
            // scroll extent includes it.
            Dispatcher.UIThread.Post(
                () => TranscriptScroll?.ScrollToEnd(),
                DispatcherPriority.Background);
        }
    }

    private bool IsAtEnd()
    {
        ScrollViewer? scroller = TranscriptScroll;
        return scroller is null
            || scroller.Extent.Height - scroller.Offset.Y - scroller.Viewport.Height <= FollowThreshold;
    }

    private void UpdateTranscript()
    {
        SelectableTextBlock? block = TranscriptBlock;
        if (block is null)
        {
            return;
        }

        var inlines = new InlineCollection();
        if (_viewModel is { } viewModel)
        {
            if (viewModel.CommittedText.Length > 0)
            {
                inlines.Add(new Run { Text = viewModel.CommittedText });
            }

            if (viewModel.TentativeText.Length > 0)
            {
                var tentative = new Run { Text = viewModel.TentativeText, FontStyle = FontStyle.Italic };
                tentative[!TextElement.ForegroundProperty] = new DynamicResourceExtension("AppHintBrush");
                inlines.Add(tentative);
            }
        }

        block.Inlines = inlines;
    }

    /// <summary>
    /// Copies the transcript as it stands. The clipboard comes from the top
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
