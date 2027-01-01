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

    /// <summary>How much of a block the copy-block menu shows before the ellipsis.</summary>
    private const int BlockPreviewLength = 36;

    private StreamingViewModel? _viewModel;
    private ScrollViewer? _subscribedScroller;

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
        SubscribeScroller();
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

        if (_subscribedScroller is not null)
        {
            _subscribedScroller.SizeChanged -= OnScrollerSizeChanged;
            _subscribedScroller = null;
        }
    }

    /// <summary>
    /// Grows the transcript control to at least the viewport height. Without
    /// this it is only as tall as its text, so a press in the blank area below
    /// a short transcript misses it and starts no selection.
    /// </summary>
    private void SubscribeScroller()
    {
        ScrollViewer? scroller = TranscriptScroll;
        if (ReferenceEquals(_subscribedScroller, scroller))
        {
            SyncTranscriptMinHeight();
            return;
        }

        if (_subscribedScroller is not null)
        {
            _subscribedScroller.SizeChanged -= OnScrollerSizeChanged;
        }

        _subscribedScroller = scroller;
        if (_subscribedScroller is not null)
        {
            _subscribedScroller.SizeChanged += OnScrollerSizeChanged;
        }

        SyncTranscriptMinHeight();
    }

    private void OnScrollerSizeChanged(object? sender, SizeChangedEventArgs e)
        => SyncTranscriptMinHeight();

    private void SyncTranscriptMinHeight()
    {
        if (TranscriptBlock is { } block && _subscribedScroller is { } scroller)
        {
            block.MinHeight = scroller.Bounds.Height;
        }
    }

    /// <summary>
    /// Rebuilds the transcript runs: the committed blocks separated by a blank
    /// line, each in the normal style, then the tentative part in italics and
    /// the hint colour. Keeps the view at the end of the transcript when it was
    /// already there, so a live run does not push new text out of sight, while
    /// a reader who scrolled up stays put.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(StreamingViewModel.CommittedBlocks)
            or nameof(StreamingViewModel.CommittedText)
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
            if (viewModel.CommittedBlocks.Count > 0)
            {
                for (int i = 0; i < viewModel.CommittedBlocks.Count; i++)
                {
                    if (i > 0)
                    {
                        inlines.Add(new Run { Text = "\n\n" });
                    }

                    inlines.Add(new Run { Text = viewModel.CommittedBlocks[i] });
                }
            }
            else if (viewModel.CommittedText.Length > 0)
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
    /// Fills the copy-block menu with one entry per committed block, labelled by
    /// its first words so the reader can tell them apart.
    /// </summary>
    private void OnBlockCopyMenuOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout menu)
        {
            return;
        }

        menu.Items.Clear();
        if (DataContext is not StreamingViewModel viewModel)
        {
            return;
        }

        IReadOnlyList<string> blocks = viewModel.CommittedBlocks;
        for (int i = 0; i < blocks.Count; i++)
        {
            int index = i;
            string block = blocks[i];
            var item = new MenuItem
            {
                Header = $"Block {index + 1}: {Preview(block)}",
            };
            item.Click += async (_, _) =>
                await CopyTextAsync(block.Trim(), $"Copied block {index + 1} to the clipboard.");
            menu.Items.Add(item);
        }
    }

    private static string Preview(string text)
    {
        string collapsed = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= BlockPreviewLength
            ? collapsed
            : collapsed[..BlockPreviewLength] + "…";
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

        await CopyTextAsync(viewModel.BuildCopyText(), "Copied the streamed text to the clipboard.");
    }

    private async System.Threading.Tasks.Task CopyTextAsync(string text, string copiedMessage)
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

        if (string.IsNullOrEmpty(text))
        {
            viewModel.StatusMessage = "There is no streamed text to copy yet.";
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            viewModel.StatusMessage = copiedMessage;
        }
        catch (Exception ex)
        {
            viewModel.StatusMessage = $"Could not copy the streamed text: {ex.Message}";
        }
    }
}
