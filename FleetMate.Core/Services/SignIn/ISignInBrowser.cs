namespace FleetMate.Core.Services.SignIn;

/// <summary>
/// The parts of a WebView2 the web sign-ins drive, with no UI framework
/// behind it. The WPF and WinUI apps each adapt their own WebView2 to it
/// (CoreWebView2SignInBrowser), so the page handling that walks Entra and
/// TeamDynamix is written once, here. Use it on the UI thread that owns the browser.
/// </summary>
public interface ISignInBrowser
{
    /// <summary>The address the browser is showing.</summary>
    string Source { get; }

    /// <summary>Run <paramref name="script"/> in the page; the result is its JSON value.</summary>
    Task<string> ExecuteScriptAsync(string script);

    void Navigate(string uri);

    /// <summary>A navigation is about to start; set <see cref="SignInNavigationStarting.Cancel"/> to stop it.</summary>
    event Action<SignInNavigationStarting>? NavigationStarting;

    /// <summary>A navigation finished: whether it succeeded, and the browser's status name.</summary>
    event Action<bool, string>? NavigationCompleted;

    /// <summary>A page posted a message; the argument is its JSON.</summary>
    event Action<string>? WebMessageReceived;
}

/// <summary>
/// A browser that also knows the HTTP status of its last finished navigation,
/// which the read-only catalog pages use to tell "not permitted" from "failed".
/// </summary>
public interface IBrowserNavigationStatus
{
    /// <summary>The HTTP status of the last finished navigation; 0 when none was seen.</summary>
    int LastHttpStatusCode { get; }
}

/// <summary>
/// The thread that owns a browser. A hidden browser lives on the UI thread, so
/// a caller on another thread hands its work here instead.
/// </summary>
public interface IBrowserThread
{
    /// <summary>True when the caller is already on the browser's thread.</summary>
    bool IsCurrent { get; }

    /// <summary>Run <paramref name="work"/> on the browser's thread and return what it returns.</summary>
    Task<T> RunAsync<T>(Func<Task<T>> work);
}

/// <summary>A browser that can be closed: a hidden sign-in host.</summary>
public interface ISignInHost : ISignInBrowser, IDisposable;

/// <summary>A navigation about to start.</summary>
public sealed class SignInNavigationStarting(string uri)
{
    public string Uri { get; } = uri;

    public bool Cancel { get; set; }
}
