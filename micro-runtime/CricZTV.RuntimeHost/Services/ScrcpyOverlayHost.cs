using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CricZTV.RuntimeHost.Services;

/// <summary>
/// Tracks and synchronizes an owned borderless SDL3 scrcpy viewport window directly over the
/// WPF VideoViewportContainer bounds without cross-process SetParent(WS_CHILD) reparenting.
/// Preserves SDL3 Direct3D11 swapchain stability while integrating cleanly into one Taskbar/Alt+Tab entry.
/// </summary>
public sealed class ScrcpyOverlayHost : IDisposable
{
    private readonly Window _ownerWindow;
    private readonly FrameworkElement _viewportElement;
    private IntPtr _ownerHwnd;
    private IntPtr _viewportHwnd;
    private bool _isHiddenByModal;

    public ScrcpyOverlayHost(Window ownerWindow, FrameworkElement viewportElement)
    {
        _ownerWindow = ownerWindow;
        _viewportElement = viewportElement;
        _ownerHwnd = new WindowInteropHelper(ownerWindow).Handle;
    }

    public IntPtr OwnerHandle => _ownerHwnd;
    public IntPtr ViewportHandle => _viewportHwnd;
    public bool IsAttached => _viewportHwnd != IntPtr.Zero && IsWindow(_viewportHwnd);

    public async Task<bool> AttachProcessWindowAsync(Process process, string expectedTitle, CancellationToken ct)
    {
        if (_ownerHwnd == IntPtr.Zero)
        {
            _ownerHwnd = new WindowInteropHelper(_ownerWindow).EnsureHandle();
        }

        IntPtr found = IntPtr.Zero;
        for (int i = 0; i < 100; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited) return false;

            found = FindWindowForProcess(process.Id, expectedTitle);
            if (found != IntPtr.Zero)
            {
                break;
            }
            await Task.Delay(120, ct);
        }

        if (found == IntPtr.Zero)
        {
            return false;
        }

        _viewportHwnd = found;

        // Leave GWL_STYLE intact so SDL3's Direct3D11 event loop remains rock solid (--window-borderless already removes frame).
        // Set WS_EX_TOOLWINDOW + GWLP_HWNDPARENT owner so scrcpy hides from Taskbar/Alt+Tab and minimizes/restores with CricZ TV.
        var exStyle = GetWindowLongPtr(_viewportHwnd, GWL_EXSTYLE).ToInt64();
        exStyle &= ~WS_EX_APPWINDOW;
        exStyle |= WS_EX_TOOLWINDOW;
        SetWindowLongPtr(_viewportHwnd, GWL_EXSTYLE, new IntPtr(exStyle));

        // Setting GWLP_HWNDPARENT on a top-level window establishes ownership in Win32
        SetWindowLongPtr(_viewportHwnd, GWLP_HWNDPARENT, _ownerHwnd);

        // Apply extended style frame changes and snap to container bounds immediately
        SetWindowPos(_viewportHwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        SyncBounds();
        return true;
    }

    public void SetHiddenByOverlay(bool hidden)
    {
        _isHiddenByModal = hidden;
        SyncBounds();
    }

    public (int X, int Y, int Width, int Height)? GetTargetScreenRect()
    {
        if (!_viewportElement.IsLoaded || !_ownerWindow.IsVisible || _ownerWindow.WindowState == WindowState.Minimized)
        {
            return null;
        }

        var w = _viewportElement.ActualWidth;
        var h = _viewportElement.ActualHeight;
        if (w < 16 || h < 16)
        {
            return null;
        }

        try
        {
            var topLeft = _viewportElement.PointToScreen(new Point(0, 0));
            var bottomRight = _viewportElement.PointToScreen(new Point(w, h));
            int x = (int)Math.Round(topLeft.X);
            int y = (int)Math.Round(topLeft.Y);
            int pxW = Math.Max(16, (int)Math.Round(bottomRight.X - topLeft.X));
            int pxH = Math.Max(16, (int)Math.Round(bottomRight.Y - topLeft.Y));
            return (x, y, pxW, pxH);
        }
        catch
        {
            return null;
        }
    }

    public void SyncBounds()
    {
        if (_viewportHwnd == IntPtr.Zero || !IsWindow(_viewportHwnd))
        {
            return;
        }

        if (_isHiddenByModal || !_ownerWindow.IsVisible || _ownerWindow.WindowState == WindowState.Minimized)
        {
            ShowWindow(_viewportHwnd, SW_HIDE);
            return;
        }

        var rect = GetTargetScreenRect();
        if (rect is null)
        {
            ShowWindow(_viewportHwnd, SW_HIDE);
            return;
        }

        SetWindowPos(
            _viewportHwnd,
            HWND_TOP,
            rect.Value.X,
            rect.Value.Y,
            rect.Value.Width,
            rect.Value.Height,
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public void Detach()
    {
        _viewportHwnd = IntPtr.Zero;
    }

    public void Dispose()
    {
        Detach();
    }

    public static void EnableDarkTitleBar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int useDark = 1;
        DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref useDark, sizeof(int));
    }

    private static IntPtr FindWindowForProcess(int targetPid, string expectedTitle)
    {
        IntPtr match = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != (uint)targetPid)
            {
                return true;
            }

            var buf = new char[256];
            int len = GetWindowText(hwnd, buf, buf.Length);
            var title = len > 0 ? new string(buf, 0, len) : string.Empty;
            if (string.Equals(title, expectedTitle, StringComparison.Ordinal) ||
                title.Contains(expectedTitle, StringComparison.OrdinalIgnoreCase))
            {
                match = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (match == IntPtr.Zero)
        {
            var direct = FindWindow(null, expectedTitle);
            if (direct != IntPtr.Zero)
            {
                GetWindowThreadProcessId(direct, out uint pid);
                if (pid == (uint)targetPid)
                {
                    match = direct;
                }
            }
        }
        return match;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int GWLP_HWNDPARENT = -8;
    private const long WS_CHILD = 0x40000000L;
    private const long WS_VISIBLE = 0x10000000L;
    private const long WS_POPUP = 0x80000000L;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const int SW_HIDE = 0;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_ASYNCWINDOWPOS = 0x4000;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
