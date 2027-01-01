using System.Globalization;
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
    bool StreamingVerified,
    bool IsInstalled,
    ModelDescriptor? Descriptor)
{
    internal string LanguageSummary
        => Languages.Length == 0
            ? "langues inconnues"
            : string.Join(", ", Languages.Take(6)) + (Languages.Length > 6 ? $" (+{Languages.Length - 6})" : string.Empty);

    internal string StatusLabel => IsInstalled ? "installé" : "à télécharger";

    internal string Display
        => $"{Alias}  ·  {LanguageSummary}  ·  {FormatSize(Size)}  ·  {Quant}  ·  {StatusLabel}{(StreamingVerified ? "  ·  streaming vérifié" : string.Empty)}";

    internal bool SupportsLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return true;
        }

        if (Languages.Length == 0)
        {
            return true;
        }

        return Languages.Any(l => LanguageMatches(l, language));
    }

    internal static bool LanguageMatches(string declared, string wanted)
    {
        string d = declared.Trim();
        string w = wanted.Trim();
        if (d.Length == 0 || w.Length == 0)
        {
            return false;
        }

        if (string.Equals(d, w, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string dPrimary = d.Split(['-', '_'])[0];
        string wPrimary = w.Split(['-', '_'])[0];
        return string.Equals(dPrimary, wPrimary, StringComparison.OrdinalIgnoreCase);
    }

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

/// <summary>Lists streamable ASR models from the catalog and marks what is installed.</summary>
internal static class DictationModelCatalog
{
    internal static IReadOnlyList<ModelChoice> Choices(string currentModelPath)
    {
        var choices = new List<ModelChoice>();
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        var seenAliases = new HashSet<string>(StringComparer.Ordinal);
        string currentFull = string.IsNullOrWhiteSpace(currentModelPath) ? string.Empty : Path.GetFullPath(currentModelPath);

        foreach (ModelDescriptor descriptor in ModelStore.Catalog)
        {
            UpstreamCatalog.Record? record = UpstreamCatalog.Read(descriptor.Alias);
            if (!IsStreamingAsr(record))
            {
                continue;
            }

            string path = ModelStore.CachedPath(descriptor);
            bool installed = File.Exists(path);
            string[] languages = record?.Languages ?? descriptor.Languages ?? [];
            bool verified = record?.Capabilities is { } caps
                && caps.TryGetValue("streaming", out UpstreamCatalog.Capability? streaming)
                && streaming.Verified;
            choices.Add(new ModelChoice(
                path,
                descriptor.Alias,
                record?.Family ?? descriptor.Family ?? string.Empty,
                descriptor.Quant,
                descriptor.Size,
                languages,
                verified,
                installed,
                descriptor));
            seenPaths.Add(path);
            seenAliases.Add(descriptor.Alias);
        }

        // Keep an explicit local file path visible even if it is not in the cache/catalog.
        if (currentFull.Length > 0 && File.Exists(currentFull) && !seenPaths.Contains(currentFull))
        {
            ModelDescriptor? descriptor = ModelStore.Catalog.FirstOrDefault(d =>
                string.Equals(Path.GetFileName(d.File), Path.GetFileName(currentFull), StringComparison.OrdinalIgnoreCase));
            string alias = descriptor?.Alias ?? Path.GetFileNameWithoutExtension(currentFull);
            UpstreamCatalog.Record? record = descriptor is null ? null : UpstreamCatalog.Read(descriptor.Alias);
            string[] languages = record?.Languages ?? descriptor?.Languages ?? [];
            bool verified = record?.Capabilities is { } caps
                && caps.TryGetValue("streaming", out UpstreamCatalog.Capability? streaming)
                && streaming.Verified;

            int existing = choices.FindIndex(c => string.Equals(c.Alias, alias, StringComparison.Ordinal));
            if (existing >= 0)
            {
                // Prefer the actual selected local path over a non-installed catalog entry.
                if (!choices[existing].IsInstalled)
                {
                    choices[existing] = choices[existing] with { Path = currentFull, IsInstalled = true };
                }
            }
            else
            {
                choices.Insert(0, new ModelChoice(
                    currentFull,
                    alias,
                    record?.Family ?? descriptor?.Family ?? string.Empty,
                    descriptor?.Quant ?? string.Empty,
                    descriptor?.Size ?? new FileInfo(currentFull).Length,
                    languages,
                    verified,
                    true,
                    descriptor));
            }

            seenPaths.Add(currentFull);
            seenAliases.Add(alias);
        }

        return choices;
    }

    internal static IReadOnlyList<ModelChoice> OrderForLanguage(IEnumerable<ModelChoice> choices, string? language)
    {
        return choices
            .OrderByDescending(c => c.SupportsLanguage(language))
            .ThenByDescending(c => c.IsInstalled)
            .ThenByDescending(c => c.StreamingVerified)
            .ThenBy(c => c.Size <= 0 ? long.MaxValue : c.Size)
            .ThenBy(c => c.Alias, StringComparer.Ordinal)
            .ToList();
    }

    internal static string? SystemLanguageCode()
    {
        try
        {
            string name = CultureInfo.CurrentUICulture.Name;
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name.Replace('_', '-');
            }

            string two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return string.IsNullOrWhiteSpace(two) || two == "iv" ? null : two;
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException)
        {
            return null;
        }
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

    private static bool IsStreamingAsr(UpstreamCatalog.Record? record)
    {
        if (record is null)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(record.Role)
            && !string.Equals(record.Role, "asr", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (record.Capabilities is null
            || !record.Capabilities.TryGetValue("streaming", out UpstreamCatalog.Capability? streaming)
            || !streaming.Supported)
        {
            return false;
        }

        // Keep only models that actually transcribe speech.
        return record.Capabilities.TryGetValue("transcribe", out UpstreamCatalog.Capability? transcribe)
            && transcribe.Supported;
    }
}

/// <summary>Small window to choose/download a streaming model and the language hint.</summary>
internal sealed class ModelSettingsWindow : Window, IDisposable
{
    private const string AutoChoice = "(auto — laisser le modèle décider)";
    private const string AllLanguagesChoice = "Toutes les langues";

    private readonly ListBox _models = new() { Height = 230 };
    private readonly ComboBox _modelLanguageFilter = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _languages = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, FontSize = 11 };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Height = 10, IsVisible = false };
    private readonly Button _downloadButton = new() { Content = "Télécharger", HorizontalAlignment = HorizontalAlignment.Right, IsVisible = false };
    private readonly Button _applyButton = new() { Content = "Utiliser ce modèle", HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Button _cancelButton = new() { Content = "Fermer", HorizontalAlignment = HorizontalAlignment.Right };

    private readonly List<ModelChoice> _allChoices;
    private List<ModelChoice> _visibleChoices = [];
    private readonly Func<ModelChoice, string?, bool> _apply;
    private readonly string _initialModelPath;
    private string? _currentLanguage;
    private bool _updating;
    private CancellationTokenSource? _downloadCts;

    internal ModelSettingsWindow(
        IReadOnlyList<ModelChoice> choices,
        string currentModelPath,
        string? currentLanguage,
        Func<ModelChoice, string?, bool> apply)
    {
        _allChoices = choices.ToList();
        _apply = apply;
        _initialModelPath = currentModelPath;
        _currentLanguage = currentLanguage;

        Title = "TranscribeCppSharp Dictation — modèle et langue";
        Width = 700;
        MinWidth = 560;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;

        _modelLanguageFilter.SelectionChanged += (_, _) => RefreshModelList(preserveSelection: false);
        _models.SelectionChanged += (_, _) => { PopulateLanguages(); UpdateButtons(); };
        _downloadButton.Click += async (_, _) => await DownloadSelectedAsync();
        _applyButton.Click += (_, _) => ApplySelected();
        _cancelButton.Click += (_, _) => Close();
        Closed += (_, _) => Dispose();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _downloadButton, _cancelButton, _applyButton },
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
                    Text = "Modèles streaming ASR du catalogue. Les modèles installés sont utilisables tout de suite ; les autres peuvent être téléchargés (vérifiés par sha256).",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Brushes.Gray,
                    FontSize = 11,
                },
                new TextBlock { Text = "Filtrer par langue", FontWeight = FontWeight.SemiBold },
                _modelLanguageFilter,
                new TextBlock { Text = "Modèle", FontWeight = FontWeight.SemiBold },
                _models,
                _progress,
                new TextBlock { Text = "Langue parlée", FontWeight = FontWeight.SemiBold },
                _languages,
                _hint,
                buttons,
            },
        };
        Content = content;

        PopulateLanguageFilter();
        RefreshModelList(preserveSelection: false);
    }

    private void PopulateLanguageFilter()
    {
        var languages = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ModelChoice choice in _allChoices)
        {
            foreach (string language in choice.Languages)
            {
                if (!string.IsNullOrWhiteSpace(language))
                {
                    languages.Add(language);
                }
            }
        }

        var items = new List<string> { AllLanguagesChoice };
        string? systemLanguage = DictationModelCatalog.SystemLanguageCode();
        string? systemItem = null;
        if (!string.IsNullOrWhiteSpace(systemLanguage))
        {
            string primary = systemLanguage.Split(['-', '_'])[0];
            string? exact = languages.FirstOrDefault(l => string.Equals(l, systemLanguage, StringComparison.OrdinalIgnoreCase));
            string? primaryMatch = languages.FirstOrDefault(l => string.Equals(l.Split(['-', '_'])[0], primary, StringComparison.OrdinalIgnoreCase));
            string match = exact ?? primaryMatch ?? systemLanguage;
            systemItem = $"Langue du système ({match})";
            items.Add(systemItem);
            languages.Add(match);
        }

        foreach (string language in languages)
        {
            items.Add(language);
        }

        _modelLanguageFilter.ItemsSource = items;
        _modelLanguageFilter.SelectedItem = systemItem ?? AllLanguagesChoice;
    }

    private string? SelectedFilterLanguage()
    {
        if (_modelLanguageFilter.SelectedItem is not string value || value == AllLanguagesChoice)
        {
            return null;
        }

        const string prefix = "Langue du système (";
        if (value.StartsWith(prefix, StringComparison.Ordinal) && value.EndsWith(')'))
        {
            return value[prefix.Length..^1];
        }

        return value;
    }

    private void RefreshModelList(bool preserveSelection)
    {
        string? previousAlias = preserveSelection ? SelectedChoice()?.Alias : null;
        string? filterLanguage = SelectedFilterLanguage();
        _visibleChoices = DictationModelCatalog.OrderForLanguage(_allChoices, filterLanguage).ToList();
        _models.ItemsSource = _visibleChoices.Select(c => c.Display).ToList();

        int index = -1;
        if (previousAlias is not null)
        {
            index = _visibleChoices.FindIndex(c => string.Equals(c.Alias, previousAlias, StringComparison.Ordinal));
        }

        if (index < 0 && !string.IsNullOrWhiteSpace(_initialModelPath))
        {
            string full = Path.GetFullPath(_initialModelPath);
            index = _visibleChoices.FindIndex(c => string.Equals(Path.GetFullPath(c.Path), full, StringComparison.Ordinal));
        }

        if (index < 0 && filterLanguage is not null)
        {
            index = _visibleChoices.FindIndex(c => c.IsInstalled && c.SupportsLanguage(filterLanguage));
            if (index < 0)
            {
                index = _visibleChoices.FindIndex(c => c.SupportsLanguage(filterLanguage));
            }
        }

        if (index < 0)
        {
            index = _visibleChoices.FindIndex(c => c.IsInstalled);
        }

        _models.SelectedIndex = index >= 0 ? index : (_visibleChoices.Count > 0 ? 0 : -1);
        if (_visibleChoices.Count == 0)
        {
            _hint.Text = "Aucun modèle streaming ASR trouvé dans le catalogue.";
        }

        PopulateLanguages();
        UpdateButtons();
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
            ModelChoice? choice = SelectedChoice();
            if (choice is null)
            {
                _languages.ItemsSource = new[] { AutoChoice };
                _languages.SelectedIndex = 0;
                return;
            }

            var items = new List<string> { AutoChoice };
            items.AddRange(choice.Languages.OrderBy(l => l, StringComparer.Ordinal));
            _languages.ItemsSource = items;

            string? wanted = _currentLanguage ?? PreferredLanguageForChoice(choice);
            int selected = wanted is null ? 0 : items.FindIndex(l => ModelChoice.LanguageMatches(l, wanted));
            _languages.SelectedIndex = selected >= 0 ? selected : 0;

            string installHint = choice.IsInstalled
                ? "Modèle déjà téléchargé."
                : "Modèle non téléchargé : clique sur Télécharger (vérification sha256).";
            _hint.Text = choice.Languages.Length switch
            {
                0 => $"{installHint} Langues non déclarées par le catalogue ; le modèle utilisera son comportement par défaut.",
                1 => $"{installHint} Ce modèle ne déclare qu'une langue : {choice.Languages[0]}.",
                _ => $"{installHint} {choice.Languages.Length} langues déclarées ; choisis la langue parlée pour guider le modèle (ou auto).",
            };
        }
        finally
        {
            _updating = false;
        }
    }

    private string? PreferredLanguageForChoice(ModelChoice choice)
    {
        string? filter = SelectedFilterLanguage();
        if (filter is not null && choice.SupportsLanguage(filter))
        {
            return filter;
        }

        string? system = DictationModelCatalog.SystemLanguageCode();
        if (system is not null && choice.SupportsLanguage(system))
        {
            return system;
        }

        return null;
    }

    private void UpdateButtons()
    {
        ModelChoice? choice = SelectedChoice();
        bool downloading = _downloadCts is not null;
        _downloadButton.IsVisible = choice is { IsInstalled: false, Descriptor: not null };
        _downloadButton.IsEnabled = _downloadButton.IsVisible && !downloading;
        _applyButton.IsEnabled = choice is { IsInstalled: true } && !downloading;
        _modelLanguageFilter.IsEnabled = !downloading;
        _models.IsEnabled = !downloading;
        _languages.IsEnabled = !downloading;
    }

    private void ApplySelected()
    {
        ModelChoice? choice = SelectedChoice();
        if (choice is null)
        {
            _hint.Text = "Aucun modèle sélectionné.";
            return;
        }

        if (!choice.IsInstalled)
        {
            _hint.Text = "Ce modèle n'est pas encore téléchargé. Clique sur Télécharger.";
            return;
        }

        string? language = SelectedLanguage();
        if (_apply(choice, language))
        {
            Close();
        }
        else
        {
            _hint.Text = "Une dictée est en cours : arrête-la avant de changer de modèle.";
        }
    }

    private async Task DownloadSelectedAsync()
    {
        ModelChoice? choice = SelectedChoice();
        if (choice?.Descriptor is null)
        {
            _hint.Text = "Aucun modèle téléchargeable sélectionné.";
            return;
        }

        if (choice.IsInstalled)
        {
            _hint.Text = "Ce modèle est déjà installé.";
            return;
        }

        _downloadCts = new CancellationTokenSource();
        _progress.IsVisible = true;
        _progress.Value = 0;
        _hint.Text = $"Téléchargement de {choice.Alias}…";
        UpdateButtons();
        try
        {
            var progress = new Progress<double>(value =>
            {
                _progress.Value = Math.Clamp(value * 100.0, 0, 100);
            });
            string path = await Task.Run(() => ModelStore.Resolve(
                choice.Descriptor.Alias,
                choice.Descriptor.Quant,
                TextWriter.Null,
                progress,
                _downloadCts.Token));

            _allChoices[_allChoices.FindIndex(c => c.Alias == choice.Alias)] = choice with { IsInstalled = true, Path = path };
            _progress.Value = 100;
            _hint.Text = $"Téléchargement terminé : {choice.Alias}.";
            RefreshModelList(preserveSelection: true);
        }
        catch (OperationCanceledException)
        {
            _hint.Text = "Téléchargement annulé.";
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException)
        {
            _hint.Text = $"Téléchargement impossible : {ex.Message}";
        }
        finally
        {
            _downloadCts.Dispose();
            _downloadCts = null;
            _progress.IsVisible = false;
            UpdateButtons();
        }
    }

    private ModelChoice? SelectedChoice()
    {
        int index = _models.SelectedIndex;
        return index >= 0 && index < _visibleChoices.Count ? _visibleChoices[index] : null;
    }

    private string? SelectedLanguage()
    {
        if (_languages.SelectedItem is string text && text != AutoChoice)
        {
            return text;
        }

        return null;
    }

    public void Dispose()
    {
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _downloadCts = null;
    }
}
