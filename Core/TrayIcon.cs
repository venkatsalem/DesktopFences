using DesktopFences.Interop;
using DesktopFences.Models;
using static DesktopFences.Interop.NativeMethods;

namespace DesktopFences.Core;

/// <summary>
/// Manages the system tray (notification area) icon and its menu.
/// Zero network calls.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly AppConfig _config;
    private readonly Action _requestRedraw;
    private readonly Action _saveConfig;
    private readonly Action _exitApp;
    private NOTIFYICONDATAW _nid;
    private IntPtr _trayIconHandle;
    private bool _created;

    // Tray menu command IDs
    private const nuint CMD_EDIT_MODE = 100;
    private const nuint CMD_START_WITH_WIN = 101;
    private const nuint CMD_EXIT = 102;
    private const nuint CMD_COLLAPSE_ALL = 103;
    private const nuint CMD_HIDE_FENCES = 104;
    private const nuint CMD_DESKTOP_ICONS = 105;

    // Hooks supplied by OverlayWindow (it owns the overlay visibility and desktop-icon state).
    public Func<bool>? AreFencesHidden { get; set; }
    public Action? ToggleFencesHidden { get; set; }
    public Action? ToggleDesktopIcons { get; set; }

    public TrayIcon(IntPtr hwnd, AppConfig config, Action requestRedraw, Action saveConfig, Action exitApp)
    {
        _hwnd = hwnd;
        _config = config;
        _requestRedraw = requestRedraw;
        _saveConfig = saveConfig;
        _exitApp = exitApp;
    }

    public unsafe void Create()
    {
        _trayIconHandle = LoadTrayIcon();

        _nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _trayIconHandle,
            uVersion = NOTIFYICON_VERSION_4
        };

        // Copy tip text into fixed buffer
        fixed (char* tip = _nid.szTip)
        {
            CopyStringToFixedBuffer(tip, 128, "Desktop Fences");
        }

        AddToShell();
    }

    /// <summary>
    /// Re-registers the icon after Explorer restarts (the "TaskbarCreated" broadcast). Without this the
    /// icon silently disappears and the app can no longer be reached from the tray.
    /// </summary>
    public void Recreate()
    {
        if (!_created) return;
        AddToShell();
    }

    private void AddToShell()
    {
        Shell_NotifyIconW(NIM_ADD, ref _nid);
        Shell_NotifyIconW(NIM_SETVERSION, ref _nid);
        _created = true;
    }

    /// <summary>
    /// Loads the app icon from the exe's embedded resource at the exact small-icon size for the
    /// current DPI (crisp, unlike downscaling a 32px icon). Falls back to a shell32 icon.
    /// </summary>
    private static IntPtr LoadTrayIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                int size = GetSystemMetrics(SM_CXSMICON);
                if (size <= 0) size = 16;
                if (PrivateExtractIconsW(exe, 0, size, size, out var icon, IntPtr.Zero, 1, 0) >= 1 &&
                    icon != IntPtr.Zero)
                    return icon;
            }
        }
        catch { }

        var fallback = ExtractIconW(GetModuleHandleW(IntPtr.Zero), "shell32.dll", 35);
        return fallback != IntPtr.Zero
            ? fallback
            : ExtractIconW(GetModuleHandleW(IntPtr.Zero), "shell32.dll", 15);
    }

    public void HandleMessage(IntPtr wParam, IntPtr lParam)
    {
        uint msg = (uint)(lParam.ToInt64() & 0xFFFF);

        switch (msg)
        {
            case WM_RBUTTONUP:
            case WM_CONTEXTMENU:
                ShowTrayMenu();
                break;

            case NIN_SELECT:
            case NIN_KEYSELECT:
            case WM_LBUTTONDBLCLK:
                // Toggle edit mode on double-click
                _config.EditMode = !_config.EditMode;
                _saveConfig();
                _requestRedraw();
                break;
        }
    }

    private void ShowTrayMenu()
    {
        GetCursorPos(out var pt);

        var menu = CreatePopupMenu();

        bool hasFences = _config.Fences.Count > 0;
        bool fencesHidden = AreFencesHidden?.Invoke() ?? false;

        uint editFlags = MF_STRING | (_config.EditMode ? MF_CHECKED : MF_UNCHECKED);
        uint collapseFlags = MF_STRING | (hasFences ? 0 : MF_GRAYED);
        uint hideFlags = MF_STRING | (fencesHidden ? MF_CHECKED : MF_UNCHECKED);
        uint iconsFlags = MF_STRING | (_config.HideDesktopIcons ? MF_CHECKED : MF_UNCHECKED);
        uint startFlags = MF_STRING | (_config.StartWithWindows ? MF_CHECKED : MF_UNCHECKED);

        string collapseLabel = _config.AnyFenceExpanded() ? "Collapse All Fences" : "Expand All Fences";

        uint pos = 0;
        InsertMenuW(menu, pos++, editFlags, CMD_EDIT_MODE, "Edit Mode");
        InsertMenuW(menu, pos++, collapseFlags, CMD_COLLAPSE_ALL, collapseLabel);
        InsertMenuW(menu, pos++, hideFlags, CMD_HIDE_FENCES, "Hide Fences");
        InsertMenuW(menu, pos++, MF_SEPARATOR, 0, null);
        InsertMenuW(menu, pos++, iconsFlags, CMD_DESKTOP_ICONS, "Show Desktop Icons in Fence");
        InsertMenuW(menu, pos++, MF_SEPARATOR, 0, null);
        InsertMenuW(menu, pos++, startFlags, CMD_START_WITH_WIN, "Start with Windows");
        InsertMenuW(menu, pos++, MF_SEPARATOR, 0, null);
        InsertMenuW(menu, pos++, MF_STRING, CMD_EXIT, "Exit");

        SetForegroundWindow(_hwnd);
        int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_BOTTOMALIGN,
            pt.X, pt.Y, _hwnd, IntPtr.Zero);
        DestroyMenu(menu);
        PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);

        switch ((nuint)cmd)
        {
            case CMD_EDIT_MODE:
                _config.EditMode = !_config.EditMode;
                _saveConfig();
                _requestRedraw();
                break;

            case CMD_COLLAPSE_ALL:
                if (_config.AnyFenceExpanded())
                    _config.CollapseAllFences();
                else
                    _config.ExpandAllFences();
                _saveConfig();
                _requestRedraw();
                break;

            case CMD_HIDE_FENCES:
                ToggleFencesHidden?.Invoke();
                break;

            case CMD_DESKTOP_ICONS:
                ToggleDesktopIcons?.Invoke();
                break;

            case CMD_START_WITH_WIN:
                _config.StartWithWindows = !_config.StartWithWindows;
                RegistryStartup.SetStartWithWindows(_config.StartWithWindows);
                _saveConfig();
                break;

            case CMD_EXIT:
                _exitApp();
                break;
        }
    }

    public void Dispose()
    {
        if (_created)
        {
            Shell_NotifyIconW(NIM_DELETE, ref _nid);
            _created = false;
        }
        if (_trayIconHandle != IntPtr.Zero)
        {
            DestroyIcon(_trayIconHandle);
            _trayIconHandle = IntPtr.Zero;
        }
    }

    /// <summary>Helper to copy a managed string into a fixed char buffer.</summary>
    private static unsafe void CopyStringToFixedBuffer(char* buffer, int bufferSize, string text)
    {
        int len = Math.Min(text.Length, bufferSize - 1);
        for (int i = 0; i < len; i++)
            buffer[i] = text[i];
        buffer[len] = '\0';
    }
}
