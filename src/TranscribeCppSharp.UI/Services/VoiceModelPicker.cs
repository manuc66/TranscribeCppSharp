using Avalonia.Controls;
using Avalonia.Platform.Storage;
using TranscribeCppSharp.UI.ViewModels;

namespace TranscribeCppSharp.UI.Services;

/// <summary>
/// The local ONNX speaker-model picker shared by the Voices tab and the
/// Transcription Speakers card.
/// </summary>
/// <remarks>
/// The picker is a view concern (it needs the window's storage provider), but
/// both tabs offer the same choice. Keeping one implementation means the file
/// filter, the remembered folder and the failure message cannot drift apart.
/// </remarks>
public static class VoiceModelPicker
{
    /// <summary>Asks for one local ONNX file and writes the path into the view model.</summary>
    /// <param name="topLevel">The window that owns the dialog.</param>
    /// <param name="viewModel">The voices view model whose model path is set.</param>
    public static async Task PickAsync(TopLevel topLevel, VoicesViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(topLevel);
        ArgumentNullException.ThrowIfNull(viewModel);

        if (topLevel.StorageProvider is not { } provider)
        {
            viewModel.StatusMessage = "This window has no file picker to choose a voice model.";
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
}
