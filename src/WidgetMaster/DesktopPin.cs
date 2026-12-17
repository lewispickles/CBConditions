using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WidgetMaster;

/// <summary>
/// Makes a window behave like a desktop gadget: no taskbar / Alt+Tab entry, always sits at the
/// bottom of the z-order (so any open window covers it), and is owned by the desktop (Progman)
/// so it stays visible on "Show desktop" (Win+D).
/// </summary>
public static class DesktopPin
{
    const int GWL_EXSTYLE = -20;
    const int GWLP_HWNDPARENT = -8;
    const long WS_EX_TOOLWINDOW = 0x00000080;
    const long WS_EX_APPWINDOW = 0x00040000;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    const int WM_WINDOWPOSCHANGING = 0x0046;
    static readonly IntPtr HWND_BOTTOM = new(1);
    static int _taskbarCreatedMsg;

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPOS
    {
        public IntPtr hwnd, hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int RegisterWindowMessage(string msg);

    public static void Apply(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
        Pin(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(Hook);
    }

    static void Pin(IntPtr hwnd)
    {
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));

        var progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
            SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, progman);

        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
    }

    static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGING)
        {
            // Whatever happens (click, activation), stay at the bottom of the z-order.
            var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            wp.hwndInsertAfter = HWND_BOTTOM;
            wp.flags &= ~SWP_NOZORDER;
            Marshal.StructureToPtr(wp, lParam, false);
        }
        else if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
        {
            // Explorer restarted: the desktop window is new, re-attach to it.
            Pin(hwnd);
        }
        return IntPtr.Zero;
    }
}
