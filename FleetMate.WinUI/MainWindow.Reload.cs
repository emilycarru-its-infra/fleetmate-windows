using Microsoft.UI.Xaml.Media.Animation;

namespace FleetMate.WinUI;

/// <summary>
/// Follows the shell's services across a configuration reload
/// (<see cref="App.ReloadConfiguration"/>): the window listens to the new
/// instance, the tab bar and banners redraw, and the page showing is opened
/// again so it reads them. Settings keeps itself, so a save there never
/// drops what is on screen.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Called once from the constructor.</summary>
    private void InitializeServiceChrome()
    {
        InitializeElevationChrome();
        App.Current.ServicesReloaded += () => DispatcherQueue.TryEnqueue(OnServicesReloaded);
    }

    private void OnServicesReloaded()
    {
        var services = App.Services;
        services.TdxSession.StatusChanged += UpdateSignInBanner;
        services.TdxSession.SignInChanged += UpdateSignInBanner;
        services.AppErrorChanged += UpdateAppError;
        BindElevation();
        UpdateSignInBanner();
        UpdateAppError();
        BuildTabs();
        if (NavFrame.Content is Pages.Settings.SettingsPage || NavFrame.CurrentSourcePageType is not { } page) return;
        NavFrame.Navigate(page, NavFrame.Tag, new SuppressNavigationTransitionInfo());
        // The same page again is not a step in the history.
        if (NavFrame.BackStack.Count > 0) NavFrame.BackStack.RemoveAt(NavFrame.BackStack.Count - 1);
    }
}
