using System.Runtime.InteropServices;

namespace SimplexSuite.Services;

/// <summary>
/// Symbol im Infobereich der Taskleiste (neben der Uhr) – reines Win32, ohne Zusatzpaket.
/// Ein unsichtbares Nachrichtenfenster auf dem UI-Thread empfängt Klicks und zeigt das Kontextmenü.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 0x51; // WM_APP + n
    private const int WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;
    private static readonly nint HWND_MESSAGE = -3;
    private static int _classCounter;

    private readonly WndProc _proc;
    private readonly nint _window;
    private readonly nint _icon;
    private readonly string _className;
    private readonly List<(string Label, Action Action)> _menu = new();
    private readonly uint _taskbarCreated;
    private NOTIFYICONDATAW _data;
    private bool _added;

    public event Action? Activated;

    public TrayIcon(string iconPath, string tooltip)
    {
        _proc = WindowProc;
        _className = $"LassMalQuatschenTray{Environment.ProcessId}_{Interlocked.Increment(ref _classCounter)}";
        var cls = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = _className,
        };
        if (RegisterClassExW(ref cls) == 0) throw new InvalidOperationException("Infobereich nicht verfügbar.");
        _window = CreateWindowExW(0, _className, "", 0, 0, 0, 0, 0, HWND_MESSAGE, 0, cls.hInstance, 0);
        if (_window == 0) throw new InvalidOperationException("Infobereich nicht verfügbar.");
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        int size = GetSystemMetrics(49); // SM_CXSMICON
        _icon = File.Exists(iconPath) ? LoadImageW(0, iconPath, 1, size, size, 0x10) : 0;
        _data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _window, uID = 1, uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = CallbackMessage, hIcon = _icon, szTip = Trim(tooltip, 127),
            szInfo = "", szInfoTitle = "",
        };
        Add();
    }

    public void AddMenuItem(string label, Action action) => _menu.Add((label, action));
    public void ClearMenu() => _menu.Clear();

    public string Tooltip
    {
        set
        {
            var text = Trim(value, 127);
            if (_data.szTip == text) return;
            _data.szTip = text;
            _data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            Shell_NotifyIconW(NIM_MODIFY, ref _data);
        }
    }

    /// <summary>Windows-Benachrichtigung am Symbol.</summary>
    public void ShowBalloon(string title, string message)
    {
        _data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_INFO;
        _data.szInfoTitle = Trim(title, 63);
        _data.szInfo = Trim(message, 255);
        _data.dwInfoFlags = 1; // NIIF_INFO
        Shell_NotifyIconW(NIM_MODIFY, ref _data);
        _data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
    }

    private void Add()
    {
        _added = Shell_NotifyIconW(NIM_ADD, ref _data);
    }

    private nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        if (message == CallbackMessage)
        {
            int mouse = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouse is WM_LBUTTONUP or WM_LBUTTONDBLCLK) Activated?.Invoke();
            else if (mouse is WM_RBUTTONUP or WM_CONTEXTMENU) ShowMenu();
            return 0;
        }
        if (message == _taskbarCreated && _taskbarCreated != 0)
        {
            Add(); // Explorer wurde neu gestartet
            return 0;
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        if (_menu.Count == 0) { Activated?.Invoke(); return; }
        var menu = CreatePopupMenu();
        try
        {
            for (int i = 0; i < _menu.Count; i++)
            {
                if (_menu[i].Label == "-") AppendMenuW(menu, 0x800, 0, null); // MF_SEPARATOR
                else AppendMenuW(menu, 0, (nuint)(i + 1), _menu[i].Label);
            }
            GetCursorPos(out var point);
            SetForegroundWindow(_window);
            int command = TrackPopupMenu(menu, 0x0100 | 0x0002 | 0x0008, point.X, point.Y, 0, _window, 0); // RETURNCMD | RIGHTBUTTON | BOTTOMALIGN
            if (command > 0 && command <= _menu.Count) _menu[command - 1].Action();
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (_added) Shell_NotifyIconW(NIM_DELETE, ref _data);
        _added = false;
        if (_window != 0) DestroyWindow(_window);
        if (_icon != 0) DestroyIcon(_icon);
        UnregisterClassW(_className, GetModuleHandleW(null));
    }

    private static string Trim(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    private delegate nint WndProc(nint hwnd, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string className, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadImageW(nint instance, string name, uint type, int cx, int cy, uint load);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? module);
}
