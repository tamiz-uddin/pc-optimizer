using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PCOptimizer.Core.Diagnostics;

namespace PCOptimizer.App.Services;

/// <summary>
/// Notification-area icon owned by a hidden top-level window (not HWND_MESSAGE, because
/// message-only windows do not receive the broadcast TaskbarCreated message when explorer.exe
/// restarts), so it keeps working after the XAML window is closed.
/// </summary>
public sealed unsafe partial class TrayIcon : IDisposable
{
    private const uint WM_APP_TRAY = 0x8000 + 1;
    private const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B, WM_LBUTTONDBLCLK = 0x0203;
    private const uint NIM_ADD = 0, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private const int CmdOpen = 1, CmdExit = 2;

    private static TrayIcon? _current;
    private static uint _taskbarCreated;

    private readonly Action _open;
    private readonly Action _exit;
    private readonly nint _hwnd;
    private readonly nint _icon;
    private bool _added;

    public TrayIcon(Action open, Action exit)
    {
        _open = open;
        _exit = exit;
        _current = this;
        nint instance = GetModuleHandleW(null);

        fixed (char* className = "PCOptimizer.TrayWindow")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&WndProc,
                hInstance = instance,
                lpszClassName = (nint)className,
            };
            RegisterClassExW(&wc);
            // Hidden top-level window (parent = 0, never shown) so broadcast messages like TaskbarCreated arrive.
            _hwnd = CreateWindowExW(0, className, className, 0, 0, 0, 0, 0, 0, 0, instance, 0);
        }

        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        _icon = LoadImageW(0, iconPath, 1 /* IMAGE_ICON */, 16, 16, 0x10 /* LR_LOADFROMFILE */);
        Add();
    }

    private void Add()
    {
        if (_hwnd == 0) return;
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = WM_APP_TRAY;
        data.hIcon = _icon;
        "PC Optimizer".AsSpan().CopyTo(new Span<char>(data.szTip, 128));
        _added = Shell_NotifyIconW(NIM_ADD, &data) != 0;
    }

    private NOTIFYICONDATAW NewData() => new() { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = _hwnd, uID = 1 };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            var self = _current;
            if (self is not null)
            {
                if (msg == WM_APP_TRAY)
                {
                    uint mouse = (uint)(lParam & 0xFFFF);
                    if (mouse is WM_LBUTTONUP or WM_LBUTTONDBLCLK) self._open();
                    else if (mouse is WM_RBUTTONUP or WM_CONTEXTMENU) self.ShowMenu();
                    return 0;
                }
                if (msg == _taskbarCreated && _taskbarCreated != 0)
                {
                    self.Add(); // Explorer restarted
                    return 0;
                }
            }
        }
        catch (Exception e)
        {
            Log.Error("Tray WndProc error", e);
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        nint menu = CreatePopupMenu();
        AppendMenuW(menu, 0, CmdOpen, "Open PC Optimizer");
        AppendMenuW(menu, 0x800 /* MF_SEPARATOR */, 0, null);
        AppendMenuW(menu, 0, CmdExit, "Exit");
        GetCursorPos(out POINT pt);
        SetForegroundWindow(_hwnd); // required so the menu closes when clicking elsewhere
        int cmd = TrackPopupMenu(menu, 0x0100 /* TPM_RETURNCMD */ | 0x0002 /* TPM_RIGHTBUTTON */, pt.X, pt.Y, 0, _hwnd, 0);
        PostMessageW(_hwnd, 0 /* WM_NULL */, 0, 0); // ensures subsequent menu invocations dismiss cleanly
        DestroyMenu(menu);
        if (cmd == CmdOpen) _open();
        else if (cmd == CmdExit) _exit();
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = NewData();
            Shell_NotifyIconW(NIM_DELETE, &data);
            _added = false;
        }
        if (_hwnd != 0) DestroyWindow(_hwnd);
        if (_icon != 0) DestroyIcon(_icon);
        if (_current == this) _current = null;
    }

    // ---- Interop ----

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public nint lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground, lpszMenuName, lpszClassName, hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState, dwStateMask;
        public fixed char szInfo[256];
        public uint uTimeoutOrVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    [LibraryImport("user32.dll")]
    private static partial ushort RegisterClassExW(WNDCLASSEXW* wc);

    [LibraryImport("user32.dll")]
    private static partial nint CreateWindowExW(uint exStyle, char* className, char* windowName, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadImageW(nint instance, string name, uint type, int cx, int cy, uint load);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    [LibraryImport("shell32.dll")]
    private static partial int Shell_NotifyIconW(uint message, NOTIFYICONDATAW* data);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint menu, uint flags, nint id, string? text);

    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT pt);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
