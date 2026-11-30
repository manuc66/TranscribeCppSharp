using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;

namespace TranscribeCppSharp.UI.Views;

public partial class VoicesView : UserControl
{
    private bool _initializationStarted;

    public VoicesView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            if (!_initializationStarted && DataContext is VoicesViewModel viewModel)
            {
                _initializationStarted = true;
                _ = viewModel.InitializeAsync();
            }
        };
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private async void OnBrowseModel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not VoicesViewModel viewModel || TopLevel.GetTopLevel(this)?.StorageProvider is not { } provider)
        {
            return;
        }

        try
        {
            IReadOnlyList<FilePickerFileType> types =
            [
                new FilePickerFileType("ONNX speaker model") { Patterns = ["*.onnx"] },
            ];
            IStorageFolder? start = await PickerFolder.StartAsync(provider);
            IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a local speaker model",
                SuggestedStartLocation = start,
                FileTypeFilter = types,
                AllowMultiple = false,
            });
            string? path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (!string.IsNullOrWhiteSpace(path))
            {
                viewModel.ModelPath = path;
                PickerFolder.Remember(path);
            }
        }
        catch (Exception ex)
        {
            viewModel.StatusMessage = $"The model picker could not be opened: {ex.Message}";
        }
    }

    private async void OnBrowseEnrollment(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not VoicesViewModel viewModel || TopLevel.GetTopLevel(this)?.StorageProvider is not { } provider)
        {
            return;
        }

        try
        {
            IReadOnlyList<FilePickerFileType> types =
            [
                new FilePickerFileType("Audio or video")
                {
                    Patterns =
                    [
                        "*.wav", "*.mp3", "*.flac", "*.ogg", "*.m4a", "*.aac", "*.opus", "*.wma",
                        "*.mp4", "*.m4v", "*.mkv", "*.mov", "*.avi", "*.webm", "*.3gp",
                    ],
                },
            ];
            IStorageFolder? start = await PickerFolder.StartAsync(provider);
            IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a voice sample",
                SuggestedStartLocation = start,
                FileTypeFilter = types,
                AllowMultiple = false,
            });
            string? path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (!string.IsNullOrWhiteSpace(path))
            {
                viewModel.EnrollmentAudioPath = path;
                PickerFolder.Remember(path);
            }
        }
        catch (Exception ex)
        {
            viewModel.StatusMessage = $"The voice-sample picker could not be opened: {ex.Message}";
        }
    }
}
