using System.Runtime.InteropServices;

namespace SimplexSuite.Services;

internal sealed class StreamDeckKeys : IDisposable
{
    private const uint HotkeyMessage = 0x0312;
    private const uint ModControl = 2, ModShift = 4, ModNoRepeat = 0x4000;
    private const uint SubclassId = 8120;
    private const int BaseId = 820;
    public const int MarkerKey = 9;
    private readonly nint _window;
    private readonly SubclassProcedure _proc;
    private readonly Action<int> _pressed;
    private readonly List<int> _registered = new();

    public StreamDeckKeys(nint window, Action<int> pressed)
    {
        _window = window;
        _pressed = pressed;
        _proc = WindowMessage;
        if (!SetWindowSubclass(window, _proc, SubclassId, 0)) return;
        for (int key = 1; key <= 8; key++)
            if (RegisterHotKey(window, BaseId + key, ModControl | ModShift | ModNoRepeat, (uint)(0x30 + key)))
                _registered.Add(key);
        // Strg + Umschalt + M setzt eine Kapitelmarke.
        if (RegisterHotKey(window, BaseId + MarkerKey, ModControl | ModShift | ModNoRepeat, 0x4D))
            _registered.Add(MarkerKey);
    }

    public IReadOnlyList<int> Available => _registered;

    private nint WindowMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == HotkeyMessage && wParam > BaseId && wParam <= BaseId + MarkerKey)
        {
            _pressed((int)wParam - BaseId);
            return 0;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        foreach (int key in _registered) UnregisterHotKey(_window, BaseId + key);
        _registered.Clear();
        RemoveWindowSubclass(_window, _proc, SubclassId);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProcedure(nint hwnd, uint msg, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProcedure proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProcedure proc, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
