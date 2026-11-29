using System.Runtime.InteropServices;
using DesktopFences.Interop;
using static DesktopFences.Interop.NativeMethods;

namespace DesktopFences.Core;

/// <summary>
/// Shared Win32 dialog utilities: Common Controls v6 initialization, Windows 11
/// dark theme styling, DPI-scaled client-area sizing, and control helpers.
/// Pure P/Invoke, AOT-safe, zero network calls.
/// </summary>
internal static class Win32DialogHelper
{
    public const uint DialogBgColorRef = 0x00202020; // #202020 (Win11 Dark Surface)
    public const uint EditBgColorRef = 0x002B2B2B;   // #2B2B2B
    public const uint PrimaryTextColorRef = 0x00F3F3F3;
    public const uint MutedTextColorRef = 0x00A6A6A6;

    private static bool _commonControlsInitialized;
    private static IntPtr _dlgBrush;
    private static IntPtr _editBrush;

    public static IntPtr DialogBrush =>
        _dlgBrush != IntPtr.Zero ? _dlgBrush : (_dlgBrush = CreateSolidBrush(DialogBgColorRef));

    public static IntPtr EditBrush =>
        _editBrush != IntPtr.Zero ? _editBrush : (_editBrush = CreateSolidBrush(EditBgColorRef));

    public static void EnsureCommonControls()
    {
        if (_commonControlsInitialized) return;
        var icc = new INITCOMMONCONTROLSEX
        {
            dwSize = (uint)Marshal.SizeOf<INITCOMMONCONTROLSEX>(),
            dwICC = 0x00004000 // ICC_STANDARD_CLASSES
        };
        InitCommonControlsEx(ref icc);
        _commonControlsInitialized = true;
    }

    public static float GetScaleFactor(IntPtr hWnd)
    {
        uint dpi = hWnd != IntPtr.Zero ? GetDpiForWindow(hWnd) : 96;
        if (dpi == 0) dpi = 96;
        return dpi / 96.0f;
    }

    public static int Scale(int dips, float scale) => (int)MathF.Round(dips * scale);

    public static void ApplyDarkTitleBar(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return;
        int dark = 1;
        _ = DwmSetWindowAttribute(hWnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    public static void ApplyControlStyle(IntPtr ctrlHwnd, IntPtr font)
    {
        if (ctrlHwnd == IntPtr.Zero) return;
        if (font != IntPtr.Zero)
            SendMessageW(ctrlHwnd, WM_SETFONT, font, new IntPtr(1));

        try
        {
            _ = SetWindowTheme(ctrlHwnd, "DarkMode_Explorer", null);
        }
        catch
        {
            // Ignore on systems without theme support
        }
    }

    public static IntPtr CreateUiFont(float scale, int dipHeight = 14, int weight = 400)
    {
        int height = -Math.Max(11, Scale(dipHeight, scale));
        return CreateFontW(height, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
    }

    public static void SizeAndCenterDialog(IntPtr hWnd, int clientDipWidth, int clientDipHeight, uint style, uint exStyle)
    {
        float scale = GetScaleFactor(hWnd);
        uint dpi = (uint)MathF.Round(scale * 96.0f);
        var rect = new RECT
        {
            Left = 0,
            Top = 0,
            Right = Scale(clientDipWidth, scale),
            Bottom = Scale(clientDipHeight, scale)
        };
        AdjustWindowRectExForDpi(ref rect, style, false, exStyle, dpi);

        int outerW = rect.Width;
        int outerH = rect.Height;
        int sw = GetSystemMetrics(0);
        int sh = GetSystemMetrics(1);
        int x = Math.Max(0, (sw - outerW) / 2);
        int y = Math.Max(0, (sh - outerH) / 2);

        SetWindowPos(hWnd, IntPtr.Zero, x, y, outerW, outerH, SWP_NOACTIVATE);
    }

    public static string ReadEditText(IntPtr editHwnd)
    {
        int len = (int)SendMessageW(editHwnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero);
        if (len <= 0) return string.Empty;

        var buffer = new char[len + 1];
        unsafe
        {
            fixed (char* p = buffer)
            {
                SendMessageW(editHwnd, WM_GETTEXT, new IntPtr(len + 1), (IntPtr)p);
            }
        }
        return new string(buffer, 0, len);
    }

    public static IntPtr HandleCtlColor(uint msg, IntPtr hdc, IntPtr lParam, IntPtr hintHwnd)
    {
        switch (msg)
        {
            case WM_CTLCOLORDLG:
                return DialogBrush;

            case WM_CTLCOLORSTATIC:
                SetBkColor(hdc, DialogBgColorRef);
                SetTextColor(hdc, lParam == hintHwnd ? MutedTextColorRef : PrimaryTextColorRef);
                return DialogBrush;

            case WM_CTLCOLOREDIT:
                SetBkColor(hdc, EditBgColorRef);
                SetTextColor(hdc, PrimaryTextColorRef);
                return EditBrush;

            case WM_CTLCOLORBTN:
                SetBkColor(hdc, DialogBgColorRef);
                SetTextColor(hdc, PrimaryTextColorRef);
                return DialogBrush;
        }
        return IntPtr.Zero;
    }

    public static bool IsControlPressed() => (GetKeyState(0x11) & 0x8000) != 0; // VK_CONTROL
}
