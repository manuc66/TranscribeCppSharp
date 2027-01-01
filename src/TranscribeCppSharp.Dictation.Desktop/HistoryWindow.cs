using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Dictation history window: list/search (LexiSharp), detail, copy the
/// delivered text and delete with a two-click confirmation. The logic lives in
/// <see cref="HistoryViewModel"/>.
/// </summary>
internal sealed class HistoryWindow : Window
{
    private readonly HistoryViewModel _viewModel;
    private readonly ListBox _list = new();
    private readonly TextBox _search = new() { PlaceholderText = "Rechercher…" };
    private readonly Button _copyButton = new() { Content = "Copier" };
    private readonly Button _deleteButton = new() { Content = "Supprimer" };
    private readonly Button _refreshButton = new() { Content = "Rafraîchir" };
    private readonly TextBlock _detailHeader = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _rawBox = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 80,
    };
    private readonly TextBox _deliveredBox = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 80,
    };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private bool _confirmDelete;
    private bool _suppressSelection;

    public HistoryWindow(HistoryViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        Title = "TranscribeCppSharp Dictation — History";
        Width = 820;
        Height = 520;
        MinWidth = 600;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _list.ItemTemplate = new FuncDataTemplate<HistoryRow>((row, _) => new TextBlock
        {
            Text = row?.ListLine ?? string.Empty,
            TextWrapping = TextWrapping.NoWrap,
        });
        _list.ItemsSource = viewModel.Entries;
        _list.SelectionChanged += OnSelectionChanged;

        _search.TextChanged += (_, _) =>
        {
            ResetDeleteConfirmation();
            WithSuppressedSelection(() => _viewModel.SetQuery(_search.Text ?? string.Empty));
            SyncSelection();
            UpdateDetail();
        };

        _refreshButton.Click += (_, _) =>
        {
            ResetDeleteConfirmation();
            WithSuppressedSelection(() => _viewModel.Refresh());
            SyncSelection();
            UpdateDetail();
        };

        _copyButton.Click += (_, _) =>
        {
            _viewModel.CopySelected();
            UpdateDetail();
        };

        _deleteButton.Click += (_, _) =>
        {
            if (_viewModel.SelectedEntry is null)
            {
                UpdateButtons();
                return;
            }

            if (!_confirmDelete)
            {
                _confirmDelete = true;
                _deleteButton.Content = "Confirmer la suppression";
                _status.Text = $"Supprimer définitivement {_viewModel.SelectedEntry.Id} ? Cliquer à nouveau pour confirmer.";
                return;
            }

            ResetDeleteConfirmation();
            WithSuppressedSelection(() => _viewModel.DeleteSelected());
            SyncSelection();
            UpdateDetail();
        };

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _search, _copyButton, _deleteButton, _refreshButton },
        };
        _search.Width = 300;

        var listPane = new DockPanel { Margin = new Thickness(0, 8, 8, 0) };
        var listHeader = new TextBlock { Text = "Dictées", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(listHeader, Dock.Top);
        listPane.Children.Add(listHeader);
        listPane.Children.Add(_list);

        var detailStack = new StackPanel { Spacing = 4 };
        detailStack.Children.Add(_detailHeader);
        detailStack.Children.Add(new TextBlock { Text = "Brut :", Margin = new Thickness(0, 6, 0, 0) });
        detailStack.Children.Add(_rawBox);
        detailStack.Children.Add(new TextBlock { Text = "Livré :", Margin = new Thickness(0, 6, 0, 0) });
        detailStack.Children.Add(_deliveredBox);
        var detailScroll = new ScrollViewer { Content = detailStack, Margin = new Thickness(0, 8, 0, 0) };

        var main = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2*,3*"),
            Margin = new Thickness(0, 8, 0, 8),
        };
        Grid.SetColumn(listPane, 0);
        Grid.SetColumn(detailScroll, 1);
        main.Children.Add(listPane);
        main.Children.Add(detailScroll);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(_status);
        root.Children.Add(main);
        Content = root;

        WithSuppressedSelection(() => _viewModel.Refresh());
        SyncSelection();
        UpdateDetail();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection)
        {
            return;
        }

        ResetDeleteConfirmation();
        _viewModel.Select(_list.SelectedItem as HistoryRow);
        UpdateDetail();
    }

    private void WithSuppressedSelection(Action action)
    {
        _suppressSelection = true;
        try
        {
            action();
        }
        finally
        {
            _suppressSelection = false;
        }
    }

    private void SyncSelection()
    {
        WithSuppressedSelection(() =>
        {
            HistoryRow? selected = _viewModel.SelectedEntry;
            _list.SelectedItem = selected is null
                ? null
                : _viewModel.Entries.FirstOrDefault(row => row.Id == selected.Id);
        });
    }

    private void UpdateDetail()
    {
        HistoryRow? selected = _viewModel.SelectedEntry;
        if (selected is null)
        {
            _detailHeader.Text = "Aucune entrée sélectionnée.";
            _rawBox.Text = string.Empty;
            _deliveredBox.Text = string.Empty;
        }
        else
        {
            _detailHeader.Text =
                $"{selected.Id}\n{selected.SavedAtDisplay} · {selected.Delivery} · {selected.App}\n"
                + $"Modèle : {selected.Model} · Durée : {selected.Duration}\nErreur : {selected.Error}";
            _rawBox.Text = selected.RawText;
            _deliveredBox.Text = selected.DeliveredText;
        }

        _status.Text = _viewModel.Status ?? string.Empty;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool hasSelection = _viewModel.SelectedEntry is not null;
        _copyButton.IsEnabled = hasSelection;
        _deleteButton.IsEnabled = hasSelection;
    }

    private void ResetDeleteConfirmation()
    {
        _confirmDelete = false;
        _deleteButton.Content = "Supprimer";
    }
}
