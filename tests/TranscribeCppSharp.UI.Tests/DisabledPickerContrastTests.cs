using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

[Collection("UiGlobalState")]
public sealed class DisabledPickerContrastTests
{
    /// <summary>
    /// The settings are locked while a run is in flight, which disables the model
    /// picker. Fluent's disabled content brush is faint enough that the selected
    /// model could no longer be read; this asserts the shared style keeps the text
    /// on the normal ComboBox foreground instead.
    /// </summary>
    [AvaloniaFact]
    public void DisabledComboBoxKeepsTheEnabledForeground()
    {
        var combo = new ComboBox
        {
            Width = 320,
            IsEnabled = false,
            ItemsSource = new[] { "parakeet-tdt-0.6b-v3" },
            SelectedIndex = 0,
        };
        var window = new Window { Content = combo };
        window.Show();
        window.UpdateLayout();

        ContentControl presenter = combo.GetVisualDescendants()
            .OfType<ContentControl>()
            .First(p => p.Name == "ContentPresenter");

        Color enabled = ((ISolidColorBrush)Application.Current!.FindResource("ComboBoxForeground")!).Color;
        Color disabled = ((ISolidColorBrush)Application.Current!.FindResource("ComboBoxForegroundDisabled")!).Color;

        Assert.NotNull(presenter.Foreground);
        Color actual = ((ISolidColorBrush)presenter.Foreground!).Color;
        Assert.Equal(enabled, actual);
        Assert.NotEqual(disabled, actual);
    }
}
