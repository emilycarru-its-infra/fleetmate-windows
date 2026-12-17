using System.Runtime.InteropServices;
using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using Microsoft.UI.Xaml;
using Serilog;
using Drawing = System.Drawing;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The Inbox's unread count on the app's taskbar icon, as the Mac shows it on
/// the Dock icon: a small round overlay with the number, in the accent blue,
/// never red, gone at zero and whenever the person has turned the Inbox
/// badges off in Settings. The app is unpackaged, so this is the taskbar's
/// overlay icon (ITaskbarList3), set on the main window. It is the app icon
/// only; tabs and buttons show no number.
///
/// Counts come from <see cref="Pages.Tickets.TicketInboxViewModel"/>. The
/// setting and the managed default are read each time, so a change in Settings
/// or a configuration reload takes effect without a new count. Use on the UI thread.
/// </summary>
internal static class TaskbarBadge
{
    private const int IconSize = 32;

    private static IntPtr _window;
    private static Microsoft.UI.Dispatching.DispatcherQueue? _queue;
    private static ITaskbarList3? _taskbar;
    private static IntPtr _icon;
    private static int _unread;
    private static string? _shown;
    private static bool _attached;

    /// <summary>Start drawing on <paramref name="window"/>'s taskbar button. Nothing is drawn in a QA capture.</summary>
    public static void Attach(Window window)
    {
        if (_attached || CaptureHarness.DirectoryFromArgs(Environment.GetCommandLineArgs()) != null) return;
        _attached = true;
        _window = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _queue = window.DispatcherQueue;
        // The taskbar button can come after the first count, or be rebuilt when Explorer restarts: draw again when the window is used.
        window.Activated += (_, _) => Apply(force: true);
        window.Closed += (_, _) => Clear();
        UserPreferences.Changed += () => _queue.TryEnqueue(() => Apply());
        App.Current.ServicesReloaded += () => _queue.TryEnqueue(() => Apply());
        Apply();
    }

    /// <summary>The unread count changed.</summary>
    public static void SetUnread(int unread)
    {
        _unread = Math.Max(0, unread);
        Apply();
    }

    private static void Apply(bool force = false)
    {
        if (!_attached) return;
        try
        {
            var enabled = UserPreferences.TicketsBadgesEnabled(App.Services.Config.TicketsBadgesEnabled);
            var label = TicketInboxIndicator.TaskbarLabel(_unread, enabled);
            var description = TicketInboxIndicator.TaskbarDescription(_unread, enabled);
            var key = label + "|" + description;
            if (!force && key == _shown) return;

            if (_taskbar == null)
            {
                var created = (ITaskbarList3)new CTaskbarList();
                if (created.HrInit() < 0) return;
                _taskbar = created;
            }

            var icon = label.Length == 0 ? IntPtr.Zero : Draw(label);
            var result = _taskbar.SetOverlayIcon(_window, icon, label.Length == 0 ? null : description);
            if (result < 0) Log.Debug("Taskbar overlay icon was not set: 0x{Result:X8}", result);
            else _shown = key;

            // The taskbar has its own copy once it has been set.
            if (_icon != IntPtr.Zero) DestroyIcon(_icon);
            _icon = icon;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Taskbar overlay icon failed");
        }
    }

    private static void Clear()
    {
        try { _taskbar?.SetOverlayIcon(_window, IntPtr.Zero, null); }
        catch (Exception ex) { Log.Debug(ex, "Taskbar overlay icon could not be cleared"); }
        _shown = null;
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = IntPtr.Zero;
    }

    /// <summary>A round badge in the app's accent blue with the label in white; the caller owns the icon.</summary>
    private static IntPtr Draw(string label)
    {
        using var bitmap = new Drawing.Bitmap(IconSize, IconSize, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var graphics = Drawing.Graphics.FromImage(bitmap);
        graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        graphics.Clear(Drawing.Color.Transparent);
        using var fill = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x0F, 0x6C, 0xBD));
        graphics.FillEllipse(fill, 1, 1, IconSize - 2, IconSize - 2);
        var size = label.Length switch { 1 => 22f, 2 => 19f, _ => 15f };
        using var font = new Drawing.Font("Segoe UI", size, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
        using var format = new Drawing.StringFormat { Alignment = Drawing.StringAlignment.Center, LineAlignment = Drawing.StringAlignment.Center };
        graphics.DrawString(label, font, Drawing.Brushes.White, new Drawing.RectangleF(0, 0, IconSize, IconSize), format);
        return bitmap.GetHicon();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class CTaskbarList { }

    /// <summary>ITaskbarList3, declared as far as SetOverlayIcon; the vtable order is the Windows header's, with ITaskbarList and ITaskbarList2 first.</summary>
    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr hwnd);
        [PreserveSig] int DeleteTab(IntPtr hwnd);
        [PreserveSig] int ActivateTab(IntPtr hwnd);
        [PreserveSig] int SetActiveAlt(IntPtr hwnd);
        [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        [PreserveSig] int SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        [PreserveSig] int SetProgressState(IntPtr hwnd, int flags);
        [PreserveSig] int RegisterTab(IntPtr hwndTab, IntPtr hwndMdi);
        [PreserveSig] int UnregisterTab(IntPtr hwndTab);
        [PreserveSig] int SetTabOrder(IntPtr hwndTab, IntPtr hwndInsertBefore);
        [PreserveSig] int SetTabActive(IntPtr hwndTab, IntPtr hwndMdi, uint reserved);
        [PreserveSig] int ThumbBarAddButtons(IntPtr hwnd, uint buttons, IntPtr button);
        [PreserveSig] int ThumbBarUpdateButtons(IntPtr hwnd, uint buttons, IntPtr button);
        [PreserveSig] int ThumbBarSetImageList(IntPtr hwnd, IntPtr imageList);
        [PreserveSig] int SetOverlayIcon(IntPtr hwnd, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string? description);
    }
}
