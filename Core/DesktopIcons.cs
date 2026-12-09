using static DesktopFences.Interop.NativeMethods;

namespace DesktopFences.Core;

/// <summary>
/// Shows/hides the native Explorer desktop icons by toggling the visibility of the desktop's
/// SysListView32 window. This is the same window Explorer's "Show desktop icons" controls, but we
/// deliberately do NOT use that command: it writes a persistent Windows setting, whereas
/// ShowWindow is volatile — if this app crashes, restarting Explorer (or relaunching the app)
/// brings the icons back. Nothing is written to the registry or disk.
/// </summary>
internal static class DesktopIcons
{
    private const int SW_HIDE = 0;
    private const int SW_SHOWNA = 8;

    /// <summary>
    /// Locates the desktop icon list view. Depending on the Windows build, SHELLDLL_DefView is a
    /// child of either Progman (Windows 11 24H2+ default) or a WorkerW sibling window.
    /// </summary>
    private static IntPtr FindListView()
    {
        IntPtr defView = IntPtr.Zero;

        // GetShellWindow is the documented way to get Progman; FindWindow is a fallback.
        IntPtr progman = GetShellWindow();
        if (progman == IntPtr.Zero)
            progman = FindWindowW("Progman", null);
        if (progman != IntPtr.Zero)
            defView = FindWindowExW(progman, IntPtr.Zero, "SHELLDLL_DefView", null);

        if (defView == IntPtr.Zero)
        {
            IntPtr workerW = IntPtr.Zero;
            while ((workerW = FindWindowExW(IntPtr.Zero, workerW, "WorkerW", null)) != IntPtr.Zero)
            {
                defView = FindWindowExW(workerW, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero) break;
            }
        }

        return defView == IntPtr.Zero
            ? IntPtr.Zero
            : FindWindowExW(defView, IntPtr.Zero, "SysListView32", null);
    }

    /// <summary>
    /// Hides or restores the native icons. Idempotent. Returns false if the desktop list view
    /// could not be found (e.g. Explorer is restarting), in which case nothing changed.
    /// </summary>
    public static bool SetHidden(bool hidden)
    {
        try
        {
            var list = FindListView();
            if (list == IntPtr.Zero) return false;

            bool visible = IsWindowVisible(list);
            if (hidden && visible) ShowWindow(list, SW_HIDE);
            else if (!hidden && !visible) ShowWindow(list, SW_SHOWNA);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
