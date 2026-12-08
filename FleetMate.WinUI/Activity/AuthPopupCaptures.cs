using FleetMate.Core.Config;
using FleetMate.Core.Models;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services;
using FleetMate.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FleetMate.WinUI.Activity;

/// <summary>
/// The QA capture of the open Authentication popover. A flyout is not part of
/// the window's XAML root, so its cards are shown in the root over the toolbar.
/// The states are made up and nothing is checked or signed in.
/// </summary>
internal static class AuthPopupCaptures
{
    public static async Task RunAsync(MainWindow window, TimeSpan settle, Func<string, Task> capture)
    {
        if (window.CaptureRoot is not Grid root) return;

        var auth = new AuthManager(new FleetMateConfig
        {
            Graph = new GraphConfig { TenantId = "00000000-0000-0000-0000-000000000000" },
            SnipeUrl = "https://assets.example.invalid",
            Tdx = new TdxConfig { BaseUrl = "https://service.example.invalid" },
        }, AppEdition.Current);
        auth.Update(AuthSystemId.Graph, AuthTokenState.Valid("ada@example.invalid"));
        auth.Update(AuthSystemId.Intune, AuthTokenState.Valid("ada@example.invalid"));
        auth.Update(AuthSystemId.Entra, AuthTokenState.Valid("ada@example.invalid"));
        auth.Update(AuthSystemId.Snipe, AuthTokenState.Failed("The inventory service did not answer."));
        auth.Update(AuthSystemId.Tdx, AuthTokenState.Expired());
        auth.Update(AuthSystemId.DevOps, AuthTokenState.Authenticating());
        auth.Update(AuthSystemId.GitHub, AuthTokenState.Valid("ada-example"));
        foreach (var system in auth.Systems.Values) system.LastChecked = DateTime.Now.AddMinutes(-12);

        var panel = new AuthPopupPanel();
        panel.Bind(() => AuthPopupCards.Build(auth, DateTime.Now), "Nothing is configured.", _ => Task.CompletedTask, () => Task.CompletedTask);
        var scroller = new ScrollViewer { Content = panel };
        var host = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 48, 16, 0),
            Padding = new Thickness(16),
            Width = 420,
            Background = Themed("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = Themed("SurfaceStrokeColorFlyoutBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = scroller,
        };
        // As tall as the window allows; a list taller than that is captured twice, top and bottom.
        scroller.MaxHeight = Math.Max(200, root.ActualHeight - 48 - 16 - 34);
        Grid.SetRowSpan(host, Math.Max(1, root.RowDefinitions.Count));
        root.Children.Add(host);
        try
        {
            await Task.Delay(settle);
            await capture("auth-popup");
            if (scroller.ScrollableHeight > 0)
            {
                scroller.ChangeView(null, scroller.ScrollableHeight, null, true);
                await Task.Delay(settle);
                await capture("auth-popup-end");
            }
        }
        finally
        {
            root.Children.Remove(host);
        }
    }

    private static Brush Themed(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
}
