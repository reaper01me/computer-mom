using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ComputerMom.Core;

namespace ComputerMom.App;

public partial class MainWindow
{
    private void OnOverviewNavChecked(object sender, RoutedEventArgs e)
    {
        if (_ready)
            ShowOverview();
    }

    private void OnRulesNavChecked(object sender, RoutedEventArgs e)
    {
        if (_ready)
            ShowRules();
    }

    private void OnSettingsNavChecked(object sender, RoutedEventArgs e)
    {
        if (_ready)
            ShowSettings();
    }

    private void ShowOverview()
    {
        SetPage(
            "Overview",
            "Watch for new files and see what Computer Mom has sorted.");
        ClearHeaderActions();

        var page = new StackPanel();
        page.Children.Add(BuildHeroCard());
        page.Children.Add(BuildStatsRow());
        page.Children.Add(BuildActivityCard());
        SetPageContent(page);
        RefreshHistory();
        UpdateWatchChrome();
    }

    private Border BuildHeroCard()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeBrush("Border"),
            Padding = new Thickness(20, 16, 20, 14),
            Margin = new Thickness(0, 0, 0, 12),
            Background = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#2A1317"),
                (Color)ColorConverter.ConvertFromString("#0F0A0B"),
                35)
        };
        var content = new StackPanel();
        var actions = new Grid();
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var information = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var stateLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 7)
        };
        _heroDot = new System.Windows.Shapes.Ellipse
        {
            Width = 8,
            Height = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        _heroEyebrow = new TextBlock
        {
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        stateLine.Children.Add(_heroDot);
        stateLine.Children.Add(_heroEyebrow);
        information.Children.Add(stateLine);
        _heroTitle = new TextBlock
        {
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        information.Children.Add(_heroTitle);
        _heroSubtitle = new TextBlock
        {
            Style = ThemeStyle("PageSubtitle"),
            Margin = new Thickness(0, 6, 24, 0),
            MaxWidth = 460
        };
        information.Children.Add(_heroSubtitle);
        actions.Children.Add(information);

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(18, 0, 0, 0)
        };
        var watchButton = new Button { MinWidth = 124, Height = 34 };
        _watchButton = watchButton;
        watchButton.Click += async (_, _) => await ToggleWatchingAsync(watchButton);
        buttonRow.Children.Add(watchButton);

        var undoButton = new Button
        {
            Content = "Undo last move",
            Style = ThemeStyle("GhostButton"),
            Height = 34,
            MinWidth = 116,
            Margin = new Thickness(8, 0, 0, 0),
            IsEnabled = !_existingSweepRunning && _store.GetLastUndoableOperation().Count > 0
        };
        _undoButton = undoButton;
        undoButton.Click += async (_, _) => await UndoLastAsync(undoButton);
        buttonRow.Children.Add(undoButton);
        Grid.SetColumn(buttonRow, 1);
        actions.Children.Add(buttonRow);
        content.Children.Add(actions);
        content.Children.Add(new Border
        {
            Height = 1,
            Background = ThemeBrush("BorderSoft"),
            Margin = new Thickness(0, 14, 0, 11)
        });
        content.Children.Add(BuildTogglesRow());
        card.Child = content;
        return card;
    }

    private UIElement BuildTogglesRow()
    {
        var panel = new StackPanel();
        var sortExistingToggle = new CheckBox
        {
            Content = "Sort existing files",
            Style = ThemeStyle("ToggleSwitch"),
            IsChecked = _settings.SortExistingFiles,
            ToolTip = "One-time: when watching starts, files already in watched folders are sorted too."
        };
        _sortExistingToggle = sortExistingToggle;
        sortExistingToggle.Checked += (_, _) =>
        {
            _settings.SortExistingFiles = true;
            SaveSettings();
        };
        sortExistingToggle.Unchecked += (_, _) =>
        {
            _settings.SortExistingFiles = false;
            SaveSettings();
        };
        panel.Children.Add(sortExistingToggle);
        panel.Children.Add(new TextBlock
        {
            Style = ThemeStyle("Hint"),
            Text = "Sort files already in watched folders once when watching starts.",
            Margin = new Thickness(44, 5, 0, 0)
        });
        return panel;
    }

    private UIElement BuildStatsRow()
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        for (var index = 0; index < 3; index++)
            grid.ColumnDefinitions.Add(new ColumnDefinition());

        var rules = StatCard("Rules", out _statRulesValue);
        grid.Children.Add(rules);
        var history = _store.GetHistory();
        var movedCount = history.Count(action => action.Status == "Completed");
        var moved = StatCard("Files sorted", out _statMovedValue);
        _statMovedValue.Text = movedCount.ToString();
        moved.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(moved, 1);
        grid.Children.Add(moved);
        var lastAction = history.LastOrDefault(action => action.Status == "Completed");
        var last = StatCard("Last sorted", out _statLastValue);
        _statLastValue.Text = lastAction is null ? "—" : lastAction.CreatedAt.ToLocalTime().ToString("g");
        last.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(last, 2);
        grid.Children.Add(last);
        return grid;
    }

    private static Border StatCard(string label, out TextBlock valueText)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Style = ThemeStyle("Hint"), Text = label });
        valueText = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 7, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        stack.Children.Add(valueText);
        return new Border
        {
            Style = ThemeStyle("Card"),
            Padding = new Thickness(15, 13, 15, 13),
            Child = stack
        };
    }

    private void UpdateStats(IReadOnlyList<FileAction> history)
    {
        if (_statRulesValue is not null)
            _statRulesValue.Text = _rules.Count.ToString();
        var completed = history.Where(action => action.Status == "Completed").ToArray();
        if (_statMovedValue is not null)
            _statMovedValue.Text = completed.Length.ToString();
        if (_statLastValue is not null)
            _statLastValue.Text = completed.LastOrDefault()?.CreatedAt.ToLocalTime().ToString("g") ?? "—";
    }

    private Border BuildActivityCard()
    {
        var card = new Border
        {
            Style = ThemeStyle("Card"),
            Padding = new Thickness(18, 15, 18, 14)
        };
        var stack = new StackPanel();
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Style = ThemeStyle("CardTitle"), Text = "Recent activity" });

        var clearButton = new Button
        {
            Content = "Clear history",
            Style = ThemeStyle("GhostButton"),
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0)
        };
        _clearHistoryButton = clearButton;
        clearButton.Click += (_, _) => ClearHistory();
        Grid.SetColumn(clearButton, 1);
        header.Children.Add(clearButton);
        stack.Children.Add(header);
        stack.Children.Add(new Border
        {
            Height = 1,
            Background = ThemeBrush("BorderSoft"),
            Margin = new Thickness(0, 12, 0, 5)
        });
        _historyPanel = new StackPanel();
        stack.Children.Add(_historyPanel);
        card.Child = stack;
        return card;
    }

    private void SetPage(string title, string subtitle)
    {
        PageTitle.Text = title;
        PageSubtitle.Text = subtitle;
    }

    private void ClearHeaderActions() => HeaderActions.Children.Clear();

    private void SetPageContent(UIElement content)
    {
        PageScroll.ScrollToTop();
        PageHost.Content = content;
    }

    private void UpdateWatchChrome()
    {
        var watching = _watcher.IsWatching;
        var stateBrush = ThemeBrush(watching ? "Green" : "Muted");
        WatchDot.Fill = stateBrush;
        WatchStateText.Text = watching ? "Watching" : "Stopped";
        WatchStateText.Foreground = ThemeBrush(watching ? "GreenText" : "Text");
        WatchScopeText.Text = _settings.WatchScope == WatchScope.Everywhere
            ? "New files on connected drives"
            : string.IsNullOrWhiteSpace(_settings.SortFolder)
                ? "No watch folder selected"
                : _settings.SortFolder;

        if (_watchButton is not null)
        {
            if (_watchButton.IsEnabled)
            {
                _watchButton.Content = watching ? "Stop watching" : "Start watching";
                _watchButton.Style = ThemeStyle(watching ? "DangerButton" : "PrimaryButton");
            }
        }
        if (_heroDot is not null)
            _heroDot.Fill = stateBrush;
        if (_heroEyebrow is not null)
        {
            _heroEyebrow.Text = watching ? "WATCHING" : "STOPPED";
            _heroEyebrow.Foreground = ThemeBrush(watching ? "GreenText" : "Muted");
        }
        if (_heroTitle is not null)
            _heroTitle.Text = watching ? "New files are being sorted" : "Watcher is stopped";
        if (_heroSubtitle is not null)
            _heroSubtitle.Text = watching
                ? _settings.WatchScope == WatchScope.Everywhere
                    ? "Computer Mom is watching connected local drives for matching new files."
                    : $"Computer Mom is watching {_settings.SortFolder} for matching new files."
                : "Start watching when you are ready. Files are never moved while watching is stopped.";
    }

    private static Style ThemeStyle(string key) => (Style)Application.Current.FindResource(key);

}
