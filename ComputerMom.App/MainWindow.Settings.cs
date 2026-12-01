using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ComputerMom.Core;

namespace ComputerMom.App;

public partial class MainWindow
{
    private StackPanel? _ignoredFoldersPanel;
    private StackPanel? _onlyTheseFoldersPanel;

    private void ShowSettings()
    {
        SetPage("Settings", "Choose what Computer Mom watches and which files it leaves alone.");
        ClearHeaderActions();
        _settings.FolderFilterFolders ??= [];

        var page = new StackPanel();
        page.Children.Add(BuildWatchSettingsCard());
        page.Children.Add(BuildStartupSettingsCard());
        page.Children.Add(BuildNewFilesSettingsCard());
        page.Children.Add(BuildFolderFilterSettingsCard());
        SetPageContent(page);
    }

    private Border SettingsCard(StackPanel page, string title, string description)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Style = ThemeStyle("CardTitle"), Text = title });
        content.Children.Add(new TextBlock
        {
            Style = ThemeStyle("Hint"),
            Text = description,
            Margin = new Thickness(0, 4, 0, 14)
        });
        var card = new Border
        {
            Style = ThemeStyle("Card"),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 12),
            MaxWidth = 660,
            Child = content
        };
        page.Children.Add(card);
        return card;
    }

    private UIElement BuildWatchSettingsCard()
    {
        var content = new StackPanel();
        var scopeCard = SettingsCard(content, "Where to watch", "Choose where Computer Mom looks for new files.");
        var cardBody = (StackPanel)scopeCard.Child;
        var scopeRow = new Grid();
        scopeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        scopeRow.ColumnDefinitions.Add(new ColumnDefinition());
        scopeRow.Children.Add(FieldLabel("Scope"));
        var watchScope = new ComboBox
        {
            SelectedValuePath = "Tag",
            Width = 236,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        watchScope.Items.Add(new ComboBoxItem { Content = "Everywhere", Tag = WatchScope.Everywhere });
        watchScope.Items.Add(new ComboBoxItem { Content = "Sort somewhere", Tag = WatchScope.SortSomewhere });
        watchScope.SelectedValue = _settings.WatchScope;
        Grid.SetColumn(watchScope, 1);
        scopeRow.Children.Add(watchScope);

        var folderRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition());
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        folderRow.Children.Add(FieldLabel("Folder"));
        var watchFolderPath = MakeTextBox(_settings.SortFolder);
        watchFolderPath.IsReadOnly = true;
        watchFolderPath.ToolTip = "The folder that is watched";
        Grid.SetColumn(watchFolderPath, 1);
        folderRow.Children.Add(watchFolderPath);
        var browseButton = new Button
        {
            Content = "Browse…",
            Style = ThemeStyle("GhostButton"),
            Margin = new Thickness(8, 0, 0, 0)
        };
        Grid.SetColumn(browseButton, 2);
        folderRow.Children.Add(browseButton);
        var hint = new TextBlock
        {
            Style = ThemeStyle("Hint"),
            Margin = new Thickness(96, 10, 0, 0)
        };

        void UpdateControls()
        {
            var useSelectedFolder = _settings.WatchScope == WatchScope.SortSomewhere;
            watchFolderPath.IsEnabled = useSelectedFolder;
            browseButton.IsEnabled = useSelectedFolder;
            watchFolderPath.Text = _settings.SortFolder;
            hint.Text = useSelectedFolder
                ? "New files in this folder and its subfolders are sorted."
                : "Connected local fixed and removable drives are watched.";
        }

        watchScope.SelectionChanged += (_, _) =>
        {
            if (watchScope.SelectedValue is not WatchScope scope)
                return;
            _settings.WatchScope = scope;
            UpdateControls();
            SaveSettings();
            UpdateWatchChrome();
        };
        browseButton.Click += (_, _) =>
        {
            var selected = BrowseForFolder(_settings.SortFolder, "Choose the watch folder");
            if (selected is null)
                return;
            _settings.SortFolder = selected;
            UpdateControls();
            SaveSettings();
            UpdateWatchChrome();
        };
        cardBody.Children.Add(scopeRow);
        cardBody.Children.Add(folderRow);
        cardBody.Children.Add(hint);
        UpdateControls();
        return content;
    }

    private UIElement BuildStartupSettingsCard()
    {
        var content = new StackPanel();
        var card = SettingsCard(content, "Startup", "Opening the app does not start watching.");
        var toggle = new CheckBox
        {
            Content = "Open Computer Mom when I sign in",
            Style = ThemeStyle("ToggleSwitch"),
            IsChecked = _settings.LaunchOnStartup
        };
        toggle.Checked += (_, _) => UpdateStartupSetting(true);
        toggle.Unchecked += (_, _) => UpdateStartupSetting(false);
        ((StackPanel)card.Child).Children.Add(toggle);
        return content;
    }

    private UIElement BuildNewFilesSettingsCard()
    {
        var content = new StackPanel();
        var card = SettingsCard(
            content,
            "New files only",
            "Ignores files that were restored, renamed, deleted or undone, so only fresh downloads get moved.");
        var toggle = new CheckBox
        {
            Content = "Only move brand-new files",
            Style = ThemeStyle("ToggleSwitch"),
            IsChecked = _settings.StrictNewFilesOnly
        };
        toggle.Checked += (_, _) =>
        {
            _settings.StrictNewFilesOnly = true;
            SaveSettings();
        };
        toggle.Unchecked += (_, _) =>
        {
            _settings.StrictNewFilesOnly = false;
            SaveSettings();
        };
        ((StackPanel)card.Child).Children.Add(toggle);
        return content;
    }

    private UIElement BuildFolderFilterSettingsCard()
    {
        var content = new StackPanel();
        var card = SettingsCard(content, "Folder filter", "Choose folders or entire drives to ignore or include.");
        var cardBody = (StackPanel)card.Child;
        var mode = new ComboBox
        {
            SelectedValuePath = "Tag",
            Margin = new Thickness(0, 0, 0, 8)
        };
        mode.Items.Add(new ComboBoxItem { Content = "Off", Tag = FolderFilterMode.Off });
        mode.Items.Add(new ComboBoxItem { Content = "Ignore selected locations", Tag = FolderFilterMode.Ignore });
        mode.Items.Add(new ComboBoxItem { Content = "Only selected locations", Tag = FolderFilterMode.OnlyThese });
        mode.SelectedValue = _settings.FolderFilterMode;
        var hint = new TextBlock { Style = ThemeStyle("Hint"), Margin = new Thickness(0, 0, 0, 10) };
        void UpdateHint()
        {
            hint.Text = _settings.FolderFilterMode switch
            {
                FolderFilterMode.Ignore => "Files inside ignored folders or drives are never moved.",
                FolderFilterMode.OnlyThese => "Only files inside selected folders or drives are moved.",
                _ => "All folders are watched."
            };
        }
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedValue is not FolderFilterMode filterMode)
                return;
            _settings.FolderFilterMode = filterMode;
            UpdateHint();
            SaveSettings();
        };
        UpdateHint();

        var ignoredFoldersPanel = new StackPanel();
        _ignoredFoldersPanel = ignoredFoldersPanel;
        var onlyTheseFoldersPanel = new StackPanel();
        _onlyTheseFoldersPanel = onlyTheseFoldersPanel;
        cardBody.Children.Add(mode);
        cardBody.Children.Add(hint);
        cardBody.Children.Add(BuildLocationFilterSection(
            "Ignore locations",
            "Never move files from these folders or drives.",
            _settings.IgnoredFolders,
            ignoredFoldersPanel));
        cardBody.Children.Add(BuildLocationFilterSection(
            "Only these locations",
            "Move files only from these folders or drives.",
            _settings.OnlyTheseFolders,
            onlyTheseFoldersPanel));
        RefreshFilterLocations(ignoredFoldersPanel, _settings.IgnoredFolders);
        RefreshFilterLocations(onlyTheseFoldersPanel, _settings.OnlyTheseFolders);
        return content;
    }

    private UIElement BuildLocationFilterSection(
        string title,
        string description,
        List<string> locations,
        StackPanel locationsPanel)
    {
        var section = new StackPanel { Margin = new Thickness(0, 5, 0, 8) };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        });
        titleStack.Children.Add(new TextBlock
        {
            Style = ThemeStyle("Hint"),
            Text = description,
            Margin = new Thickness(0, 2, 0, 7)
        });
        header.Children.Add(titleStack);

        var addButton = BuildAddLocationButton(locations, locationsPanel);
        Grid.SetColumn(addButton, 1);
        header.Children.Add(addButton);
        section.Children.Add(header);

        var folderList = new Border
        {
            Background = ThemeBrush("Input"),
            BorderBrush = ThemeBrush("Border"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6),
            MaxHeight = 116,
            AllowDrop = true,
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = locationsPanel
            }
        };
        folderList.PreviewDragOver += (_, e) =>
        {
            e.Effects = GetDroppedFolders(e.Data).Any() ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        folderList.Drop += (_, e) =>
        {
            AddFilterLocations(locations, locationsPanel, GetDroppedFolders(e.Data));
            e.Handled = true;
        };
        section.Children.Add(folderList);
        return section;
    }

    private Button BuildAddLocationButton(List<string> locations, StackPanel locationsPanel)
    {
        var addButton = new Button
        {
            Content = "+",
            Style = ThemeStyle("IconButton"),
            ToolTip = "Add a folder or whole drive",
            Margin = new Thickness(8, 0, 0, 0)
        };
        var menu = new ContextMenu();
        var browseItem = new MenuItem { Header = "Choose a folder…" };
        browseItem.Click += (_, _) =>
        {
            var folder = BrowseForFolder(string.Empty, "Select a folder to filter");
            if (folder is not null)
                AddFilterLocations(locations, locationsPanel, [folder]);
        };
        menu.Items.Add(browseItem);

        var driveMenu = new MenuItem { Header = "Choose a whole drive" };
        foreach (var drive in GetReadyLocalDrives())
        {
            var drivePath = drive.RootDirectory.FullName;
            var driveItem = new MenuItem { Header = drivePath };
            driveItem.Click += (_, _) => AddFilterLocations(locations, locationsPanel, [drivePath]);
            driveMenu.Items.Add(driveItem);
        }
        if (driveMenu.Items.Count == 0)
        {
            driveMenu.IsEnabled = false;
            driveMenu.ToolTip = "No ready local drives were found.";
        }
        menu.Items.Add(driveMenu);
        addButton.ContextMenu = menu;
        addButton.Click += (_, _) =>
        {
            menu.PlacementTarget = addButton;
            menu.IsOpen = true;
        };
        return addButton;
    }

    private static IReadOnlyList<DriveInfo> GetReadyLocalDrives()
    {
        return DriveInfo.GetDrives()
            .Where(drive =>
                (drive.DriveType is DriveType.Fixed or DriveType.Removable) &&
                Directory.Exists(drive.RootDirectory.FullName))
            .ToArray();
    }

    private void RefreshFilterLocations(StackPanel panel, List<string> locations)
    {
        panel.Children.Clear();
        if (locations.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "No locations added. Use + or drop folders here.",
                Style = ThemeStyle("Hint"),
                Margin = new Thickness(4)
            });
            return;
        }
        foreach (var location in locations.ToArray())
        {
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = location,
                ToolTip = location,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 8, 0)
            });
            var removeButton = new Button
            {
                Content = "×",
                Style = ThemeStyle("IconDangerButton"),
                ToolTip = "Remove location"
            };
            removeButton.Click += (_, _) =>
            {
                locations.Remove(location);
                SaveSettings();
                RefreshFilterLocations(panel, locations);
            };
            Grid.SetColumn(removeButton, 1);
            row.Children.Add(removeButton);
            panel.Children.Add(row);
        }
    }

    private void AddFilterLocations(
        List<string> locations,
        StackPanel panel,
        IEnumerable<string> selectedLocations)
    {
        foreach (var location in selectedLocations.Where(Directory.Exists))
        {
            var fullPath = Path.GetFullPath(location);
            if (!locations.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                locations.Add(fullPath);
        }
        SaveSettings();
        RefreshFilterLocations(panel, locations);
    }

    private static TextBlock FieldLabel(string text) => new()
    {
        Text = text,
        Style = ThemeStyle("FieldLabel")
    };
}
