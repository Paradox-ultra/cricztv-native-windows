using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CricZTV.RuntimeHost.Services;

/// <summary>
/// Intercepts keyboard shortcuts ONLY when the CricZTV host window (or its embedded scrcpy child HWND)
/// is the active Windows foreground window, enabling seamless video player keyboard controls.
/// </summary>
public sealed class ForegroundKeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const uint GA_ROOT = 2;
    private const uint GW_OWNER = 4;

    private readonly IntPtr _rootHwnd;
    private readonly Func<int, bool> _onKeyDown;
    private readonly LowLevelKeyboardProc _proc;
    private IntPtr _hookId;

    public ForegroundKeyboardHook(IntPtr rootHwnd, Func<int, bool> onKeyDown)
    {
        _rootHwnd = rootHwnd;
        _onKeyDown = onKeyDown;
        _proc = HookCallback;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule!;
        _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(curModule.ModuleName), 0);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
        {
            var fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                var root = GetAncestor(fg, GA_ROOT);
                var owner = GetWindow(fg, GW_OWNER);
                if (fg == _rootHwnd || root == _rootHwnd || owner == _rootHwnd)
                {
                    var vkCode = Marshal.ReadInt32(lParam);
                    if (_onKeyDown(vkCode))
                    {
                        return (IntPtr)1;
                    }
                }
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint uCmd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);
}
