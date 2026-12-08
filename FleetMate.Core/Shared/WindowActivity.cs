namespace FleetMate.Core.Shared;

/// <summary>
/// Whether the app's window is in the foreground, minimized, or the PC asleep,
/// so background refresh loops can pause while nobody is looking. The shell
/// reports each change on the UI thread; a loop reads the flags or listens to
/// <see cref="Changed"/>. <see cref="ShouldRefresh"/> is the one combined answer.
/// </summary>
public sealed class WindowActivity
{
    private bool _foreground = true;
    private bool _minimized;
    private bool _suspended;

    public bool IsForeground => _foreground;
    public bool IsMinimized => _minimized;
    public bool IsSuspended => _suspended;

    /// <summary>True while the window is in front, not minimized, and the PC is awake.</summary>
    public bool ShouldRefresh => _foreground && !_minimized && !_suspended;

    /// <summary>Raised when a flag actually changed.</summary>
    public event Action? Changed;

    public void SetForeground(bool foreground) => Set(ref _foreground, foreground);
    public void SetMinimized(bool minimized) => Set(ref _minimized, minimized);
    public void SetSuspended(bool suspended) => Set(ref _suspended, suspended);

    private void Set(ref bool field, bool value)
    {
        if (field == value) return;
        field = value;
        Changed?.Invoke();
    }
}
