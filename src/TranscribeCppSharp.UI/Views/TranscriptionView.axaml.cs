using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;

namespace TranscribeCppSharp.UI.Views;

public partial class TranscriptionView : UserControl
{
    /// <summary>The view model this view listens to for live-preview updates.</summary>
    private TranscriptionViewModel? _liveTextViewModel;

    public TranscriptionView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => AttachViewModel();
        DetachedFromVisualTree += (_, _) => DetachViewModel();
    }

    private void OnDataContextChanged(object? sender, EventArgs e) => AttachViewModel();

    /// <summary>
    /// Follows <see cref="TranscriptionViewModel.LiveText"/> so the newest line
    /// stays in view. The update is posted after layout: the text has to be
    /// measured before the scroll extent includes it.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TranscriptionViewModel.LiveText))
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () => this.FindControl<ScrollViewer>("LiveTextScroller")?.ScrollToEnd(),
            DispatcherPriority.Background);
    }

    private void AttachViewModel()
    {
        if (ReferenceEquals(_liveTextViewModel, DataContext))
        {
            return;
        }

        DetachViewModel();
        _liveTextViewModel = DataContext as TranscriptionViewModel;
        if (_liveTextViewModel is not null)
        {
            _liveTextViewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void DetachViewModel()
    {
        if (_liveTextViewModel is not null)
        {
            _liveTextViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _liveTextViewModel = null;
        }
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>
    /// Copies the whole transcript, the counterpart to selecting a passage by
    /// hand. The clipboard comes from the top level rather than a cached field,
    /// so the handler works wherever the control is hosted.
    /// </summary>
    private async void OnCopyTranscript(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TranscriptionViewModel viewModel)
        {
            return;
        }

        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            viewModel.StatusMessage = "This window has no clipboard to copy to.";
            return;
        }

        try
        {
            await clipboard.SetTextAsync(viewModel.FullText);
            viewModel.StatusMessage = "Copied the transcript to the clipboard.";
        }
        catch (Exception ex)
        {
            viewModel.StatusMessage = $"Could not copy the transcript: {ex.Message}";
        }
    }

    /// <summary>
    /// Selects the next match in the transcript and focuses the text box so the
    /// selection is visible and the scroll follows it.
    /// </summary>
    private void OnFindNext(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TranscriptionViewModel viewModel)
        {
            return;
        }

        viewModel.FindNext();
        this.FindControl<TextBox>("TranscriptTextBox")?.Focus();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        OnFindNext(sender, e);
        e.Handled = true;
    }

    /// <summary>
    /// The Speakers card's shortcut to the local ONNX model, without making the
    /// reader discover the Voices tab first.
    /// </summary>
    private async void OnChooseVoiceModel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TranscriptionViewModel viewModel
            || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        await VoiceModelPicker.PickAsync(topLevel, viewModel.Voices);
    }

    /// <summary>Copies the timestamped lines, the shape a notes tool can take.</summary>
    private async void OnCopyTimestamps(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TranscriptionViewModel viewModel)
        {
            return;
        }

        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            viewModel.StatusMessage = "This window has no clipboard to copy to.";
            return;
        }

        string text = viewModel.BuildTimestampedTranscript();
        if (string.IsNullOrEmpty(text))
        {
            viewModel.StatusMessage = "There is no transcript to copy yet.";
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            viewModel.StatusMessage = "Copied the transcript with timestamps.";
        }
        catch (Exception ex)
        {
            viewModel.StatusMessage = $"Could not copy the transcript: {ex.Message}";
        }
    }

    // Bound from AXAML (DragDrop.DragOver), which requires an instance handler.
    /// <summary>
    /// Shows a copy cursor only over a file the tab would actually take. The
    /// filter is the view model's, not a second list here, so a drop and the
    /// Browse dialog accept the same files.
    /// </summary>
    private void OnDragOver(object? sender, DragEventArgs e) // NOSONAR S2325
    {
        IStorageItem[] files = e.DataTransfer.TryGetFiles() ?? [];
        bool accepted = files.Any(file =>
            TranscriptionViewModel.CanAcceptDroppedFile(file.TryGetLocalPath()));

        e.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
    }

    /// <summary>
    /// Takes the first dropped file the tab can run. A drop with nothing usable
    /// leaves the event unhandled rather than swallowing it.
    /// </summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not TranscriptionViewModel viewModel)
        {
            return;
        }

        if ((e.DataTransfer.TryGetFiles() ?? [])
            .Any(file => viewModel.TryAcceptDroppedFile(file.TryGetLocalPath())))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Plays the row's segment. The row's data is the segment, so the handler needs
    /// no per-row command binding inside a DataTemplate.
    /// </summary>
    private void OnPlaySegment(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MergedSegment segment }
            && DataContext is TranscriptionViewModel viewModel)
        {
            viewModel.PlaySegment(segment);
        }
    }
}
