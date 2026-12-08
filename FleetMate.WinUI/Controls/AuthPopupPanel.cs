using FleetMate.Core.Models;
using FleetMate.Core.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;

namespace FleetMate.WinUI.Controls;

/// <summary>
/// The cards of the toolbar Authentication popover: one per system with its
/// state as an icon and text, the account, when it was last checked, and a
/// Sign In button on the ticketing system and the DevOps host while they are
/// not signed in. Data comes from <see cref="AuthPopupCards"/>. Never red,
/// no sign-out, no signed-in badge; attention is orange and readable in both
/// themes.
/// </summary>
internal sealed class AuthPopupPanel : StackPanel
{
    private readonly HashSet<AuthSystemId> _busy = new();
    private Func<IReadOnlyList<AuthPopupGroup>> _groups = () => Array.Empty<AuthPopupGroup>();
    private string _emptyText = "Nothing is configured.";
    private Func<AuthSystemId, Task>? _signIn;
    private Func<Task>? _refresh;
    private bool _refreshing;

    public AuthPopupPanel()
    {
        Spacing = 6;
        // Tone colours depend on the theme, which a panel outside the tree cannot know yet.
        Loaded += (_, _) => Rebuild();
        ActualThemeChanged += (_, _) => Rebuild();
    }

    /// <summary>
    /// Show <paramref name="groups"/>, read again on every rebuild. A null
    /// <paramref name="signIn"/> or <paramref name="refresh"/> leaves that button out (demo mode).
    /// </summary>
    public void Bind(Func<IReadOnlyList<AuthPopupGroup>> groups, string emptyText,
        Func<AuthSystemId, Task>? signIn, Func<Task>? refresh)
    {
        _groups = groups;
        _emptyText = emptyText;
        _signIn = signIn;
        _refresh = refresh;
        Rebuild();
    }

    public void Rebuild()
    {
        Children.Clear();
        var groups = _groups();
        if (groups.Count == 0)
        {
            Children.Add(Secondary(_emptyText));
            return;
        }
        foreach (var group in groups)
        {
            Children.Add(new TextBlock
            {
                Text = group.Title,
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                Margin = new Thickness(0, Children.Count == 0 ? 0 : 6, 0, 0),
            });
            foreach (var card in group.Cards) Children.Add(Card(card));
        }
        if (_refresh != null)
        {
            var refresh = new Button
            {
                Content = "Refresh all",
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 0, 0),
                IsEnabled = !_refreshing,
            };
            AutomationProperties.SetAutomationId(refresh, "AuthPopupRefresh");
            ToolTipService.SetToolTip(refresh, "Check every sign-in again");
            refresh.Click += async (_, _) =>
            {
                _refreshing = true;
                Rebuild();
                try { await _refresh(); }
                catch (Exception ex) { Log.Debug(ex, "[auth-popup] Refresh failed"); }
                _refreshing = false;
                Rebuild();
            };
            Children.Add(refresh);
        }
    }

    private Border Card(AuthPopupCard card)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new FontIcon
        {
            Glyph = card.Glyph,
            FontSize = 20,
            VerticalAlignment = VerticalAlignment.Top,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });

        var body = new StackPanel { Spacing = 2 };
        Grid.SetColumn(body, 1);
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock
        {
            Text = card.Title,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        title.Children.Add(StatePill(card.Status));
        body.Children.Add(title);
        if (card.Account is { Length: > 0 } account) body.Children.Add(Detail("Account", account));
        if (card.Checked is { } checkedAt) body.Children.Add(Detail("Checked", checkedAt));
        if (card.Problem is { Length: > 0 } problem)
            body.Children.Add(new TextBlock
            {
                Text = problem,
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = ToneBrush(AuthDisplayTone.Attention),
            });
        grid.Children.Add(body);

        if (card.OffersSignIn && _signIn != null)
        {
            var signIn = SignInButton(card);
            Grid.SetColumn(signIn, 2);
            grid.Children.Add(signIn);
        }

        var border = new Border
        {
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Child = grid,
        };
        AutomationProperties.SetAutomationId(border, $"AuthPopupCard{card.Id}");
        AutomationProperties.SetName(border, $"{card.Title}, {card.Status.Label}");
        return border;
    }

    private FrameworkElement SignInButton(AuthPopupCard card)
    {
        if (_busy.Contains(card.Id))
            return new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 4, 0, 0) };
        var button = new Button
        {
            Content = "Sign In",
            VerticalAlignment = VerticalAlignment.Top,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        AutomationProperties.SetAutomationId(button, $"AuthPopupSignIn{card.Id}");
        ToolTipService.SetToolTip(button, $"Sign in to {card.Title}");
        button.Click += async (_, _) =>
        {
            _busy.Add(card.Id);
            Rebuild();
            try { await _signIn!(card.Id); }
            catch (Exception ex) { Log.Warning(ex, "[auth-popup] {System} sign-in failed", card.Id); }
            _busy.Remove(card.Id);
            Rebuild();
        };
        return button;
    }

    /// <summary>State as an icon and a word, never colour alone.</summary>
    private FrameworkElement StatePill(AuthDisplayStatus status)
    {
        var brush = ToneBrush(status.Tone);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        if (status.IsChecking)
            content.Children.Add(new ProgressRing { IsActive = true, Width = 10, Height = 10 });
        else
            content.Children.Add(new FontIcon { Glyph = StateGlyph(status), FontSize = 11, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = status.Label, FontSize = 12, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
        var pill = new Border
        {
            Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = content,
        };
        AutomationProperties.SetName(pill, status.Label);
        return pill;
    }

    private static string StateGlyph(AuthDisplayStatus status) => status.Tone switch
    {
        AuthDisplayTone.Positive => "",
        AuthDisplayTone.Attention => "",
        _ => "",
    };

    private Brush ToneBrush(AuthDisplayTone tone)
    {
        var dark = ActualTheme == ElementTheme.Dark;
        return tone switch
        {
            AuthDisplayTone.Positive => Solid(dark ? (0x6C, 0xCB, 0x5F) : (0x0F, 0x7B, 0x0F)),
            AuthDisplayTone.Attention => Solid(dark ? (0xFC, 0xB9, 0x4B) : (0x9D, 0x5D, 0x00)),
            _ => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        static SolidColorBrush Solid((int R, int G, int B) c) => new(ColorHelper.FromArgb(0xFF, (byte)c.R, (byte)c.G, (byte)c.B));
    }

    private static TextBlock Secondary(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
    };

    private static FrameworkElement Detail(string label, string value)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(Secondary(label));
        row.Children.Add(new TextBlock
        {
            Text = value,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return row;
    }
}
