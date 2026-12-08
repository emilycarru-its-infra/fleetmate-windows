using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.Core.Services.SignIn;
using FleetMate.GUI.Views.Shared;

namespace FleetMate.GUI.Views.Projects;

/// <summary>
/// Azure DevOps sign-in through a never-shown WebView2: the WPF app's hidden
/// host for <see cref="DevOpsBrowserSignIn"/>, which holds the flow itself and
/// is shared with the WinUI app.
/// </summary>
internal static class DevOpsHeadlessSso
{
    /// <summary>Run the flow. Call on the UI thread.</summary>
    public static Task<DevOpsSsoResult> SignInAsync(DevOpsSsoService sso, string? upn, CancellationToken ct = default) =>
        DevOpsBrowserSignIn.SignInAsync(sso, upn, async () => await HiddenWebView.CreateAsync(), ct);
}
