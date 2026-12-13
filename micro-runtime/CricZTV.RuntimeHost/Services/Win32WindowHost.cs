using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace CricZTV.RuntimeHost.Services;

/// <summary>
/// Reparents the borderless scrcpy SDL3 viewport HWND inside a WPF container host so
/// CricZ TV appears as a single unified Windows 11 desktop window with Taskbar and Alt+Tab integration.
/// </summary>
public sealed class Win32WindowHost : HwndHost
{
    private IntPtr _containerHwnd;
    private IntPtr _childHwnd;

    public IntPtr ContainerHandle => _containerHwnd;
    public IntPtr EmbeddedChildHandle => _childHwnd;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _containerHwnd = CreateWindowEx(
            0,
            "static",
            string.Empty,
            WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN,
            0, 0, 1280, 720,
            hwndParent.Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);

        return new HandleRef(this, _containerHwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        if (_containerHwnd != IntPtr.Zero)
        {
            DestroyWindow(_containerHwnd);
            _containerHwnd = IntPtr.Zero;
        }
    }

    public async Task<bool> AttachProcessWindowAsync(Process process, string expectedTitle, CancellationToken ct)
    {
        IntPtr found = IntPtr.Zero;
        for (int i = 0; i < 80; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited) return false;

            found = FindWindow(null, expectedTitle);
            if (found != IntPtr.Zero)
            {
                GetWindowThreadProcessId(found, out uint pid);
                if (pid == (uint)process.Id)
                {
                    break;
                }
                found = IntPtr.Zero;
            }
            await Task.Delay(150, ct);
        }

        if (found == IntPtr.Zero || _containerHwnd == IntPtr.Zero)
        {
            return false;
        }

        _childHwnd = found;

        // Convert top-level borderless window into WS_CHILD inside our container
        var style = GetWindowLongPtr(_childHwnd, GWL_STYLE).ToInt64();
        style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
        style |= WS_CHILD | WS_VISIBLE;
        SetWindowLongPtr(_childHwnd, GWL_STYLE, new IntPtr(style));

        SetParent(_childHwnd, _containerHwnd);
        ResizeEmbeddedChild();
        ShowWindow(_childHwnd, SW_SHOW);
        return true;
    }

    public void ResizeEmbeddedChild()
    {
        if (_containerHwnd == IntPtr.Zero || _childHwnd == IntPtr.Zero)
        {
            return;
        }

        if (GetClientRect(_containerHwnd, out var rect))
        {
            var width = Math.Max(1, rect.Right - rect.Left);
            var height = Math.Max(1, rect.Bottom - rect.Top);
            MoveWindow(_childHwnd, 0, 0, width, height, true);
        }
    }

    public void FocusEmbeddedChild()
    {
        if (_childHwnd != IntPtr.Zero)
        {
            SetFocus(_childHwnd);
        }
    }

    public static void EnableDarkTitleBar(IntPtr hwnd)
    {
        int useDark = 1;
        DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref useDark, sizeof(int));
    }

    private const int GWL_STYLE = -16;
    private const long WS_CHILD = 0x40000000L;
    private const long WS_VISIBLE = 0x10000000L;
    private const long WS_CLIPCHILDREN = 0x02000000L;
    private const long WS_POPUP = 0x80000000L;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const int SW_SHOW = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int exStyle, string className, string windowName, long style,
        int x, int y, int width, int height,
        IntPtr hwndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int nWidth, int nHeight, bool bRepaint);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
