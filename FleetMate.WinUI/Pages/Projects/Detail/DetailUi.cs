using FleetMate.Core.Links;
using FleetMate.Core.Shared;
using FleetMate.WinUI.Pages.Development.Shared;
using FleetMate.WinUI.Shell.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.ApplicationModel.DataTransfer;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// The small pieces the task detail and the lightbox are built from, so both
/// draw sections, field rows, comment cards and links the same way. Colours are
/// all theme resources, so Light, Dark and High Contrast follow the system.
/// </summary>
internal static class DetailUi
{
    public const string AlertAutomationId = "ProjectsDetailError";

    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    public static Brush Secondary => GraphTheme.Resource("TextFillColorSecondaryBrush");

    public static TextBlock Muted(string text) => new()
    {
        Text = text,
        Style = Style("CaptionTextBlockStyle"),
        Foreground = Secondary,
        TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Body(string text, bool selectable = true) => new()
    {
        Text = text,
        Style = Style("BodyTextBlockStyle"),
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = selectable,
    };

    /// <summary>A section heading for the screen reader's heading navigation.</summary>
    public static TextBlock Section(string text)
    {
        var heading = new TextBlock { Text = text, Style = Style("BodyStrongTextBlockStyle"), Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        return heading;
    }

    /// <summary>A section heading with a button at its right edge.</summary>
    public static Grid Section(string text, Button action)
    {
        var heading = Section(text);
        heading.Margin = new Thickness(0);
        heading.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid
        {
            Margin = new Thickness(0, 8, 0, 0),
            ColumnSpacing = 8,
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { heading, action },
        };
        Grid.SetColumn(action, 1);
        return grid;
    }

    /// <summary>A label and its value on one line; the value wraps and can be selected.</summary>
    public static Grid Field(string label, string value, Brush? tone = null, double labelWidth = 110)
    {
        var name = new TextBlock { Text = label, Style = Style("CaptionTextBlockStyle"), Foreground = Secondary, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var text = Body(value);
        if (tone != null) text.Foreground = tone;
        var grid = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions = { new() { Width = new GridLength(labelWidth) }, new() { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { name, text },
        };
        Grid.SetColumn(text, 1);
        return grid;
    }

    public static Button IconButton(string glyph, string name, Action click, bool small = false)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = small ? 12 : 14 },
            Padding = small ? new Thickness(6, 4, 6, 4) : new Thickness(8),
            Style = Style("SubtleButtonStyle"),
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    public static HyperlinkButton Link(string text, Action click, string? name = null)
    {
        var link = new HyperlinkButton
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Left },
            Padding = new Thickness(0, 2, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(link, name ?? text);
        link.Click += (_, _) => click();
        return link;
    }

    /// <summary>A comment or reply: a quiet card so each author reads as one block.</summary>
    public static Border Card(UIElement child) => new()
    {
        Child = child,
        Padding = new Thickness(10),
        CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"],
        Background = GraphTheme.Resource("CardBackgroundFillColorSecondaryBrush"),
        BorderBrush = GraphTheme.Resource("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
    };

    /// <summary>The state as a quiet pill with the figures' tone for its text.</summary>
    public static Border StateBadge(string state, Brush tone)
    {
        var text = new TextBlock { Text = state, Style = Style("CaptionTextBlockStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = tone };
        AutomationProperties.SetName(text, $"State {state}");
        return new Border
        {
            Child = text,
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"],
            Background = GraphTheme.Resource("SubtleFillColorSecondaryBrush"),
            BorderBrush = tone,
            BorderThickness = new Thickness(1),
        };
    }

    public static FrameworkElement Tags(IEnumerable<string> tags, Func<string, Brush?>? fill = null)
    {
        var panel = new ChipWrapPanel { Spacing = 4, LineSpacing = 4 };
        foreach (var tag in tags)
        {
            panel.Children.Add(new Border
            {
                Padding = new Thickness(8, 2, 8, 2),
                CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"],
                Background = fill?.Invoke(tag) ?? GraphTheme.Resource("SubtleFillColorSecondaryBrush"),
                BorderBrush = GraphTheme.Resource("ControlStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = tag, Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.NoWrap },
            });
        }
        return panel;
    }

    /// <summary>What went wrong, said by the screen reader as it appears.</summary>
    public static InfoBar Alert(string message, bool informational = false)
    {
        var bar = new InfoBar
        {
            IsOpen = true,
            IsClosable = false,
            Severity = informational ? InfoBarSeverity.Informational : InfoBarSeverity.Warning,
            Message = message,
        };
        AutomationProperties.SetAutomationId(bar, AlertAutomationId);
        return bar;
    }

    public static async Task<bool> ConfirmAsync(XamlRoot? root, string title, string message, string primary)
    {
        if (root == null) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Title and link together: rich text pastes as a titled link, plain text as both.</summary>
    public static bool CopyTitleAndLink(string title, string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        try
        {
            var payload = RecordLinkPayload.Create(title, url);
            var package = new DataPackage();
            package.SetText(payload.Text);
            package.SetHtmlFormat(payload.Html);
            Clipboard.SetContent(package);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Warning(ex, "[projects] Clipboard unavailable");
            return false;
        }
    }

    public static void CopyText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Warning(ex, "[projects] Clipboard unavailable");
        }
    }

    /// <summary>Only web addresses leave the app.</summary>
    public static void OpenUrl(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url)) ExternalBrowser.Open(url);
    }

    /// <summary>Take a reused control out of the panel it sat in on the previous render.</summary>
    public static T Detach<T>(T control) where T : FrameworkElement
    {
        if (control.Parent is Panel panel) panel.Children.Remove(control);
        return control;
    }
}
