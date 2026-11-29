using System.Runtime.InteropServices;
using DesktopFences.Interop;
using static DesktopFences.Interop.NativeMethods;

namespace DesktopFences.Core;

/// <summary>
/// A Win32 single-line text input dialog using pure CreateWindowExW + Common Controls v6.
/// DPI-aware client layout and Windows 11 dark styling. Zero network connections.
/// </summary>
internal static partial class TextInputDialog
{
    private const string DialogClassName = "DFTextInputDlg";
    private const string EditClassName = "EDIT";
    private const string ButtonClassName = "BUTTON";

    private static string? _result;
    private static IntPtr _dialogHwnd;
    private static IntPtr _lblHwnd;
    private static IntPtr _editHwnd;
    private static IntPtr _okBtnHwnd;
    private static IntPtr _cancelBtnHwnd;
    private static bool _registered;
    private static WndProc? _dlgProc;

    // Styles
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_BORDER = 0x00800000;
    private const uint WS_TABSTOP = 0x00010000;
    private const uint ES_AUTOHSCROLL = 0x0080;
    private const uint BS_PUSHBUTTON = 0x0000;
    private const uint BS_DEFPUSHBUTTON = 0x0001;
    private const uint WS_CAPTION = 0x00C00000;
    private const uint WS_SYSMENU = 0x00080000;
    private const uint WS_OVERLAPPED = 0x00000000;
    private const uint WS_EX_CLIENTEDGE = 0x00000200;

    private const uint DialogStyle = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU;

    public static string? Show(IntPtr owner, string title, string prompt, string defaultValue = "")
    {
        Win32DialogHelper.EnsureCommonControls();
        _result = null;
        var hInstance = GetModuleHandleW(IntPtr.Zero);

        if (!_registered)
        {
            _dlgProc = DlgWndProc;
            var classNamePtr = Marshal.StringToHGlobalUni(DialogClassName);
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                style = CS_HREDRAW | CS_VREDRAW,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_dlgProc),
                hInstance = hInstance,
                hCursor = LoadCursorW(IntPtr.Zero, IDC_ARROW),
                hbrBackground = Win32DialogHelper.DialogBrush,
                lpszClassName = classNamePtr
            };
            RegisterClassExW(ref wc);
            _registered = true;
        }

        _dialogHwnd = CreateWindowExW(0, DialogClassName, title,
            DialogStyle,
            0, 0, 420, 145,
            owner, IntPtr.Zero, hInstance, IntPtr.Zero);

        if (_dialogHwnd == IntPtr.Zero)
            return null;

        Win32DialogHelper.ApplyDarkTitleBar(_dialogHwnd);
        Win32DialogHelper.SizeAndCenterDialog(_dialogHwnd, 420, 134, DialogStyle, 0);

        _lblHwnd = CreateWindowExW(0, "STATIC", prompt,
            WS_CHILD | WS_VISIBLE,
            0, 0, 100, 20,
            _dialogHwnd, IntPtr.Zero, hInstance, IntPtr.Zero);

        _editHwnd = CreateWindowExW(WS_EX_CLIENTEDGE, EditClassName, defaultValue,
            WS_CHILD | WS_VISIBLE | WS_BORDER | WS_TABSTOP | ES_AUTOHSCROLL,
            0, 0, 100, 26,
            _dialogHwnd, IntPtr.Zero, hInstance, IntPtr.Zero);

        _okBtnHwnd = CreateWindowExW(0, ButtonClassName, "OK",
            WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON,
            0, 0, 88, 30,
            _dialogHwnd, new IntPtr(1), hInstance, IntPtr.Zero);

        _cancelBtnHwnd = CreateWindowExW(0, ButtonClassName, "Cancel",
            WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
            0, 0, 88, 30,
            _dialogHwnd, new IntPtr(2), hInstance, IntPtr.Zero);

        float scale = Win32DialogHelper.GetScaleFactor(_dialogHwnd);
        var font = Win32DialogHelper.CreateUiFont(scale, 14);
        Win32DialogHelper.ApplyControlStyle(_lblHwnd, font);
        Win32DialogHelper.ApplyControlStyle(_editHwnd, font);
        Win32DialogHelper.ApplyControlStyle(_okBtnHwnd, font);
        Win32DialogHelper.ApplyControlStyle(_cancelBtnHwnd, font);

        LayoutControls(_dialogHwnd);

        ShowWindow(_dialogHwnd, 5); // SW_SHOW
        UpdateWindow(_dialogHwnd);

        SetFocus(_editHwnd);
        SendMessageW(_editHwnd, 0x00B1, IntPtr.Zero, new IntPtr(-1)); // EM_SETSEL

        if (owner != IntPtr.Zero) EnableWindow(owner, false);

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0))
        {
            if (msg.message == WM_CLOSE || !IsWindow(_dialogHwnd))
                break;

            if (msg.message == WM_KEYDOWN && (int)msg.wParam == 0x1B) // VK_ESCAPE
            {
                CloseCancel(_dialogHwnd);
                continue;
            }

            if (!IsDialogMessageW(_dialogHwnd, ref msg))
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }

        if (owner != IntPtr.Zero) EnableWindow(owner, true);

        DeleteObject(font);
        return _result;
    }

    private static void LayoutControls(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || _editHwnd == IntPtr.Zero) return;
        if (!GetClientRect(hWnd, out var rc)) return;

        float scale = Win32DialogHelper.GetScaleFactor(hWnd);
        int cw = rc.Width;
        int ch = rc.Height;
        int margin = Win32DialogHelper.Scale(14, scale);
        int gap = Win32DialogHelper.Scale(8, scale);
        int lblH = Win32DialogHelper.Scale(20, scale);
        int editH = Win32DialogHelper.Scale(28, scale);
        int btnW = Win32DialogHelper.Scale(88, scale);
        int btnH = Win32DialogHelper.Scale(30, scale);

        int contentW = Math.Max(80, cw - margin * 2);
        MoveWindow(_lblHwnd, margin, margin, contentW, lblH, true);
        MoveWindow(_editHwnd, margin, margin + lblH + Win32DialogHelper.Scale(6, scale), contentW, editH, true);

        int btnY = Math.Max(margin + lblH + editH + Win32DialogHelper.Scale(14, scale), ch - margin - btnH);
        int cancelX = Math.Max(margin, cw - margin - btnW);
        int okX = Math.Max(margin, cancelX - gap - btnW);

        MoveWindow(_okBtnHwnd, okX, btnY, btnW, btnH, true);
        MoveWindow(_cancelBtnHwnd, cancelX, btnY, btnW, btnH, true);
    }

    private static void CloseOk(IntPtr hWnd)
    {
        _result = Win32DialogHelper.ReadEditText(_editHwnd);
        DestroyWindow(hWnd);
        _dialogHwnd = IntPtr.Zero;
    }

    private static void CloseCancel(IntPtr hWnd)
    {
        _result = null;
        DestroyWindow(hWnd);
        _dialogHwnd = IntPtr.Zero;
    }

    private static IntPtr DlgWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var colorBrush = Win32DialogHelper.HandleCtlColor(msg, wParam, lParam, IntPtr.Zero);
        if (colorBrush != IntPtr.Zero)
            return colorBrush;

        switch (msg)
        {
            case WM_SIZE:
                LayoutControls(hWnd);
                return IntPtr.Zero;

            case WM_COMMAND:
            {
                int id = (int)(wParam.ToInt64() & 0xFFFF);
                if (id == 1)
                {
                    CloseOk(hWnd);
                    return IntPtr.Zero;
                }
                if (id == 2)
                {
                    CloseCancel(hWnd);
                    return IntPtr.Zero;
                }
                break;
            }

            case WM_CLOSE:
                CloseCancel(hWnd);
                return IntPtr.Zero;

            case WM_DESTROY:
                _lblHwnd = IntPtr.Zero;
                _editHwnd = IntPtr.Zero;
                _okBtnHwnd = IntPtr.Zero;
                _cancelBtnHwnd = IntPtr.Zero;
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }
}
