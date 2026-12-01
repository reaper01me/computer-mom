using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using ComputerMom.Core;
using Microsoft.Win32;

namespace ComputerMom.App;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static readonly Lazy<string[]> KnownFileExtensions = new(CreateKnownFileExtensions);
    private static readonly string[] CommonSortableExtensions =
    [
        ".jpg", ".jpeg", ".png", ".pdf", ".mp4", ".docx", ".xlsx", ".zip", ".txt", ".csv",
        ".pptx", ".webp", ".gif", ".mp3", ".mov", ".7z", ".rar", ".heic", ".doc", ".xls",
        ".ppt", ".rtf", ".svg", ".wav", ".mkv", ".json", ".md", ".py", ".rb", ".js", ".ps1"
    ];
    private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly LocalStateStore _store;
    private readonly FileOrganizer _organizer;
    private readonly FolderWatcher _watcher;
    private readonly List<FileRule> _rules;
    private AppSettings _settings;
    private TextBlock? _statusText;
    private StackPanel? _historyPanel;
    private StackPanel? _folderFilterFoldersPanel;
    private ContentControl? _pageContent;
    private FrameworkElement? _ruleHeaders;
    private Button? _watchButton;
    private Button? _undoButton;
    private Button? _clearHistoryButton;
    private CheckBox? _sortExistingToggle;
    private TextBlock? _statRulesValue;
    private TextBlock? _statMovedValue;
    private TextBlock? _statLastValue;
    private System.Windows.Shapes.Ellipse? _heroDot;
    private TextBlock? _heroEyebrow;
    private TextBlock? _heroTitle;
    private TextBlock? _heroSubtitle;
    private CancellationTokenSource? _existingSweepCancellation;
    private bool _existingSweepRunning;
    private bool _showAllHistory;
    private bool _busy;
    private bool _ready;

    public MainWindow()
    {
        InitializeComponent();
        _store = new LocalStateStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ComputerMom"));
        _organizer = new FileOrganizer(_store);
        _rules = _store.GetRules().ToList();
        _settings = _store.GetSettings();
        _watcher = new FolderWatcher(
            _organizer,
            () => _store.GetRules(),
            ReportWatcherError,
            ReportWatcherChange);
        _statusText = StatusText;
        _ready = true;
        OverviewNav.IsChecked = true;
        UpdateWatchChrome();
        Closing += (_, _) => _watcher.Dispose();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var darkMode = 1;
        DwmSetWindowAttribute(hwnd, 20, ref darkMode, sizeof(int));
    }

    private void BuildShellLegacy()
    {
        var shell = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brand = new StackPanel();
        brand.Children.Add(new TextBlock
        {
            Text = "Computer Mom",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
        });
        header.Children.Add(brand);

        var navigation = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var dashboardButton = MakeButton("Dashboard", false);
        dashboardButton.Click += (_, _) => ShowOverview();
        var settingsButton = MakeButton("Settings", false);
        settingsButton.Margin = new Thickness(8, 0, 0, 0);
        settingsButton.Click += (_, _) => ShowSettings();
        navigation.Children.Add(dashboardButton);
        navigation.Children.Add(settingsButton);
        Grid.SetColumn(navigation, 1);
        header.Children.Add(navigation);

        DockPanel.SetDock(header, Dock.Top);
        shell.Children.Add(header);
        _pageContent = new ContentControl();
        shell.Children.Add(_pageContent);
        Root.Children.Add(shell);
        _shellContent = shell;
    }

    private DockPanel? _shellContent;

    private void ShowDashboardLegacy()
    {
        if (_shellContent is null)
            return;
        var body = new StackPanel();

        var actionBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 10)
        };
        var watchButton = MakeButton(_watcher.IsWatching ? "Stop Watching" : "Start Watching");
        _watchButton = watchButton;
        ApplyWatchButtonStyle();
        watchButton.Click += async (_, _) => await ToggleWatchingAsync(watchButton);
        var undoButton = MakeButton("Undo Last Action", false);
        _undoButton = undoButton;
        undoButton.Margin = new Thickness(8, 0, 0, 0);
        undoButton.Click += async (_, _) => await UndoLastAsync(undoButton);
        actionBar.Children.Add(watchButton);
        actionBar.Children.Add(undoButton);
        var sortExistingPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0)
        };
        var sortExistingToggle = new CheckBox
        {
            Content = "Sort existing files",
            IsChecked = _settings.SortExistingFiles,
            ToolTip = "One-time: when you click Start Watching, files already in the watched folders are sorted too, then this switches off.",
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
        sortExistingPanel.Children.Add(sortExistingToggle);
        sortExistingPanel.Children.Add(new TextBlock
        {
            Text = "Sort files already in watched folders once when watching starts.",
            FontSize = 10,
            Foreground = ThemeBrush("Muted"),
            Margin = new Thickness(20, 2, 0, 0)
        });
        actionBar.Children.Add(sortExistingPanel);
        body.Children.Add(actionBar);

        var ruleHeaders = (FrameworkElement)BuildRuleHeaders();
        ruleHeaders.Visibility = _rules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _ruleHeaders = ruleHeaders;
        body.Children.Add(ruleHeaders);
        var rows = new StackPanel();
        foreach (var rule in _rules)
            rows.Children.Add(BuildRuleRow(rule, rows));
        body.Children.Add(rows);

        var addButton = MakeButton("+  Add rule", false);
        addButton.HorizontalAlignment = HorizontalAlignment.Left;
        addButton.Margin = new Thickness(0, 8, 0, 0);
        addButton.Click += (_, _) =>
        {
            var rule = new FileRule();
            _rules.Add(rule);
            SaveRules();
            ruleHeaders.Visibility = Visibility.Visible;
            rows.Children.Add(BuildRuleRow(rule, rows));
        };
        body.Children.Add(addButton);

        _statusText = new TextBlock
        {
            Text = CurrentWatchStatus(),
            Foreground = ThemeBrush("Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        body.Children.Add(_statusText);

        var activityHeader = new Grid
        {
            Margin = new Thickness(0, 12, 0, 6)
        };
        activityHeader.ColumnDefinitions.Add(new ColumnDefinition());
        activityHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        activityHeader.Children.Add(new TextBlock
        {
            Text = "Recent activity",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var clearHistoryButton = MakeButton("Clear history", false);
        clearHistoryButton.Padding = new Thickness(8, 0, 8, 0);
        clearHistoryButton.MinHeight = 26;
        clearHistoryButton.Click += (_, _) => ClearHistory();
        _clearHistoryButton = clearHistoryButton;
        Grid.SetColumn(clearHistoryButton, 1);
        activityHeader.Children.Add(clearHistoryButton);
        body.Children.Add(activityHeader);
        _historyPanel = new StackPanel();
        body.Children.Add(_historyPanel);
        RefreshHistory();

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body
        };
        ReplaceShellContent(scroll);
    }

    private void ShowSettingsLegacy()
    {
        if (_shellContent is null)
            return;
        _settings.FolderFilterFolders ??= [];
        var body = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };

        var watchFolderSection = AddSettingsSection(body, "Watch folder", "Choose where Computer Mom looks for new files.", first: true);
        var watchLocation = new Grid();
        watchLocation.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        watchLocation.ColumnDefinitions.Add(new ColumnDefinition());
        watchLocation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var watchScope = new ComboBox
        {
            SelectedValuePath = "Tag",
            Margin = new Thickness(0, 0, 6, 0)
        };
        watchScope.Items.Add(new ComboBoxItem { Content = "Everywhere", Tag = WatchScope.Everywhere });
        watchScope.Items.Add(new ComboBoxItem { Content = "Sort somewhere", Tag = WatchScope.SortSomewhere });
        watchScope.SelectedValue = _settings.WatchScope;
        var watchFolderPath = MakeTextBox(_settings.SortFolder);
        watchFolderPath.IsReadOnly = true;
        watchFolderPath.ToolTip = "Selected watch folder";
        Grid.SetColumn(watchFolderPath, 1);
        var watchFolderBrowse = MakeButton("Browse…", false);
        watchFolderBrowse.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(watchFolderBrowse, 2);
        void UpdateWatchFolderControls()
        {
            var useSelectedFolder = _settings.WatchScope == WatchScope.SortSomewhere;
            watchFolderPath.IsEnabled = useSelectedFolder;
            watchFolderBrowse.IsEnabled = useSelectedFolder;
            watchFolderPath.Text = _settings.SortFolder;
        }
        watchScope.SelectionChanged += (_, _) =>
        {
            if (watchScope.SelectedValue is not WatchScope scope)
                return;
            _settings.WatchScope = scope;
            UpdateWatchFolderControls();
            SaveSettings();
        };
        watchFolderBrowse.Click += (_, _) =>
        {
            var selected = BrowseForFolder(_settings.SortFolder, "Choose the watch folder");
            if (selected is null)
                return;
            _settings.SortFolder = selected;
            UpdateWatchFolderControls();
            SaveSettings();
        };
        watchLocation.Children.Add(watchScope);
        watchLocation.Children.Add(watchFolderPath);
        watchLocation.Children.Add(watchFolderBrowse);
        watchFolderSection.Children.Add(watchLocation);
        UpdateWatchFolderControls();

        var startupSection = AddSettingsSection(body, "Startup", "Choose whether the app opens when you sign in.");
        var startupToggle = new CheckBox
        {
            Content = "Open Computer Mom when I sign in",
            IsChecked = _settings.LaunchOnStartup,
        };
        startupToggle.Checked += (_, _) => UpdateStartupSetting(true);
        startupToggle.Unchecked += (_, _) => UpdateStartupSetting(false);
        startupSection.Children.Add(startupToggle);

        var newFilesSection = AddSettingsSection(
            body,
            "New files only",
            "Ignores files that were restored, renamed, deleted or undone, so only fresh downloads get moved.");
        var strictNewFilesToggle = new CheckBox
        {
            Content = "Only move brand-new files",
            IsChecked = _settings.StrictNewFilesOnly,
        };
        strictNewFilesToggle.Checked += (_, _) =>
        {
            _settings.StrictNewFilesOnly = true;
            SaveSettings();
        };
        strictNewFilesToggle.Unchecked += (_, _) =>
        {
            _settings.StrictNewFilesOnly = false;
            SaveSettings();
        };
        newFilesSection.Children.Add(strictNewFilesToggle);

        var folderFilterSection = AddSettingsSection(body, "Folder filter", "All folders are watched.");
        var filterMode = new ComboBox
        {
            SelectedValuePath = "Tag",
            Margin = new Thickness(0, 0, 0, 6)
        };
        filterMode.Items.Add(new ComboBoxItem { Content = "Off", Tag = FolderFilterMode.Off });
        filterMode.Items.Add(new ComboBoxItem { Content = "Ignore", Tag = FolderFilterMode.Ignore });
        filterMode.Items.Add(new ComboBoxItem { Content = "Only these", Tag = FolderFilterMode.OnlyThese });
        filterMode.SelectedValue = _settings.FolderFilterMode;
        var folderFilterHint = folderFilterSection.Children.OfType<TextBlock>().Last();
        void UpdateFilterHint()
        {
            folderFilterHint.Text = _settings.FolderFilterMode switch
            {
                FolderFilterMode.Ignore => "Files inside these folders are never moved. Good for screenshots.",
                FolderFilterMode.OnlyThese => "Only files inside these folders are moved.",
                _ => "All folders are watched."
            };
        }
        filterMode.SelectionChanged += (_, _) =>
        {
            if (filterMode.SelectedValue is not FolderFilterMode mode)
                return;
            _settings.FolderFilterMode = mode;
            UpdateFilterHint();
            SaveSettings();
        };
        UpdateFilterHint();
        folderFilterSection.Children.Add(filterMode);

        var foldersPanel = new StackPanel();
        _folderFilterFoldersPanel = foldersPanel;
        var folderList = new Border
        {
            Background = ThemeBrush("Surface"),
            BorderBrush = ThemeBrush("Border"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6),
            MaxHeight = 132,
            AllowDrop = true
        };
        folderList.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = foldersPanel
        };
        folderList.PreviewDragOver += (_, e) =>
        {
            e.Effects = GetDroppedFolders(e.Data).Any() ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        folderList.Drop += (_, e) =>
        {
            AddFolderFilterFolders(GetDroppedFolders(e.Data));
            e.Handled = true;
        };
        folderFilterSection.Children.Add(folderList);
        RefreshFolderFilterFolders(foldersPanel);

        var addFolderButton = MakeButton("+ Add folder", false);
        addFolderButton.HorizontalAlignment = HorizontalAlignment.Left;
        addFolderButton.Margin = new Thickness(0, 8, 0, 0);
        addFolderButton.Click += (_, _) =>
        {
            var selectedFolder = BrowseForFolder(string.Empty, "Select a folder to filter");
            if (selectedFolder is not null)
                AddFolderFilterFolders([selectedFolder]);
        };
        folderFilterSection.Children.Add(addFolderButton);

        var settingsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body
        };
        settingsScroll.Loaded += (_, _) => settingsScroll.ScrollToTop();
        ReplaceShellContent(settingsScroll);
    }

    private static StackPanel AddSettingsSection(
        StackPanel page,
        string title,
        string explanation,
        bool first = false)
    {
        if (!first)
            page.Children.Add(new Border
            {
                Height = 1,
                Background = ThemeBrush("Border"),
                Margin = new Thickness(0, 10, 0, 10)
            });
        var section = new StackPanel();
        section.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeBrush("Text")
        });
        section.Children.Add(new TextBlock
        {
            Text = explanation,
            FontSize = 11,
            Foreground = ThemeBrush("Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 6)
        });
        page.Children.Add(section);
        return section;
    }

    private void RefreshFolderFilterFolders(StackPanel panel)
    {
        panel.Children.Clear();
        if (_settings.FolderFilterFolders.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "No folders added. Drop folders here or use + Add folder.",
                FontSize = 11,
                Foreground = ThemeBrush("Muted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4)
            });
            return;
        }

        foreach (var folder in _settings.FolderFilterFolders.ToArray())
        {
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var path = new TextBlock
            {
                Text = folder,
                ToolTip = folder,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 8, 0)
            };
            row.Children.Add(path);
            var removeButton = MakeButton("×", false);
            removeButton.MinWidth = 32;
            removeButton.Padding = new Thickness(8, 0, 8, 0);
            removeButton.ToolTip = "Remove folder";
            removeButton.Click += (_, _) =>
            {
                _settings.FolderFilterFolders.Remove(folder);
                SaveSettings();
                RefreshFolderFilterFolders(panel);
            };
            Grid.SetColumn(removeButton, 1);
            row.Children.Add(removeButton);
            panel.Children.Add(row);
        }
    }

    private void AddFolderFilterFolders(IEnumerable<string> folders)
    {
        foreach (var folder in folders.Where(Directory.Exists))
        {
            var fullPath = Path.GetFullPath(folder);
            if (!_settings.FolderFilterFolders.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                _settings.FolderFilterFolders.Add(fullPath);
        }
        SaveSettings();
        if (_folderFilterFoldersPanel is not null)
            RefreshFolderFilterFolders(_folderFilterFoldersPanel);
    }

    private static IEnumerable<string> GetDroppedFolders(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop) ||
            data.GetData(DataFormats.FileDrop) is not string[] paths)
            return [];
        return paths.Where(Directory.Exists);
    }

    private UIElement BuildRuleHeaders()
    {
        var grid = MakeRuleGrid();
        AddRuleColumnDefinitions(grid);
        var labels = new[] { "File type", "Destination folder", "", "", "" };
        for (var index = 0; index < labels.Length; index++)
        {
            var label = new TextBlock
            {
                Text = labels[index],
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("Text"),
                Margin = new Thickness(8, 0, 8, 8)
            };
            Grid.SetColumn(label, index);
            grid.Children.Add(label);
        }
        return grid;
    }

    private UIElement BuildRuleRow(FileRule rule, StackPanel rows)
    {
        var grid = MakeRuleGrid();
        AddRuleColumnDefinitions(grid);
        var extensionInput = MakeExtensionInput(rule.Extension, value =>
        {
            rule.Extension = value.Trim();
            SaveRules();
        });
        Grid.SetColumn(extensionInput, 0);
        grid.Children.Add(extensionInput);

        var destination = MakeTextBox(rule.DestinationFolder);
        destination.AllowDrop = true;
        destination.ToolTip = "Drop a folder from File Explorer here";
        destination.PreviewDragOver += (_, e) =>
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            e.Effects = paths is { Length: > 0 } && Directory.Exists(paths[0])
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        };
        destination.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
                paths.Length > 0 && Directory.Exists(paths[0]))
            {
                destination.Text = paths[0];
                rule.DestinationFolder = paths[0];
                SaveRules();
            }
        };
        destination.TextChanged += (_, _) =>
        {
            rule.DestinationFolder = destination.Text.Trim();
            SaveRules();
        };
        destination.Height = 32;
        var destinationInput = MakePlaceholderTextBox(destination, "Destination folder");
        Grid.SetColumn(destinationInput, 1);
        grid.Children.Add(destinationInput);

        var destinationBrowseButton = MakeButton("Browse…");
        destinationBrowseButton.Margin = new Thickness(4, 0, 4, 0);
        destinationBrowseButton.Click += (_, _) =>
        {
            var selectedFolder = BrowseForFolder(rule.DestinationFolder, "Choose the destination folder");
            if (selectedFolder is not null)
            {
                destination.Text = selectedFolder;
                rule.DestinationFolder = selectedFolder;
                SaveRules();
            }
        };
        Grid.SetColumn(destinationBrowseButton, 2);
        grid.Children.Add(destinationBrowseButton);

        var menuButton = new Button
        {
            Style = ThemeStyle("IconButton"),
            Width = 32,
            Height = 28,
            MinHeight = 0,
            Margin = new Thickness(4, 0, 4, 0),
            ToolTip = "Rule options"
        };
        var menuButtonContent = new Grid();
        var ellipsis = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        for (var index = 0; index < 3; index++)
        {
            ellipsis.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 2.5,
                Height = 2.5,
                Fill = ThemeBrush("Text"),
                Margin = new Thickness(0, index == 0 ? 0 : 1, 0, 0)
            });
        }
        menuButtonContent.Children.Add(ellipsis);
        var customizedBadge = new System.Windows.Shapes.Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = ThemeBrush("AccentText"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 3, 0),
            Visibility = IsRuleCustomized(rule) ? Visibility.Visible : Visibility.Collapsed
        };
        menuButtonContent.Children.Add(customizedBadge);
        menuButton.Content = menuButtonContent;

        var ruleOptionsPopup = BuildRuleOptionsPopup(rule, menuButton, grid, customizedBadge);
        menuButton.Click += (_, _) => ruleOptionsPopup.IsOpen = true;
        Grid.SetColumn(menuButton, 3);
        grid.Children.Add(menuButton);

        var deleteButton = MakeButton("×");
        deleteButton.FontSize = 18;
        deleteButton.Margin = new Thickness(4, 0, 4, 0);
        deleteButton.ToolTip = "Delete rule";
        deleteButton.Click += (_, _) =>
        {
            _rules.Remove(rule);
            rows.Children.Remove(grid);
            if (_rules.Count == 0 && _ruleHeaders is not null)
                _ruleHeaders.Visibility = Visibility.Collapsed;
            SaveRules();
        };
        Grid.SetColumn(deleteButton, 4);
        grid.Children.Add(deleteButton);
        grid.Opacity = rule.IsEnabled ? 1 : 0.48;
        return grid;
    }

    private Popup BuildRuleOptionsPopup(
        FileRule rule,
        Button menuButton,
        Grid ruleRow,
        System.Windows.Shapes.Ellipse customizedBadge)
    {
        var content = new StackPanel();
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 390,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content
        };
        var popupBorder = new Border
        {
            Style = ThemeStyle("RuleOptionsPopup"),
            Width = 300,
            Child = scrollViewer
        };
        popupBorder.SetValue(TextElement.FontFamilyProperty, new FontFamily("Segoe UI"));
        var popup = new Popup
        {
            PlacementTarget = menuButton,
            Placement = PlacementMode.Left,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = popupBorder
        };

        void SaveRuleChange()
        {
            customizedBadge.Visibility = IsRuleCustomized(rule) ? Visibility.Visible : Visibility.Collapsed;
            ruleRow.Opacity = rule.IsEnabled ? 1 : 0.48;
            SaveRules();
        }

        content.Children.Add(new TextBlock
        {
            Text = "Rule options",
            Style = ThemeStyle("CardTitle"),
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 8)
        });

        content.Children.Add(RuleOptionLabel("If file exists"));
        var collision = MakeRuleOptionComboBox();
        collision.Items.Add(new ComboBoxItem { Content = "Skip", Tag = CollisionBehavior.Skip });
        collision.Items.Add(new ComboBoxItem { Content = "Overwrite", Tag = CollisionBehavior.Overwrite });
        collision.Items.Add(new ComboBoxItem { Content = "Keep both", Tag = CollisionBehavior.KeepBoth });
        collision.SelectedValue = rule.CollisionBehavior;
        collision.SelectionChanged += (_, _) =>
        {
            if (collision.SelectedValue is CollisionBehavior behavior && rule.CollisionBehavior != behavior)
            {
                rule.CollisionBehavior = behavior;
                SaveRuleChange();
            }
        };
        content.Children.Add(collision);

        content.Children.Add(RuleOptionLabel("Name contains"));
        var nameContains = MakeTextBox(rule.NameContains ?? string.Empty);
        nameContains.Height = 30;
        nameContains.TextChanged += (_, _) =>
        {
            rule.NameContains = nameContains.Text;
            SaveRuleChange();
        };
        content.Children.Add(MakePlaceholderTextBox(nameContains, "Any name"));

        content.Children.Add(RuleOptionLabel("Size (MB)"));
        var sizeRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition());
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition());
        var largerThan = MakeNumericRuleInput(rule.LargerThanMb, "Larger than", value =>
        {
            rule.LargerThanMb = value;
            SaveRuleChange();
        }, placeholderLeftMargin: 22);
        var smallerThan = MakeNumericRuleInput(rule.SmallerThanMb, "Smaller than", value =>
        {
            rule.SmallerThanMb = value;
            SaveRuleChange();
        });
        Grid.SetColumn(largerThan, 0);
        Grid.SetColumn(smallerThan, 2);
        sizeRow.Children.Add(largerThan);
        sizeRow.Children.Add(smallerThan);
        content.Children.Add(sizeRow);

        content.Children.Add(RuleOptionLabel("Age"));
        content.Children.Add(MakeNumericRuleInput(rule.OlderThanDays, "Older than (days)", value =>
        {
            rule.OlderThanDays = value;
            SaveRuleChange();
        }));

        content.Children.Add(RuleOptionLabel("Date subfolders"));
        var dateSubfolders = MakeRuleOptionComboBox();
        dateSubfolders.Items.Add(new ComboBoxItem { Content = "None", Tag = DateSubfolderMode.None });
        dateSubfolders.Items.Add(new ComboBoxItem { Content = "Year", Tag = DateSubfolderMode.Year });
        dateSubfolders.Items.Add(new ComboBoxItem { Content = @"Year\Month", Tag = DateSubfolderMode.YearMonth });
        dateSubfolders.SelectedValue = rule.DateSubfolders;
        dateSubfolders.SelectionChanged += (_, _) =>
        {
            if (dateSubfolders.SelectedValue is DateSubfolderMode mode && rule.DateSubfolders != mode)
            {
                rule.DateSubfolders = mode;
                SaveRuleChange();
            }
        };
        content.Children.Add(dateSubfolders);

        var copyInsteadOfMove = MakeRuleOptionCheckBox("Copy instead of move", rule.CopyInsteadOfMove);
        copyInsteadOfMove.Checked += (_, _) =>
        {
            rule.CopyInsteadOfMove = true;
            SaveRuleChange();
        };
        copyInsteadOfMove.Unchecked += (_, _) =>
        {
            rule.CopyInsteadOfMove = false;
            SaveRuleChange();
        };
        content.Children.Add(copyInsteadOfMove);

        var enabled = MakeRuleOptionCheckBox("Rule enabled", rule.IsEnabled);
        enabled.Checked += (_, _) =>
        {
            rule.IsEnabled = true;
            SaveRuleChange();
        };
        enabled.Unchecked += (_, _) =>
        {
            rule.IsEnabled = false;
            SaveRuleChange();
        };
        content.Children.Add(enabled);
        return popup;
    }

    private static TextBlock RuleOptionLabel(string text) => new()
    {
        Text = text,
        Style = ThemeStyle("FieldLabel"),
        Margin = new Thickness(0, 7, 0, 4)
    };

    private static ComboBox MakeRuleOptionComboBox() => new()
    {
        SelectedValuePath = "Tag",
        Height = 30,
        MinHeight = 30,
        Padding = new Thickness(8, 2, 8, 2),
        Margin = new Thickness(0, 0, 0, 3)
    };

    private static CheckBox MakeRuleOptionCheckBox(string text, bool isChecked) => new()
    {
        Content = text,
        Style = ThemeStyle("ToggleSwitch"),
        IsChecked = isChecked,
        Margin = new Thickness(0, 8, 0, 0)
    };

    private UIElement MakeNumericRuleInput(
        long? value,
        string placeholder,
        Action<long?> onValueChanged,
        double placeholderLeftMargin = 8)
    {
        var box = MakeTextBox(value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        box.Height = 30;
        box.PreviewTextInput += (_, e) =>
        {
            var prospectiveText = box.Text.Remove(box.SelectionStart, box.SelectionLength)
                .Insert(box.SelectionStart, e.Text);
            e.Handled = prospectiveText.Any(character => !char.IsDigit(character)) ||
                        (prospectiveText.Length > 0 &&
                         !long.TryParse(prospectiveText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedInput));
        };
        DataObject.AddPastingHandler(box, (_, e) =>
        {
            if (!long.TryParse(e.DataObject.GetData(DataFormats.Text) as string, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var parsedPaste))
                e.CancelCommand();
        });
        box.TextChanged += (_, _) =>
        {
            if (box.Text.Length == 0)
            {
                onValueChanged(null);
                return;
            }
            if (long.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            {
                onValueChanged(parsed);
                return;
            }
            SetStatus("Enter a smaller whole number.", true);
        };
        return MakePlaceholderTextBox(box, placeholder, placeholderLeftMargin);
    }

    private static bool IsRuleCustomized(FileRule rule) =>
        rule.CollisionBehavior != CollisionBehavior.Skip ||
        !string.IsNullOrWhiteSpace(rule.NameContains) ||
        rule.LargerThanMb.HasValue ||
        rule.SmallerThanMb.HasValue ||
        rule.OlderThanDays.HasValue ||
        rule.DateSubfolders != DateSubfolderMode.None ||
        rule.CopyInsteadOfMove ||
        !rule.IsEnabled;

    private static Grid MakeRuleGrid() => new()
    {
        Height = 32,
        Margin = new Thickness(0, 0, 0, 6),
        VerticalAlignment = VerticalAlignment.Center
    };

    private static void AddRuleColumnDefinitions(Grid grid)
    {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
    }

    private void ReplaceShellContent(UIElement content)
    {
        if (_pageContent is null)
            return;
        _pageContent.Content = content;
    }

    private async Task ToggleWatchingAsync(Button button)
    {
        if (_watcher.IsWatching)
        {
            _existingSweepCancellation?.Cancel();
            _watcher.Stop();
            button.Content = "Start Watching";
            ApplyWatchButtonStyle();
            SetStatus(_existingSweepRunning ? "Stopping existing-file sort…" : "Watching is stopped.");
            return;
        }
        if (_existingSweepRunning)
        {
            SetStatus("The existing-file sort is stopping. Wait before starting again.", true);
            return;
        }

        try
        {
            ValidateRules();
            var startScope = _settings.WatchScope;
            var startWatchFolder = _settings.SortFolder;
            var startFilterMode = _settings.FolderFilterMode;
            var startIgnoredFolders = _settings.IgnoredFolders.ToArray();
            var startOnlyTheseFolders = _settings.OnlyTheseFolders.ToArray();
            var startStrictNewFilesOnly = _settings.StrictNewFilesOnly;
            var startSortExistingFiles = _settings.SortExistingFiles;
            var startRules = _rules.Select(CloneRule).ToArray();
            if (startFilterMode == FolderFilterMode.OnlyThese && startOnlyTheseFolders.Length == 0)
            {
                SetStatus("Add at least one folder", true);
                return;
            }
            _watcher.Configure(
                startStrictNewFilesOnly,
                startFilterMode,
                startIgnoredFolders,
                startOnlyTheseFolders);
            UpdateExcludedDirectories(startRules);

            IReadOnlyList<string> existingFiles = [];
            var scanSkipped = 0;
            var sweepConfirmed = false;
            if (startSortExistingFiles)
            {
                button.Content = "Scanning…";
                button.IsEnabled = false;
                SetStatus("Counting existing files…");
                try
                {
                    var scan = await Task.Run(() =>
                        CollectExistingFiles(
                            startScope,
                            startWatchFolder,
                            startFilterMode,
                            startOnlyTheseFolders,
                            startRules));
                    existingFiles = scan.Files;
                    scanSkipped = scan.Skipped;
                }
                finally
                {
                    button.IsEnabled = true;
                }

                var confirmation = MessageBox.Show(
                    this,
                    $"Sort {existingFiles.Count} existing files?",
                    "Sort existing files",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);
                sweepConfirmed = confirmation == MessageBoxResult.Yes;
            }

            StartConfiguredWatcher(startScope, startWatchFolder, startFilterMode, startOnlyTheseFolders);
            button.Content = "Stop Watching";
            ApplyWatchButtonStyle();
            if (!sweepConfirmed)
            {
                SetStatus(CurrentWatchStatus());
                return;
            }

            var cancellation = new CancellationTokenSource();
            _existingSweepCancellation = cancellation;
            _existingSweepRunning = true;
            if (_undoButton is not null)
                _undoButton.IsEnabled = false;
            if (_clearHistoryButton is not null)
                _clearHistoryButton.IsEnabled = false;
            SetStatus($"Sorting existing files… 0/{existingFiles.Count}");
            _ = RunExistingFileSweepAsync(existingFiles, scanSkipped, Guid.NewGuid(), startRules, cancellation);
        }
        catch (Exception exception)
        {
            button.Content = "Start Watching";
            button.IsEnabled = true;
            ApplyWatchButtonStyle();
            SetStatus(exception.Message, true);
            MessageBox.Show(this, exception.Message, "Could not start watching", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void StartConfiguredWatcher(
        WatchScope scope,
        string watchFolder,
        FolderFilterMode filterMode,
        IReadOnlyList<string> onlyTheseFolders)
    {
        if (scope == WatchScope.Everywhere)
        {
            _watcher.StartEverywhere();
            return;
        }

        if (string.IsNullOrWhiteSpace(watchFolder) || !Directory.Exists(watchFolder))
            throw new DirectoryNotFoundException("Choose an existing watch folder before starting.");

        var additionalFolders = filterMode == FolderFilterMode.OnlyThese
            ? onlyTheseFolders
                .Where(Directory.Exists)
                .Where(folder => !IsPathWithin(folder, watchFolder))
            : [];
        _watcher.StartSomewhere(watchFolder, additionalFolders);
    }

    private (IReadOnlyList<string> Files, int Skipped) CollectExistingFiles(
        WatchScope scope,
        string watchFolder,
        FolderFilterMode filterMode,
        IReadOnlyList<string> onlyTheseFolders,
        IReadOnlyList<FileRule> rules)
    {
        var roots = filterMode == FolderFilterMode.OnlyThese
            ? onlyTheseFolders.Where(Directory.Exists)
            : scope == WatchScope.SortSomewhere
                ? Directory.Exists(watchFolder) ? [watchFolder] : []
                : DriveInfo.GetDrives()
                    .Where(drive => drive.IsReady &&
                                    drive.DriveType is DriveType.Fixed or DriveType.Removable)
                    .Select(drive => drive.RootDirectory.FullName)
                    .ToArray();

        var files = new List<string>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var pendingDirectories = new Stack<string>();
            pendingDirectories.Push(root);
            while (pendingDirectories.Count > 0)
            {
                var directory = pendingDirectories.Pop();
                FileAttributes directoryAttributes;
                try
                {
                    directoryAttributes = File.GetAttributes(directory);
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    skipped++;
                    continue;
                }

                if ((directoryAttributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0 ||
                    _organizer.ShouldIgnore(directory) ||
                    _watcher.IsExcludedFromProcessing(directory) ||
                    !_watcher.PassesFolderFilter(directory))
                    continue;

                try
                {
                    foreach (var path in Directory.EnumerateFiles(directory))
                    {
                        try
                        {
                            if (_organizer.ShouldIgnore(path) ||
                                _watcher.IsExcludedFromProcessing(path) ||
                                !_watcher.PassesFolderFilter(path) ||
                                FindRuleForPath(path, rules) is null)
                                continue;
                            if (unique.Add(Path.GetFullPath(path)))
                                files.Add(path);
                        }
                        catch (Exception exception) when (
                            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                        {
                            skipped++;
                        }
                    }
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    skipped++;
                }

                try
                {
                    foreach (var child in Directory.EnumerateDirectories(directory))
                        pendingDirectories.Push(child);
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    skipped++;
                }
            }
        }
        return (files, skipped);
    }

    private async Task RunExistingFileSweepAsync(
        IReadOnlyList<string> files,
        int skippedDuringScan,
        Guid batchId,
        IReadOnlyList<FileRule> rules,
        CancellationTokenSource cancellation)
    {
        var moved = 0;
        var skipped = skippedDuringScan;
        var processed = 0;
        var wasCancelled = false;
        string? failure = null;
        try
        {
            await Task.Run(async () =>
            {
                foreach (var path in files)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        wasCancelled = true;
                        break;
                    }
                    try
                    {
                        if (_organizer.ShouldIgnore(path) ||
                            _watcher.IsExcludedFromProcessing(path) ||
                            !_watcher.PassesFolderFilter(path) ||
                            FindRuleForPath(path, rules) is not { } rule)
                        {
                            skipped++;
                        }
                        else
                        {
                            var result = await _organizer.MoveAsync(
                                path,
                                rule,
                                cancellation.Token,
                                batchId);
                            if (result.Skipped)
                                skipped++;
                            else
                                moved++;
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        skipped++;
                    }
                    catch (OperationCanceledException)
                    {
                        wasCancelled = true;
                        break;
                    }
                    processed++;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (_watcher.IsWatching)
                            SetStatus($"Sorting existing files… {processed}/{files.Count}");
                    });
                }
                if (cancellation.IsCancellationRequested)
                    wasCancelled = true;
            });
        }
        catch (Exception exception)
        {
            failure = exception.Message;
        }
        finally
        {
            await Dispatcher.InvokeAsync(() =>
            {
                _settings.SortExistingFiles = false;
                if (_sortExistingToggle is not null)
                    _sortExistingToggle.IsChecked = false;
                var settingsSaved = SaveSettings();
                _existingSweepRunning = false;
                _existingSweepCancellation = null;
                if (_undoButton is not null)
                    _undoButton.IsEnabled = true;
                RefreshHistory();
                var skippedText = skipped == 0 ? string.Empty : $" {skipped} skipped.";
                var status = wasCancelled
                    ? $"Sorted {moved} files. Watching stopped.{skippedText}"
                    : $"Sorted {moved} files. Watching.{skippedText}";
                if (failure is not null)
                    SetStatus($"Existing-file sort stopped: {failure}", true);
                else if (!settingsSaved)
                    SetStatus("Could not save the existing-file sorting setting.", true);
                else
                    SetStatus(status, skipped > 0);
            });
            cancellation.Dispose();
        }
    }

    private static bool IsPathWithin(string path, string folder)
    {
        var fullPath = Path.GetFullPath(path);
        var fullFolder = Path.GetFullPath(folder);
        if (string.Equals(fullPath, fullFolder, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(
                Path.TrimEndingDirectorySeparator(fullFolder),
                Path.GetPathRoot(fullFolder),
                StringComparison.OrdinalIgnoreCase))
            return fullPath.StartsWith(fullFolder, StringComparison.OrdinalIgnoreCase);
        fullPath = Path.TrimEndingDirectorySeparator(fullPath);
        fullFolder = Path.TrimEndingDirectorySeparator(fullFolder);
        return fullPath.StartsWith(fullFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static FileRule? FindRuleForPath(string path, IReadOnlyList<FileRule> rules)
    {
        return rules.FirstOrDefault(rule => FileRuleMatcher.RuleMatches(rule, path));
    }

    private static FileRule CloneRule(FileRule rule) => new()
    {
        Id = rule.Id,
        Extension = rule.Extension,
        DestinationFolder = rule.DestinationFolder,
        CollisionBehavior = rule.CollisionBehavior,
        NameContains = rule.NameContains,
        LargerThanMb = rule.LargerThanMb,
        SmallerThanMb = rule.SmallerThanMb,
        OlderThanDays = rule.OlderThanDays,
        DateSubfolders = rule.DateSubfolders,
        CopyInsteadOfMove = rule.CopyInsteadOfMove,
        IsEnabled = rule.IsEnabled
    };

    private async Task UndoLastAsync(Button button)
    {
        if (_busy)
            return;
        if (_existingSweepRunning)
        {
            SetStatus("Wait for the existing-file sort to finish before undoing.", true);
            return;
        }
        _busy = true;
        button.IsEnabled = false;
        try
        {
            var undoneAction = await _organizer.UndoLastAsync();
            SetStatus(undoneAction is null
                ? "There is no completed move to undo."
                : $"Undid {Path.GetFileName(undoneAction.SourcePath)}.");
            RefreshHistory();
        }
        catch (Exception exception)
        {
            SetStatus(exception.Message, true);
            MessageBox.Show(this, exception.Message, "Undo could not be completed", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshHistory();
        }
        finally
        {
            _busy = false;
            button.IsEnabled = true;
        }
    }

    private void ValidateRules()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in _rules)
        {
            if (!rule.IsEnabled)
                continue;
            var extension = FileOrganizer.NormalizeExtension(rule.Extension);
            if (extension.Length < 2 || extension.Any(char.IsWhiteSpace) ||
                extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidOperationException($"Enter a valid extension, such as .pdf: '{rule.Extension}'");
            var filterKey = string.Join(
                "\u001f",
                extension,
                rule.NameContains?.Trim() ?? string.Empty,
                rule.LargerThanMb?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                rule.SmallerThanMb?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                rule.OlderThanDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
            if (!seen.Add(filterKey))
                throw new InvalidOperationException($"A rule with the same matching filters already exists for {extension}.");
            if (!Directory.Exists(rule.DestinationFolder))
                throw new DirectoryNotFoundException($"Choose an existing destination folder for {extension}.");
        }
    }

    private void SaveRules()
    {
        try
        {
            _store.SaveRules(_rules);
            UpdateExcludedDirectories();
            SetStatus("Rules saved.");
        }
        catch (Exception exception)
        {
            SetStatus($"Could not save rules: {exception.Message}", true);
        }
    }

    private bool SaveSettings()
    {
        try
        {
            _store.SaveSettings(_settings);
            SetStatus("Settings saved.");
            return true;
        }
        catch (Exception exception)
        {
            SetStatus($"Could not save settings: {exception.Message}", true);
            return false;
        }
    }

    private void SetWatchScope(WatchScope scope)
    {
        if (_settings.WatchScope == scope)
            return;
        _settings.WatchScope = scope;
        if (_watcher.IsWatching)
            StopWatcherForConfigurationChange();
        SaveSettings();
    }

    private void StopWatcherForConfigurationChange()
    {
        _watcher.Stop();
        if (_watchButton is not null)
            _watchButton.Content = "Start Watching";
        SetStatus("Watch settings changed. Press Start Watching to apply them.");
    }

    private void UpdateExcludedDirectories(IEnumerable<FileRule>? rules = null)
    {
        var excluded = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        }.Where(path => !string.IsNullOrWhiteSpace(path))
            .Concat((rules ?? _rules).Select(rule => rule.DestinationFolder))
            .ToArray();
        _watcher.SetExcludedDirectories(excluded);
    }

    private string CurrentWatchStatus()
    {
        if (!_watcher.IsWatching)
            return "Watching is stopped.";
        return _settings.WatchScope == WatchScope.Everywhere
            ? "Watching for new files on connected local drives."
            : $"Watching for new files in {_settings.SortFolder}";
    }

    private void UpdateStartupSetting(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupRunKey, writable: true)
                ?? throw new InvalidOperationException("Windows did not allow access to the current-user startup settings.");
            if (enabled)
            {
                var executablePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Could not determine the application executable path.");
                key.SetValue("ComputerMom", $"\"{executablePath}\"");
            }
            else
            {
                key.DeleteValue("ComputerMom", throwOnMissingValue: false);
            }
            _settings.LaunchOnStartup = enabled;
            SaveSettings();
        }
        catch (Exception exception)
        {
            SetStatus($"Could not update Windows Startup: {exception.Message}", true);
            MessageBox.Show(this, exception.Message, "Startup setting could not be changed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshHistory()
    {
        if (_historyPanel is null)
            return;
        _historyPanel.Children.Clear();
        var allHistory = _store.GetHistory().Reverse().ToList();
        if (_undoButton is not null)
            _undoButton.IsEnabled = !_existingSweepRunning && _store.GetLastUndoableOperation().Count > 0;
        UpdateStats(allHistory);
        if (_clearHistoryButton is not null)
            _clearHistoryButton.IsEnabled = allHistory.Count > 0 && !_existingSweepRunning;
        if (allHistory.Count == 0)
        {
            _showAllHistory = false;
            _historyPanel.Children.Add(new TextBlock
            {
                Text = "No file activity yet.",
                Style = ThemeStyle("Hint"),
                Margin = new Thickness(0, 8, 0, 8)
            });
            return;
        }
        var history = _showAllHistory ? allHistory : allHistory.Take(5).ToList();
        foreach (var action in history)
        {
            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition());
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var statusForeground = action.Status switch
            {
                "Completed" => ThemeBrush("GreenText"),
                "Failed" => ThemeBrush("RedText"),
                _ => ThemeBrush("Muted")
            };
            var statusBackground = action.Status switch
            {
                "Completed" => ThemeBrush("GreenSoft"),
                "Failed" => ThemeBrush("RedSoft"),
                _ => ThemeBrush("SurfaceRaised")
            };
            var status = new Border
            {
                Background = statusBackground,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = action.Status,
                    Foreground = statusForeground,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold
                }
            };
            rowGrid.Children.Add(status);

            var description = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            description.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(action.SourcePath),
                Foreground = ThemeBrush("Text"),
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            description.Children.Add(new TextBlock
            {
                Text = action.DestinationPath,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeBrush("Muted"),
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(description, 1);
            rowGrid.Children.Add(description);

            var time = new TextBlock
            {
                Text = action.CreatedAt.ToLocalTime().ToString("g"),
                Foreground = ThemeBrush("Muted"),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            Grid.SetColumn(time, 2);
            rowGrid.Children.Add(time);

            var row = new Border
            {
                Style = ThemeStyle("RowHover"),
                Padding = new Thickness(8, 7, 8, 7),
                ToolTip = $"{action.SourcePath}{Environment.NewLine}→ {action.DestinationPath}",
                Child = rowGrid
            };
            _historyPanel.Children.Add(row);
            if (!string.IsNullOrWhiteSpace(action.Error))
                _historyPanel.Children.Add(new TextBlock
                {
                    Text = action.Error,
                    Foreground = ThemeBrush("RedText"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(100, 0, 0, 6)
                });
        }
        if (allHistory.Count > 5)
        {
            var showMoreButton = new Button
            {
                Style = (Style)Application.Current.FindResource("HistoryLinkButton"),
                Content = new TextBlock
                {
                    Text = _showAllHistory ? "Show less" : $"Show more ({allHistory.Count - 5})",
                    TextDecorations = TextDecorations.Underline
                },
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(8, 5, 0, 0)
            };
            showMoreButton.Click += (_, _) =>
            {
                _showAllHistory = !_showAllHistory;
                RefreshHistory();
            };
            _historyPanel.Children.Add(showMoreButton);
        }
    }

    private void ClearHistory()
    {
        if (_existingSweepRunning)
            return;
        if (MessageBox.Show(
                this,
                "Clear all activity and undo records? Files and overwrite backups will not be changed.",
                "Clear history",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            _store.ClearHistory();
            _showAllHistory = false;
            RefreshHistory();
            SetStatus("History cleared.");
        }
        catch (Exception exception)
        {
            SetStatus($"Could not clear history: {exception.Message}", true);
            MessageBox.Show(this, exception.Message, "History could not be cleared", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ReportWatcherError(string message)
    {
        Dispatcher.InvokeAsync(() =>
        {
            SetStatus(message, true);
            RefreshHistory();
            MessageBox.Show(this, message, "File organization error", MessageBoxButton.OK, MessageBoxImage.Warning);
        });
    }

    private void ReportWatcherChange()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!_existingSweepRunning)
                SetStatus("File activity updated.");
            RefreshHistory();
        });
    }

    private void SetStatus(string message, bool isError = false)
    {
        if (_statusText is null)
            return;
        _statusText.Text = message;
        _statusText.Foreground = isError ? ThemeBrush("RedHover") : ThemeBrush("Muted");
        UpdateWatchChrome();
    }

    private string? BrowseForFolder(string initialDirectory, string title)
    {
        var fallbackDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dialog = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = Directory.Exists(initialDirectory)
                ? Path.GetFullPath(initialDirectory)
                : fallbackDirectory,
            Multiselect = false
        };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private static TextBlock Paragraph(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = ThemeBrush("Muted"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 6, 0, 0)
    };

    private static Button MakeButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(10, 0, 10, 0)
        };
        if (primary)
            button.Style = (Style)Application.Current.FindResource("PrimaryButton");
        return button;
    }

    private static TextBox MakeTextBox(string text) => new()
    {
        Text = text,
        Height = 32,
        Padding = new Thickness(8, 0, 8, 0),
        VerticalContentAlignment = VerticalAlignment.Center
    };

    private UIElement MakeExtensionInput(string text, Action<string> onTextChanged)
    {
        var box = MakeTextBox(text);
        box.Padding = new Thickness(8, 0, 8, 0);
        box.TextAlignment = TextAlignment.Left;
        var placeholder = new TextBlock
        {
            Text = "File type",
            Foreground = ThemeBrush("Muted"),
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        placeholder.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) =>
            placeholder.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;

        var container = new Grid();
        container.Children.Add(box);
        container.Children.Add(placeholder);

        var suggestions = new ListBox
        {
            Style = ThemeStyle("ExtensionSuggestionList"),
            IsTabStop = false
        };
        var popup = new Popup
        {
            PlacementTarget = container,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = new Border
            {
                Style = ThemeStyle("ExtensionSuggestionPopup"),
                Child = suggestions
            }
        };
        container.Children.Add(popup);
        container.SizeChanged += (_, _) =>
        {
            if (popup.Child is FrameworkElement popupContent)
                popupContent.Width = container.ActualWidth;
        };

        var allExtensions = GetExtensionSuggestions();
        var updatingSuggestion = false;
        void CommitSuggestion(string extension)
        {
            updatingSuggestion = true;
            box.Text = extension;
            box.CaretIndex = box.Text.Length;
            updatingSuggestion = false;
            popup.IsOpen = false;
        }

        box.TextChanged += (_, _) =>
        {
            placeholder.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
            onTextChanged(box.Text);
            if (updatingSuggestion)
                return;

            var prefix = box.Text.Trim();
            if (prefix.Length > 0 && prefix[0] != '.')
                prefix = "." + prefix;
            var matches = prefix.Length == 0
                ? Array.Empty<string>()
                : allExtensions
                    .Where(extension => extension.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .ToArray();

            suggestions.Items.Clear();
            foreach (var extension in matches)
            {
                var item = new ListBoxItem
                {
                    Content = extension,
                    Style = ThemeStyle("ExtensionSuggestionItem"),
                    IsTabStop = false
                };
                item.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    CommitSuggestion(extension);
                    e.Handled = true;
                };
                suggestions.Items.Add(item);
            }

            suggestions.SelectedIndex = matches.Length > 0 ? 0 : -1;
            popup.IsOpen = matches.Length > 0;
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (!popup.IsOpen || suggestions.Items.Count == 0)
            {
                if (e.Key == Key.Escape)
                    popup.IsOpen = false;
                return;
            }

            if (e.Key == Key.Down)
            {
                suggestions.SelectedIndex = Math.Min(suggestions.SelectedIndex + 1, suggestions.Items.Count - 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                suggestions.SelectedIndex = Math.Max(suggestions.SelectedIndex - 1, 0);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && suggestions.SelectedItem is ListBoxItem selected)
            {
                CommitSuggestion(selected.Content?.ToString() ?? box.Text);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                popup.IsOpen = false;
                e.Handled = true;
            }
        };
        return container;
    }

    private string[] GetExtensionSuggestions()
    {
        var extensions = new HashSet<string>(KnownFileExtensions.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var rule in _rules)
        {
            var extension = FileOrganizer.NormalizeExtension(rule.Extension);
            if (extension.Length > 1)
                extensions.Add(extension);
        }

        var usageCounts = _store.GetHistory()
            .Where(action => action.Status == "Completed")
            .Select(action => FileOrganizer.NormalizeExtension(Path.GetExtension(action.SourcePath)))
            .Where(extension => extension.Length > 1)
            .GroupBy(extension => extension, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var commonRanks = CommonSortableExtensions
            .Select((extension, index) => (extension, index))
            .ToDictionary(item => item.extension, item => item.index, StringComparer.OrdinalIgnoreCase);

        return extensions
            .OrderByDescending(extension => usageCounts.TryGetValue(extension, out var count) ? count : 0)
            .ThenBy(extension => commonRanks.TryGetValue(extension, out var rank) ? rank : int.MaxValue)
            .ThenBy(extension => extension, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] CreateKnownFileExtensions()
    {
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".7z", ".aac", ".accdb", ".ai", ".apk", ".appx", ".arj", ".as", ".asm", ".aspx",
            ".avi", ".avif", ".bak", ".bash", ".bat", ".bin", ".blend", ".bmp", ".bz2", ".c",
            ".cab", ".cer", ".cfg", ".class", ".cmd", ".conf", ".cpp", ".cs", ".css", ".csv",
            ".cue", ".dart", ".dat", ".db", ".deb", ".dll", ".dmg", ".doc", ".docm", ".docx",
            ".dot", ".eml", ".eps", ".epub", ".exe", ".flac", ".flv", ".gadget", ".gif", ".go",
            ".gz", ".h", ".heic", ".heif", ".hpp", ".htm", ".html", ".ics", ".ico", ".img",
            ".ini", ".iso", ".jar", ".java", ".jfif", ".jpeg", ".jpg", ".js", ".json", ".jsx",
            ".key", ".kt", ".log", ".m4a", ".m4v", ".md", ".mid", ".midi", ".mkv", ".mov",
            ".mp3", ".mp4", ".mpeg", ".mpg", ".msi", ".odp", ".ods", ".odt", ".ogg", ".ogv",
            ".otf", ".pages", ".patch", ".pdf", ".php", ".pkg", ".plist", ".png", ".potx",
            ".pps", ".ppsx", ".ppt", ".pptm", ".pptx", ".ps", ".ps1", ".psd", ".py", ".pyc",
            ".p12", ".p7b", ".p7c", ".p7s", ".pas", ".pascal", ".patch", ".pdb", ".pem",
            ".pfx", ".phar", ".phtml", ".pid", ".pkl", ".pl", ".plist", ".pm", ".prisma",
            ".properties", ".proto", ".prproj", ".prn", ".pub", ".rb", ".rar", ".raw", ".reg",
            ".rmd", ".rpm", ".rs", ".rtf", ".sass", ".scss",
            ".sh", ".sln", ".sql", ".sqlite", ".sqlite3", ".svg", ".swift", ".sys", ".tar",
            ".tex", ".tif", ".tiff", ".toml", ".ts", ".tsx", ".ttf", ".txt", ".vb", ".vbs",
            ".vhd", ".vhdx", ".wav", ".webm", ".webp", ".wma", ".wmv", ".woff", ".woff2",
            ".xhtml", ".xls", ".xlsb", ".xlsm", ".xlsx", ".xml", ".xpi", ".yaml", ".yml",
            ".z", ".zip", ".zst"
        };

        foreach (var extension in Registry.ClassesRoot.GetSubKeyNames()
                     .Where(name => name.Length > 1 && name[0] == '.' &&
                                    !name.Contains('\\') && !name.Contains('/')))
            extensions.Add(extension);

        return extensions.OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static UIElement MakePlaceholderTextBox(
        TextBox box,
        string placeholderText,
        double placeholderLeftMargin = 8)
    {
        var placeholder = new TextBlock
        {
            Text = placeholderText,
            Foreground = ThemeBrush("Muted"),
            Margin = new Thickness(placeholderLeftMargin, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        placeholder.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) =>
            placeholder.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
        var container = new Grid();
        container.Children.Add(box);
        container.Children.Add(placeholder);
        return container;
    }

    private void ApplyWatchButtonStyle()
    {
        if (_watchButton is null)
            return;
        _watchButton.Style = (Style)Application.Current.FindResource(
            _watcher.IsWatching ? "DangerButton" : "PrimaryButton");
        UpdateWatchChrome();
    }

    private static SolidColorBrush ThemeBrush(string key) =>
        (SolidColorBrush)Application.Current.FindResource(key);
}
