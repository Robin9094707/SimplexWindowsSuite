using System.Runtime.InteropServices;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Services;

/// <summary>
/// Registriert die frei belegten Tastenkürzel systemweit (RegisterHotKey), damit sie auch während der Aufnahme
/// aus OBS, dem Browser oder vom Stream Deck heraus funktionieren.
/// </summary>
internal sealed class GlobalHotkeys : IDisposable
{
    private const uint HotkeyMessage = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const uint SubclassId = 8121;
    private const int BaseId = 0x3100;
    private readonly nint _window;
    private readonly SubclassProcedure _proc;
    private readonly Action<HotkeyBinding> _pressed;
    private readonly Dictionary<int, HotkeyBinding> _registered = new();
    private readonly List<HotkeyBinding> _failed = new();
    private bool _subclassed;

    public GlobalHotkeys(nint window, Action<HotkeyBinding> pressed)
    {
        _window = window;
        _pressed = pressed;
        _proc = WindowMessage;
        _subclassed = SetWindowSubclass(window, _proc, SubclassId, 0);
    }

    /// <summary>Kürzel, die Windows nicht vergeben hat (meist von einem anderen Programm belegt).</summary>
    public IReadOnlyList<HotkeyBinding> Failed => _failed;
    public IReadOnlyCollection<HotkeyBinding> Active => _registered.Values;

    /// <summary>Ersetzt alle registrierten Kürzel.</summary>
    public void Apply(IEnumerable<HotkeyBinding> bindings)
    {
        Clear();
        if (!_subclassed) return;
        int id = BaseId;
        foreach (var binding in bindings.Where(b => b.IsAssigned))
        {
            if (_registered.Values.Any(b => b.SameKey(binding))) { _failed.Add(binding); continue; }
            id++;
            if (RegisterHotKey(_window, id, (uint)binding.Modifiers | ModNoRepeat, (uint)binding.Key))
                _registered[id] = binding.Clone();
            else _failed.Add(binding);
        }
    }

    /// <summary>Gibt alle Kürzel frei, z. B. solange der Kürzel-Editor eine neue Taste aufnimmt.</summary>
    public void Clear()
    {
        foreach (int id in _registered.Keys) UnregisterHotKey(_window, id);
        _registered.Clear();
        _failed.Clear();
    }

    /// <summary>Prüft, ob Windows ein Kürzel gerade vergeben würde.</summary>
    public static bool IsFree(nint window, HotkeyModifiers modifiers, int key)
    {
        const int probe = 0x3FFF;
        if (!RegisterHotKey(window, probe, (uint)modifiers | ModNoRepeat, (uint)key)) return false;
        UnregisterHotKey(window, probe);
        return true;
    }

    private nint WindowMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == HotkeyMessage && _registered.TryGetValue((int)wParam, out var binding))
        {
            _pressed(binding);
            return 0;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        Clear();
        if (_subclassed) RemoveWindowSubclass(_window, _proc, SubclassId);
        _subclassed = false;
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
