using System.Runtime.InteropServices;
using DesktopFences.Interop;
using static DesktopFences.Interop.NativeMethods;

namespace DesktopFences.Core;

/// <summary>
/// A multi-line text editor dialog for fence notes.
/// Pure Win32 with DPI-aware client layout, resizing, and Windows 11 dark styling.
/// Zero network connections.
/// </summary>
internal static partial class NoteEditDialog
{
    private const string DialogClassName = "DFNoteEditDlg";
    private const string EditClassName = "EDIT";
    private const string ButtonClassName = "BUTTON";

    private static string? _result;
    private static IntPtr _dialogHwnd;
    private static IntPtr _editHwnd;
    private static IntPtr _hintHwnd;
    private static IntPtr _okBtnHwnd;
    private static IntPtr _cancelBtnHwnd;
    private static bool _registered;
    private static WndProc? _dlgProc;

    // Styles
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_BORDER = 0x00800000;
    private const uint WS_TABSTOP = 0x00010000;
    private const uint WS_VSCROLL = 0x00200000;
    private const uint ES_MULTILINE = 0x0004;
    private const uint ES_AUTOVSCROLL = 0x0040;
    private const uint ES_WANTRETURN = 0x1000;
    private const uint BS_PUSHBUTTON = 0x0000;
    private const uint WS_CAPTION = 0x00C00000;
    private const uint WS_SYSMENU = 0x00080000;
    private const uint WS_OVERLAPPED = 0x00000000;
    private const uint WS_THICKFRAME = 0x00040000;
    private const uint WS_MAXIMIZEBOX = 0x00010000;
    private const uint WS_EX_CLIENTEDGE = 0x00000200;

    private const uint DialogStyle = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_THICKFRAME | WS_MAXIMIZEBOX;

    public static string? Show(IntPtr owner, string title, string? currentText)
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
            0, 0, 500, 360,
            owner, IntPtr.Zero, hInstance, IntPtr.Zero);

        if (_dialogHwnd == IntPtr.Zero)
            return null;

        Win32DialogHelper.ApplyDarkTitleBar(_dialogHwnd);
        Win32DialogHelper.SizeAndCenterDialog(_dialogHwnd, 500, 340, DialogStyle, 0);

        _editHwnd = CreateWindowExW(WS_EX_CLIENTEDGE, EditClassName, string.Empty,
            WS_CHILD | WS_VISIBLE | WS_BORDER | WS_TABSTOP | WS_VSCROLL |
            ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN,
            0, 0, 100, 100,
            _dialogHwnd, IntPtr.Zero, hInstance, IntPtr.Zero);

        if (!string.IsNullOrEmpty(currentText))
        {
            var normalized = currentText.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
            SendMessageW(_editHwnd, WM_SETTEXT, IntPtr.Zero, normalized);
        }

        _hintHwnd = CreateWindowExW(0, "STATIC", "Ctrl+Enter to save  ·  Esc to cancel",
            WS_CHILD | WS_VISIBLE,
            0, 0, 100, 20,
            _dialogHwnd, IntPtr.Zero, hInstance, IntPtr.Zero);

        _okBtnHwnd = CreateWindowExW(0, ButtonClassName, "Save",
            WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
            0, 0, 88, 30,
            _dialogHwnd, new IntPtr(1), hInstance, IntPtr.Zero);

        _cancelBtnHwnd = CreateWindowExW(0, ButtonClassName, "Cancel",
            WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
            0, 0, 88, 30,
            _dialogHwnd, new IntPtr(2), hInstance, IntPtr.Zero);

        float scale = Win32DialogHelper.GetScaleFactor(_dialogHwnd);
        var mainFont = Win32DialogHelper.CreateUiFont(scale, 14);
        var hintFont = Win32DialogHelper.CreateUiFont(scale, 12);

        Win32DialogHelper.ApplyControlStyle(_editHwnd, mainFont);
        Win32DialogHelper.ApplyControlStyle(_hintHwnd, hintFont);
        Win32DialogHelper.ApplyControlStyle(_okBtnHwnd, mainFont);
        Win32DialogHelper.ApplyControlStyle(_cancelBtnHwnd, mainFont);

        LayoutControls(_dialogHwnd);

        ShowWindow(_dialogHwnd, 5); // SW_SHOW
        UpdateWindow(_dialogHwnd);

        SetFocus(_editHwnd);
        int textLen = (currentText ?? string.Empty).Length;
        SendMessageW(_editHwnd, 0x00B1, new IntPtr(textLen), new IntPtr(textLen)); // EM_SETSEL

        if (owner != IntPtr.Zero) EnableWindow(owner, false);

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0))
        {
            if (msg.message == WM_CLOSE || !IsWindow(_dialogHwnd))
                break;

            if (msg.message == WM_KEYDOWN)
            {
                int vk = (int)msg.wParam;
                if (vk == 0x1B) // VK_ESCAPE
                {
                    CloseCancel(_dialogHwnd);
                    continue;
                }
                if (vk == 0x0D && Win32DialogHelper.IsControlPressed()) // Ctrl+Enter
                {
                    CloseSave(_dialogHwnd);
                    continue;
                }
                if (msg.hwnd == _editHwnd && (vk == 0x0D || vk == 0x09))
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                    continue;
                }
            }

            if (!IsDialogMessageW(_dialogHwnd, ref msg))
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }

        if (owner != IntPtr.Zero) EnableWindow(owner, true);

        DeleteObject(mainFont);
        DeleteObject(hintFont);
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
        int footerGap = Win32DialogHelper.Scale(12, scale);
        int btnW = Win32DialogHelper.Scale(88, scale);
        int btnH = Win32DialogHelper.Scale(30, scale);
        int hintH = Win32DialogHelper.Scale(18, scale);

        int btnY = Math.Max(margin + 40, ch - margin - btnH);
        int editW = Math.Max(80, cw - margin * 2);
        int editH = Math.Max(60, btnY - footerGap - margin);

        MoveWindow(_editHwnd, margin, margin, editW, editH, true);

        int cancelX = Math.Max(margin, cw - margin - btnW);
        int okX = Math.Max(margin, cancelX - gap - btnW);
        int hintW = Math.Max(0, okX - gap - margin);
        int hintY = btnY + (btnH - hintH) / 2;

        if (_hintHwnd != IntPtr.Zero)
            MoveWindow(_hintHwnd, margin, hintY, hintW, hintH, true);
        if (_okBtnHwnd != IntPtr.Zero)
            MoveWindow(_okBtnHwnd, okX, btnY, btnW, btnH, true);
        if (_cancelBtnHwnd != IntPtr.Zero)
            MoveWindow(_cancelBtnHwnd, cancelX, btnY, btnW, btnH, true);
    }

    private static void CloseSave(IntPtr hWnd)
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
        var colorBrush = Win32DialogHelper.HandleCtlColor(msg, wParam, lParam, _hintHwnd);
        if (colorBrush != IntPtr.Zero)
            return colorBrush;

        switch (msg)
        {
            case WM_SIZE:
                LayoutControls(hWnd);
                return IntPtr.Zero;

            case WM_GETMINMAXINFO:
            {
                float scale = Win32DialogHelper.GetScaleFactor(hWnd);
                unsafe
                {
                    var mmi = (MINMAXINFO*)lParam;
                    mmi->ptMinTrackSize.X = Win32DialogHelper.Scale(340, scale);
                    mmi->ptMinTrackSize.Y = Win32DialogHelper.Scale(220, scale);
                }
                return IntPtr.Zero;
            }

            case WM_COMMAND:
            {
                int id = (int)(wParam.ToInt64() & 0xFFFF);
                if (id == 1)
                {
                    CloseSave(hWnd);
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
                _editHwnd = IntPtr.Zero;
                _hintHwnd = IntPtr.Zero;
                _okBtnHwnd = IntPtr.Zero;
                _cancelBtnHwnd = IntPtr.Zero;
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }
}
