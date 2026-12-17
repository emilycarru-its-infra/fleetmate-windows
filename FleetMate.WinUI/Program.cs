using System.Runtime.InteropServices;
using FleetMate.Core.Config;
using FleetMate.Core.Links;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Serilog;

namespace FleetMate.WinUI;

/// <summary>
/// The entry point, ahead of XAML: logging, then one window per person and
/// edition. A second launch (a <c>fleetmate:</c> or <c>ticketsmate:</c> link
/// opened from a browser or chat) hands its link to the running app through
/// <see cref="LinkHost"/> and exits before any window is created.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        ShellLogging.Configure();

        // Its own lock while FleetMate.GUI ships, so the two never hand off to each other.
        LinkHost.Instance = "WinUI";
        var link = LinkHost.LinkFromArgs(args);

        // The inbox helper and the headless smoke run with no window and never
        // take the single-instance lock, so opening the app beside the helper
        // still opens a normal window. Decided before any window is created.
        var mode = NoWindowModes.FromArgs(args, Environment.ProcessPath);
        if (mode != NoWindowMode.None)
            Log.Information("{Edition} WinUI starting {Mode} (pid {Pid}, version {Version})",
                AppEdition.Current.Name, mode, Environment.ProcessId, typeof(Program).Assembly.GetName().Version);
        if (mode == NoWindowMode.InboxSupervisor)
        {
            var supervisorExit = NoWindowModes.RunSupervisor();
            Log.CloseAndFlush();
            return supervisorExit;
        }

        // A QA capture runs beside an open window, so it takes no lock.
        var capturing = Shell.CaptureHarness.DirectoryFromArgs(args) != null;
        if (mode == NoWindowMode.None && !capturing && !LinkHost.TryBecomePrimary(link))
        {
            Log.CloseAndFlush();
            return 0;
        }

        if (mode == NoWindowMode.None)
            Log.Information("{Edition} WinUI starting (pid {Pid}, version {Version})",
                AppEdition.Current.Name, Environment.ProcessId, typeof(Program).Assembly.GetName().Version);

        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App(link, mode);
        });

        Finish();
        return Environment.ExitCode;
    }

    /// <summary>
    /// End the app once its window has closed: finish our own work, then stop the
    /// process here. Letting WinUI take itself down as well (Application.Exit)
    /// crashed at random inside CoreMessagingXP.dll with a stowed exception
    /// (0xC000027B), after everything of ours was done, and Windows recorded a
    /// normal close as an app failure. On the UI thread.
    /// </summary>
    internal static void End()
    {
        Finish();
        TerminateProcess(GetCurrentProcess(), unchecked((uint)Environment.ExitCode));
    }

    /// <summary>What must happen before the process goes, however it goes. One step failing never skips the next.</summary>
    private static void Finish()
    {
        foreach (var step in new Action[] { Pages.Manage.RunNotifier.Stop, NoWindowModes.Dispose, LinkHost.Stop })
        {
            try { step(); }
            catch (Exception ex) { Log.Warning(ex, "A step failed while the app was closing"); }
        }
        Log.CloseAndFlush();
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);
}

/// <summary>Serilog for the WinUI shell, beside the WPF app's log in the edition's log folder.</summary>
internal static class ShellLogging
{
    /// <summary>
    /// The WinUI shell's log file. While both apps ship it is its own file, so
    /// a report from one is never read as the other's; at cutover it becomes debug.log.
    /// </summary>
    public const string FileName = "winui.log";

    public static void Configure()
    {
        var logDir = AppEdition.Current.LogDirectory;
        Directory.CreateDirectory(logDir);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Debug()
            .WriteTo.File(Path.Combine(logDir, FileName),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        // Record every failure that would otherwise leave no trace.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception (terminating={IsTerminating})", e.IsTerminating);
            Log.CloseAndFlush();
        };
    }
}
