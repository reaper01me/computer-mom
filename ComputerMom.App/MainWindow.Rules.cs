using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ComputerMom.Core;

namespace ComputerMom.App;

public partial class MainWindow
{
    private void ShowRules()
    {
        SetPage("Rules", "Choose where each type of file should go.");
        ClearHeaderActions();
        var testButton = new Button
        {
            Content = "Test a file",
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Preview which rule matches a file without moving it"
        };
        testButton.Click += (_, _) => TestRuleWithFile();
        HeaderActions.Children.Add(testButton);

        var addButton = new Button
        {
            Content = "+  New rule",
            Style = ThemeStyle("PrimaryButton"),
            Padding = new Thickness(14, 0, 14, 0)
        };
        addButton.Click += (_, _) => AddRule();
        HeaderActions.Children.Add(addButton);

        var page = new StackPanel();
        var card = new Border
        {
            Style = ThemeStyle("Card"),
            Padding = new Thickness(18, 15, 18, 14)
        };
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Style = ThemeStyle("CardTitle"), Text = "Your rules" });
        content.Children.Add(new TextBlock
        {
            Style = ThemeStyle("Hint"),
            Text = "Files matching a rule follow its destination and options. Add a rule for each file type.",
            Margin = new Thickness(0, 3, 0, 12)
        });

        var rows = new StackPanel();
        var headers = (FrameworkElement)BuildRuleHeaders();
        _ruleHeaders = headers;
        headers.Visibility = _rules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        content.Children.Add(headers);
        foreach (var rule in _rules)
            rows.Children.Add(BuildRuleRow(rule, rows));

        if (_rules.Count == 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = "No rules yet. Add one to start sorting files.",
                Style = ThemeStyle("Hint"),
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(8, 24, 8, 24)
            });
        }
        content.Children.Add(rows);
        card.Child = content;
        page.Children.Add(card);
        SetPageContent(page);
    }

    private void AddRule()
    {
        _rules.Add(new FileRule());
        SaveRules();
        ShowRules();
        SetStatus("New rule added.");
    }

    private void TestRuleWithFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a file to test",
            Filter = "All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var preview = _organizer.PreviewRule(dialog.FileName, _rules);
            ShowRuleTestResult(dialog.FileName, preview);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            SetStatus($"Could not test this file: {exception.Message}", true);
            ShowRuleTestMessage(
                "Could not test this file",
                exception.Message,
                dialog.FileName,
                isMatch: false);
        }
    }

    private void ShowRuleTestResult(string sourcePath, FileRulePreview preview)
    {
        if (preview.Rule is null)
        {
            ShowRuleTestMessage(
                "No matching rule",
                "No enabled rule matches this file’s type and filters.",
                sourcePath,
                isMatch: false);
            return;
        }

        var rule = preview.Rule;
        var action = rule.CopyInsteadOfMove ? "Copy" : "Move";
        var outcome = preview.IsSourceDestination
            ? "The source and destination are already the same file."
            : preview.DestinationExists && rule.CollisionBehavior == CollisionBehavior.Skip
                ? "This file would be skipped because the destination already exists."
                : preview.DestinationExists && rule.CollisionBehavior == CollisionBehavior.Overwrite
                    ? "This would overwrite the existing destination."
                    : rule.CollisionBehavior == CollisionBehavior.KeepBoth &&
                      !string.Equals(
                          Path.GetFileName(preview.DestinationPath),
                          Path.GetFileName(sourcePath),
                          StringComparison.OrdinalIgnoreCase)
                        ? $"Keep both would {action.ToLowerInvariant()} using a numbered name. No files have been changed."
                        : $"{action} is ready. No files have been changed.";
        var plannedAction = preview.IsSourceDestination
            ? "No action; source and destination are the same"
            : preview.DestinationExists && rule.CollisionBehavior == CollisionBehavior.Skip
                ? "Skip"
                : preview.DestinationExists && rule.CollisionBehavior == CollisionBehavior.Overwrite
                    ? $"Overwrite, then {action.ToLowerInvariant()}"
                    : rule.CollisionBehavior == CollisionBehavior.KeepBoth &&
                      !string.Equals(
                          Path.GetFileName(preview.DestinationPath),
                          Path.GetFileName(sourcePath),
                          StringComparison.OrdinalIgnoreCase)
                        ? $"{action} with numbered name"
                        : action;
        ShowRuleTestMessage(
            $"Matched rule: {FileOrganizer.NormalizeExtension(rule.Extension)}",
            outcome,
            sourcePath,
            preview.DestinationPath,
            isMatch: !preview.IsSourceDestination &&
                     !(preview.DestinationExists && rule.CollisionBehavior == CollisionBehavior.Skip),
            plannedAction: plannedAction);
    }

    private void ShowRuleTestMessage(
        string title,
        string message,
        string sourcePath,
        string? destinationPath = null,
        bool isMatch = true,
        string? plannedAction = null)
    {
        var dialog = new Window
        {
            Title = "Test a file",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = ThemeBrush("Bg"),
            Foreground = ThemeBrush("Text"),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 12,
            MinWidth = 440,
            MaxWidth = 600
        };

        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = title,
            Style = ThemeStyle("CardTitle"),
            FontSize = 16,
            Margin = new Thickness(0, 0, 0, 8)
        });
        content.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = ThemeBrush(isMatch ? "GreenText" : "Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        content.Children.Add(RuleTestDetail("File", sourcePath));
        if (destinationPath is not null)
        {
            content.Children.Add(RuleTestDetail(
                label: "Planned action",
                value: plannedAction ?? "No action"));
            content.Children.Add(RuleTestDetail("Destination", destinationPath));
        }
        content.Children.Add(new TextBlock
        {
            Text = "This test only previews the rule. It does not change files or history.",
            Style = ThemeStyle("Hint"),
            Margin = new Thickness(0, 10, 0, 14)
        });

        var closeButton = new Button
        {
            Content = "Close",
            Style = ThemeStyle("PrimaryButton"),
            Width = 84,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        closeButton.Click += (_, _) => dialog.Close();
        content.Children.Add(closeButton);

        var card = new Border
        {
            Style = ThemeStyle("Card"),
            Margin = new Thickness(14),
            Padding = new Thickness(18),
            Child = content
        };
        dialog.Content = card;
        dialog.ShowDialog();
    }

    private static UIElement RuleTestDetail(string label, string value)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = label,
            Style = ThemeStyle("FieldLabel"),
            Margin = new Thickness(0, 0, 0, 3)
        });
        content.Children.Add(new TextBlock
        {
            Text = value,
            Foreground = ThemeBrush("Text"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 9)
        });
        return content;
    }
}
