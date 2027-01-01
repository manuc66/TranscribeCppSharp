using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.SharedSource;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>One selectable streamable model and the languages its card declares.</summary>
internal sealed record ModelChoice(
    string Path,
    string Alias,
    string Family,
    string Quant,
    long Size,
    string[] Languages,
    bool StreamingVerified)
{
    internal string LanguageSummary
        => Languages.Length == 0 ? "langues inconnues" : string.Join(", ", Languages.Take(6)) + (Languages.Length > 6 ? $" (+{Languages.Length - 6})" : string.Empty);

    internal string Display
        => $"{Alias}  ·  {LanguageSummary}  ·  {FormatSize(Size)}  ·  {Quant}{(StreamingVerified ? "  ·  streaming vérifié" : string.Empty)}";

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0)
        {
            return "?";
        }

        double mb = bytes / (1024.0 * 1024.0);
        return mb >= 1024 ? $"{mb / 1024.0:0.0} Go" : $"{mb:0} Mo";
    }
}

/// <summary>Lists downloaded streamable models and allows picking model + language.</summary>
internal static class DictationModelCatalog
{
    internal static IReadOnlyList<ModelChoice> Choices(string currentModelPath)
    {
        var choices = new List<ModelChoice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string currentFull = string.IsNullOrWhiteSpace(currentModelPath) ? string.Empty : Path.GetFullPath(currentModelPath);

        if (currentFull.Length > 0 && File.Exists(currentFull))
        {
            ModelDescriptor? descriptor = ModelStore.Catalog.FirstOrDefault(d =>
                string.Equals(Path.GetFileName(d.File), Path.GetFileName(currentFull), StringComparison.OrdinalIgnoreCase));
            string alias = descriptor?.Alias ?? Path.GetFileNameWithoutExtension(currentFull);
            UpstreamCatalog.Record? record = descriptor is null ? null : UpstreamCatalog.Read(descriptor.Alias);
            string[] languages = record?.Languages ?? descriptor?.Languages ?? [];
            bool verified = record?.Capabilities is { } caps
                && caps.TryGetValue("streaming", out UpstreamCatalog.Capability? streaming)
                && streaming.Verified;
            string family = record?.Family ?? descriptor?.Family ?? string.Empty;
            string quant = descriptor?.Quant ?? string.Empty;
            long size = descriptor?.Size ?? new FileInfo(currentFull).Length;
            choices.Add(new ModelChoice(currentFull, alias, family, quant, size, languages, verified));
            seen.Add(currentFull);
        }

        foreach (ModelDescriptor descriptor in ModelStore.Catalog)
        {
            if (!ModelStore.IsCached(descriptor))
            {
                continue;
            }

            UpstreamCatalog.Record? record = UpstreamCatalog.Read(descriptor.Alias);
            if (record is not null)
            {
                if (!string.IsNullOrEmpty(record.Role)
                    && !string.Equals(record.Role, "asr", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (record.Capabilities is { } caps
                    && caps.TryGetValue("streaming", out UpstreamCatalog.Capability? streaming)
                    && !streaming.Supported)
                {
                    continue;
                }
            }

            string path = ModelStore.CachedPath(descriptor);
            if (!File.Exists(path) || !seen.Add(path))
            {
                continue;
            }

            string[] languages = record?.Languages ?? descriptor.Languages ?? [];
            bool verified = record?.Capabilities is { } recordCaps
                && recordCaps.TryGetValue("streaming", out UpstreamCatalog.Capability? recordStreaming)
                && recordStreaming.Verified;
            choices.Add(new ModelChoice(
                path,
                descriptor.Alias,
                record?.Family ?? descriptor.Family ?? string.Empty,
                descriptor.Quant,
                descriptor.Size,
                languages,
                verified));
        }

        return choices;
    }

    internal static string DisplayName(string modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            return "?";
        }

        string fileName = Path.GetFileName(modelPath);
        foreach (ModelDescriptor descriptor in ModelStore.Catalog)
        {
            if (string.Equals(Path.GetFileName(descriptor.File), fileName, StringComparison.OrdinalIgnoreCase))
            {
                return descriptor.Alias;
            }
        }

        return fileName;
    }
}

/// <summary>Small window to choose the streaming model and the language hint.</summary>
internal sealed class ModelSettingsWindow : Window
{
    private const string AutoChoice = "(auto — laisser le modèle décider)";
    private readonly ListBox _models = new() { Height = 190 };
    private readonly ComboBox _languages = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, FontSize = 11 };
    private readonly List<ModelChoice> _choices;
    private readonly Func<ModelChoice, string?, bool> _apply;
    private string? _currentLanguage;
    private bool _updating;

    internal ModelSettingsWindow(
        IReadOnlyList<ModelChoice> choices,
        string currentModelPath,
        string? currentLanguage,
        Func<ModelChoice, string?, bool> apply)
    {
        _choices = choices.ToList();
        _apply = apply;
        _currentLanguage = currentLanguage;

        Title = "TranscribeCppSharp Dictation — modèle et langue";
        Width = 620;
        MinWidth = 520;
        Height = 460;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;

        var listLabels = _choices.Select(c => c.Display).ToList();
        _models.ItemsSource = listLabels;
        _models.SelectionChanged += (_, _) => PopulateLanguages();
        int currentIndex = _choices.FindIndex(c => string.Equals(c.Path, Path.GetFullPath(currentModelPath), StringComparison.Ordinal));
        _models.SelectedIndex = currentIndex >= 0 ? currentIndex : (_choices.Count > 0 ? 0 : -1);

        var applyButton = new Button { Content = "Utiliser ce modèle", HorizontalAlignment = HorizontalAlignment.Right };
        var cancelButton = new Button { Content = "Annuler", HorizontalAlignment = HorizontalAlignment.Right };
        applyButton.Click += (_, _) =>
        {
            int index = _models.SelectedIndex;
            if (index < 0 || index >= _choices.Count)
            {
                _hint.Text = "Aucun modèle sélectionné.";
                return;
            }

            string? language = SelectedLanguage();
            if (_apply(_choices[index], language))
            {
                Close();
            }
            else
            {
                _hint.Text = "Une dictée est en cours : arrête-la avant de changer de modèle.";
            }
        };
        cancelButton.Click += (_, _) => Close();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancelButton, applyButton },
        };
        var content = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = "Modèle de dictée en streaming", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = "Seuls les modèles téléchargés compatibles streaming ASR sont listés. Pour en télécharger d'autres, ouvre l'onglet Models de TranscribeCppSharp.UI.",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Brushes.Gray,
                    FontSize = 11,
                },
                new TextBlock { Text = "Modèle", FontWeight = FontWeight.SemiBold },
                _models,
                new TextBlock { Text = "Langue parlée", FontWeight = FontWeight.SemiBold },
                _languages,
                _hint,
                buttons,
            },
        };
        Content = content;

        PopulateLanguages();
    }

    private void PopulateLanguages()
    {
        if (_updating)
        {
            return;
        }

        _updating = true;
        try
        {
            _languages.ItemsSource = null;
            int index = _models.SelectedIndex;
            if (index < 0 || index >= _choices.Count)
            {
                _languages.ItemsSource = new[] { AutoChoice };
                _languages.SelectedIndex = 0;
                _hint.Text = "Aucun modèle streaming téléchargé.";
                return;
            }

            ModelChoice choice = _choices[index];
            var items = new List<string> { AutoChoice };
            items.AddRange(choice.Languages.OrderBy(l => l, StringComparer.Ordinal));
            _languages.ItemsSource = items;

            string? wanted = _currentLanguage;
            int selected = wanted is null ? 0 : items.FindIndex(l => string.Equals(l, wanted, StringComparison.OrdinalIgnoreCase));
            _languages.SelectedIndex = selected >= 0 ? selected : 0;
            _hint.Text = choice.Languages.Length switch
            {
                0 => "Langues non déclarées par le catalogue ; le modèle utilisera son comportement par défaut.",
                1 => $"Ce modèle ne déclare qu'une langue : {choice.Languages[0]}.",
                _ => $"{choice.Languages.Length} langues déclarées ; choisis la langue parlée pour guider le modèle (ou auto).",
            };
        }
        finally
        {
            _updating = false;
        }
    }

    private string? SelectedLanguage()
    {
        if (_languages.SelectedItem is string text && text != AutoChoice)
        {
            return text;
        }

        return null;
    }
}
