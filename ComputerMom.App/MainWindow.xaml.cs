using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using ComputerMom.Core;
using Microsoft.Win32;

namespace ComputerMom.App;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private sealed record FolderEntry(string Name, string Path, bool IsDirectory);

    private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly LocalStateStore _store;
    private readonly FileOrganizer _organizer;
    private readonly FolderWatcher _watcher;
    private readonly List<FileRule> _rules;
    private AppSettings _settings;
    private TextBlock? _statusText;
    private StackPanel? _historyPanel;
    private ContentControl? _pageContent;
    private Button? _watchButton;
    private bool _busy;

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
        BuildShell();
        ShowDashboard();
        Closing += (_, _) => _watcher.Dispose();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var darkMode = 1;
        DwmSetWindowAttribute(hwnd, 20, ref darkMode, sizeof(int));
    }

    private void BuildShell()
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
        dashboardButton.Click += (_, _) => ShowDashboard();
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

    private void ShowDashboard()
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
        watchButton.Click += (_, _) => ToggleWatching(watchButton);
        var undoButton = MakeButton("Undo Last Action", false);
        undoButton.Margin = new Thickness(6, 0, 0, 0);
        undoButton.Click += async (_, _) => await UndoLastAsync(undoButton);
        actionBar.Children.Add(watchButton);
        actionBar.Children.Add(undoButton);
        body.Children.Add(actionBar);

        body.Children.Add(BuildRuleHeaders());
        var rows = new StackPanel();
        foreach (var rule in _rules)
            rows.Children.Add(BuildRuleRow(rule, rows));
        body.Children.Add(rows);

        var addButton = MakeButton("+  Add rule", false);
        addButton.HorizontalAlignment = HorizontalAlignment.Left;
        addButton.Margin = new Thickness(0, 6, 0, 0);
        addButton.Click += (_, _) =>
        {
            var rule = new FileRule();
            _rules.Add(rule);
            SaveRules();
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

        body.Children.Add(new TextBlock
        {
            Text = "Recent activity",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 12, 0, 6)
        });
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

    private void ShowSettings()
    {
        if (_shellContent is null)
            return;
        var body = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(new TextBlock
        {
            Text = "Launch on Windows Startup",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 8)
        });
        var startupToggle = new CheckBox
        {
            Content = "Open Computer Mom when I sign in",
            IsChecked = _settings.LaunchOnStartup,
            Margin = new Thickness(0, 0, 0, 0)
        };
        startupToggle.Checked += (_, _) => UpdateStartupSetting(true);
        startupToggle.Unchecked += (_, _) => UpdateStartupSetting(false);
        body.Children.Add(startupToggle);

        ReplaceShellContent(body);
    }

    private UIElement BuildRuleHeaders()
    {
        var grid = MakeRuleGrid();
        AddRuleColumnDefinitions(grid);
        var labels = new[] { "FILE TYPE", "DESTINATION FOLDER", "", "", "" };
        for (var index = 0; index < labels.Length; index++)
        {
            var label = new TextBlock
            {
                Text = labels[index],
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("Muted"),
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
        Grid.SetColumn(destination, 1);
        grid.Children.Add(destination);

        var destinationBrowseButton = MakeButton("Browse…");
        destinationBrowseButton.Margin = new Thickness(6, 0, 6, 0);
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

        var menuButton = MakeButton("⋯");
        menuButton.FontSize = 20;
        menuButton.Padding = new Thickness(8, 0, 8, 0);
        menuButton.ToolTip = "If file exists, do";
        menuButton.ContextMenu = new ContextMenu();
        foreach (var behavior in new[] { CollisionBehavior.Overwrite, CollisionBehavior.Skip })
        {
            var item = new MenuItem
            {
                Header = behavior.ToString(),
                IsCheckable = true,
                IsChecked = rule.CollisionBehavior == behavior
            };
            item.Click += (_, _) =>
            {
                rule.CollisionBehavior = behavior;
                menuButton.ContextMenu!.Items.Cast<MenuItem>().ToList().ForEach(choice => choice.IsChecked = choice == item);
                SaveRules();
            };
            menuButton.ContextMenu.Items.Add(item);
        }
        menuButton.Click += (_, _) =>
        {
            menuButton.ContextMenu!.PlacementTarget = menuButton;
            menuButton.ContextMenu.IsOpen = true;
        };
        Grid.SetColumn(menuButton, 3);
        grid.Children.Add(menuButton);

        var deleteButton = MakeButton("×");
        deleteButton.FontSize = 18;
        deleteButton.ToolTip = "Delete rule";
        deleteButton.Click += (_, _) =>
        {
            _rules.Remove(rule);
            rows.Children.Remove(grid);
            SaveRules();
        };
        Grid.SetColumn(deleteButton, 4);
        grid.Children.Add(deleteButton);
        return grid;
    }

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

    private void ToggleWatching(Button button)
    {
        if (_watcher.IsWatching)
        {
            _watcher.Stop();
            button.Content = "Start Watching";
            ApplyWatchButtonStyle();
            SetStatus("Watching is stopped.");
            return;
        }

        try
        {
            ValidateRules();
            UpdateExcludedDirectories();
            if (_settings.WatchScope == WatchScope.Everywhere)
                _watcher.StartEverywhere();
            else
                _watcher.StartSomewhere(_settings.SortFolder);
            button.Content = "Stop Watching";
            ApplyWatchButtonStyle();
            SetStatus(CurrentWatchStatus());
        }
        catch (Exception exception)
        {
            SetStatus(exception.Message, true);
            MessageBox.Show(this, exception.Message, "Could not start watching", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task UndoLastAsync(Button button)
    {
        if (_busy)
            return;
        _busy = true;
        button.IsEnabled = false;
        try
        {
            var action = await _organizer.UndoLastAsync();
            SetStatus(action is null ? "There is no completed move to undo." : $"Restored {Path.GetFileName(action.SourcePath)}.");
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
            var extension = FileOrganizer.NormalizeExtension(rule.Extension);
            if (extension.Length < 2 || extension.Any(char.IsWhiteSpace) ||
                extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidOperationException($"Enter a valid extension, such as .pdf: '{rule.Extension}'");
            if (!seen.Add(extension))
                throw new InvalidOperationException($"The extension {extension} appears in more than one rule.");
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

    private void SaveSettings()
    {
        try
        {
            _store.SaveSettings(_settings);
            SetStatus("Settings saved.");
        }
        catch (Exception exception)
        {
            SetStatus($"Could not save settings: {exception.Message}", true);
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

    private void UpdateExcludedDirectories()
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
            .Concat(_rules.Select(rule => rule.DestinationFolder))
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
        var history = _store.GetHistory().Reverse().Take(8).ToList();
        if (history.Count == 0)
        {
            _historyPanel.Children.Add(Paragraph("No file activity yet."));
            return;
        }
        foreach (var action in history)
        {
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 3, 0, 3)
            };
            line.Children.Add(new TextBlock
            {
                Text = action.Status,
                Width = 100,
                Foreground = action.Status == "Failed" ? ThemeBrush("RedHover") : ThemeBrush("Muted")
            });
            line.Children.Add(new TextBlock
            {
                Text = $"{Path.GetFileName(action.SourcePath)}  →  {action.DestinationPath}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeBrush("Text")
            });
            _historyPanel.Children.Add(line);
            if (!string.IsNullOrWhiteSpace(action.Error))
                _historyPanel.Children.Add(Paragraph(action.Error));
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
    }

    private string? BrowseForFolder(string initialDirectory, string title)
    {
        var currentDirectory = Directory.Exists(initialDirectory)
            ? Path.GetFullPath(initialDirectory)
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dialog = new Window
        {
            Title = title,
            Owner = this,
            Width = 560,
            Height = 400,
            MinWidth = 440,
            MinHeight = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrush("Bg"),
            Foreground = ThemeBrush("Text"),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 12,
            ResizeMode = ResizeMode.CanResize
        };
        var layout = new DockPanel { Margin = new Thickness(14) };
        var pathText = new TextBox
        {
            IsReadOnly = true,
            Text = currentDirectory,
            Margin = new Thickness(0, 0, 0, 10)
        };
        DockPanel.SetDock(pathText, Dock.Top);
        layout.Children.Add(pathText);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        string? chosenFolder = null;
        var chooseButton = MakeButton("Choose this folder");
        chooseButton.Style = (Style)Application.Current.FindResource("PrimaryButton");
        chooseButton.Click += (_, _) =>
        {
            chosenFolder = currentDirectory;
            dialog.DialogResult = true;
        };
        var cancelButton = MakeButton("Cancel");
        cancelButton.Margin = new Thickness(8, 0, 0, 0);
        cancelButton.Click += (_, _) => dialog.DialogResult = false;
        buttons.Children.Add(chooseButton);
        buttons.Children.Add(cancelButton);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);

        var entries = new ListBox
        {
            Background = ThemeBrush("Surface"),
            BorderBrush = ThemeBrush("Border"),
            Foreground = ThemeBrush("Text")
        };
        var openFolderButton = MakeButton("Open folder");
        openFolderButton.IsEnabled = false;
        openFolderButton.Margin = new Thickness(0, 0, 8, 0);
        openFolderButton.Click += (_, _) => NavigateToSelectedFolder();
        entries.SelectionChanged += (_, _) =>
            openFolderButton.IsEnabled = entries.SelectedItem is ListBoxItem { Tag: FolderEntry { IsDirectory: true } };
        entries.MouseDoubleClick += (_, _) => NavigateToSelectedFolder();
        buttons.Children.Insert(0, openFolderButton);
        layout.Children.Add(entries);
        dialog.Content = layout;

        void NavigateToSelectedFolder()
        {
            if (entries.SelectedItem is ListBoxItem { Tag: FolderEntry { IsDirectory: true } entry })
            {
                currentDirectory = entry.Path;
                LoadEntries();
            }
        }

        void LoadEntries()
        {
            pathText.Text = currentDirectory;
            entries.Items.Clear();
            var parent = Directory.GetParent(currentDirectory)?.FullName;
            if (parent is not null)
            {
                entries.Items.Add(new ListBoxItem
                {
                    Content = "↑  ..",
                    Tag = new FolderEntry("..", parent, true),
                    Padding = new Thickness(8, 4, 8, 4)
                });
            }

            try
            {
                var children = Directory.EnumerateDirectories(currentDirectory)
                    .Select(path => new FolderEntry(Path.GetFileName(path), path, true))
                    .Concat(Directory.EnumerateFiles(currentDirectory)
                        .Select(path => new FolderEntry(Path.GetFileName(path), path, false)))
                    .OrderByDescending(entry => entry.IsDirectory)
                    .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase);
                foreach (var entry in children)
                {
                    entries.Items.Add(new ListBoxItem
                    {
                        Content = entry.Name,
                        Tag = entry,
                        IsEnabled = entry.IsDirectory,
                        Padding = new Thickness(8, 4, 8, 4)
                    });
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(dialog, $"Could not list this folder: {exception.Message}", title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        LoadEntries();
        return dialog.ShowDialog() == true ? chosenFolder : null;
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
        Height = 32
    };

    private static UIElement MakeExtensionInput(string text, Action<string> onTextChanged)
    {
        var box = MakeTextBox(text);
        box.ToolTip = "For example: .exe";
        var placeholder = new TextBlock
        {
            Text = "e.g. .exe",
            Foreground = ThemeBrush("Muted"),
            Margin = new Thickness(11, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        placeholder.Visibility = string.IsNullOrEmpty(text) ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) =>
        {
            placeholder.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
            onTextChanged(box.Text);
        };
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
    }

    private static SolidColorBrush ThemeBrush(string key) =>
        (SolidColorBrush)Application.Current.FindResource(key);
}
