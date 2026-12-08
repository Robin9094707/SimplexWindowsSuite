using System.Text.Json.Serialization;

namespace SimplexSuite.Core.Podcast;

/// <summary>Was ein Tastenkürzel im Studio auslöst.</summary>
public enum HotkeyAction
{
    /// <summary>Sound vom Soundboard abspielen (Argument = Platz 1–8).</summary>
    Sound,
    /// <summary>Kapitelmarke setzen.</summary>
    Marker,
    /// <summary>Alle laufenden Sounds anhalten.</summary>
    StopSounds,
    /// <summary>Mikrofon stumm/laut schalten (Argument = Mikrofon 1–4).</summary>
    ToggleMute,
    /// <summary>Aufnahme starten oder beenden.</summary>
    ToggleRecording,
}

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Windows = 8,
}

/// <summary>Ein frei belegbares Tastenkürzel. <see cref="Key"/> ist ein Windows-Virtual-Key-Code.</summary>
public sealed class HotkeyBinding
{
    public HotkeyAction Action { get; set; }
    public int Argument { get; set; }
    public HotkeyModifiers Modifiers { get; set; }
    public int Key { get; set; }

    [JsonIgnore] public bool IsAssigned => Key != 0;
    [JsonIgnore] public string Gesture => HotkeyNames.Describe(Modifiers, Key);

    public HotkeyBinding Clone() => (HotkeyBinding)MemberwiseClone();
    public bool SameKey(HotkeyBinding other) => IsAssigned && other.IsAssigned && Key == other.Key && Modifiers == other.Modifiers;
    public bool SameAction(HotkeyBinding other) => Action == other.Action && Argument == other.Argument;
}

/// <summary>Vorschlag für eine komplette Belegung.</summary>
public sealed record HotkeyPreset(string Id, string Name, string Description, Func<IReadOnlyList<HotkeyBinding>> Create)
{
    public override string ToString() => Name;
}

public static class HotkeyNames
{
    public const int SoundSlots = 8, MicSlots = 4;

    public static string ActionName(HotkeyAction action, int argument, Func<int, string?>? soundName = null, Func<int, string?>? micName = null) => action switch
    {
        HotkeyAction.Sound => soundName?.Invoke(argument) is { Length: > 0 } name ? $"Sound {argument} · {name}" : $"Sound {argument}",
        HotkeyAction.Marker => "Kapitelmarke setzen",
        HotkeyAction.StopSounds => "Alle Sounds stoppen",
        HotkeyAction.ToggleMute => micName?.Invoke(argument) is { Length: > 0 } mic ? $"Mikrofon {argument} stumm · {mic}" : $"Mikrofon {argument} stumm/laut",
        HotkeyAction.ToggleRecording => "Aufnahme starten/beenden",
        _ => action.ToString(),
    };

    /// <summary>Alle belegbaren Aktionen in fester Reihenfolge.</summary>
    public static IEnumerable<(HotkeyAction Action, int Argument)> AllActions()
    {
        for (int i = 1; i <= SoundSlots; i++) yield return (HotkeyAction.Sound, i);
        yield return (HotkeyAction.Marker, 0);
        yield return (HotkeyAction.StopSounds, 0);
        for (int i = 1; i <= MicSlots; i++) yield return (HotkeyAction.ToggleMute, i);
        yield return (HotkeyAction.ToggleRecording, 0);
    }

    public static string Describe(HotkeyModifiers modifiers, int key)
    {
        if (key == 0) return "nicht belegt";
        var parts = new List<string>();
        if (modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Strg");
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Umschalt");
        if (modifiers.HasFlag(HotkeyModifiers.Windows)) parts.Add("Win");
        parts.Add(KeyName(key));
        return string.Join(" + ", parts);
    }

    public static string KeyName(int key) => key switch
    {
        >= 0x30 and <= 0x39 => ((char)key).ToString(),
        >= 0x41 and <= 0x5A => ((char)key).ToString(),
        >= 0x60 and <= 0x69 => $"Num {key - 0x60}",
        >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
        0x6A => "Num *", 0x6B => "Num +", 0x6D => "Num −", 0x6E => "Num ,", 0x6F => "Num /",
        0x20 => "Leertaste", 0x0D => "Eingabe", 0x09 => "Tab", 0x08 => "Rücktaste",
        0x21 => "Bild ↑", 0x22 => "Bild ↓", 0x23 => "Ende", 0x24 => "Pos1", 0x2D => "Einfg", 0x2E => "Entf",
        0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓",
        0x13 => "Pause", 0x91 => "Rollen",
        0xBA => "Ü", 0xBB => "+", 0xBC => ",", 0xBD => "-", 0xBE => ".", 0xBF => "#", 0xC0 => "Ö", 0xDB => "ß", 0xDC => "^", 0xDD => "´", 0xDE => "Ä", 0xE2 => "<",
        0xB3 => "Medien ⏯", 0xB2 => "Medien ⏹", 0xB0 => "Medien ⏭", 0xB1 => "Medien ⏮",
        _ => $"Taste {key}",
    };

    /// <summary>Tasten, die allein (ohne Strg/Alt/Win) gefahrlos global belegt werden können.</summary>
    public static bool AllowedWithoutModifier(int key) =>
        key is >= 0x70 and <= 0x87 // F1–F24
        || key is 0x13 or 0x91 // Pause, Rollen
        || key is >= 0xB0 and <= 0xB3; // Medientasten

    /// <summary>Prüft, ob ein Kürzel sinnvoll ist. Gibt eine Begründung zurück, wenn nicht.</summary>
    public static string? Validate(HotkeyModifiers modifiers, int key)
    {
        if (key == 0) return null;
        if (key is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5)
            return "Drücke zusätzlich eine normale Taste.";
        bool strong = modifiers.HasFlag(HotkeyModifiers.Control) || modifiers.HasFlag(HotkeyModifiers.Alt) || modifiers.HasFlag(HotkeyModifiers.Windows);
        if (!strong && !AllowedWithoutModifier(key))
            return "Kürzel gelten in ganz Windows. Nimm Strg oder Alt dazu, damit normales Tippen nicht blockiert wird (F-Tasten und Medientasten gehen auch allein).";
        if (modifiers == HotkeyModifiers.Alt && key == 0x73) return "Alt + F4 schließt Fenster und kann nicht belegt werden.";
        if (modifiers == (HotkeyModifiers.Control | HotkeyModifiers.Alt) && key == 0x2E) return "Strg + Alt + Entf ist für Windows reserviert.";
        return null;
    }
}

public static class HotkeyDefaults
{
    private const HotkeyModifiers CtrlShift = HotkeyModifiers.Control | HotkeyModifiers.Shift;
    private const HotkeyModifiers CtrlAlt = HotkeyModifiers.Control | HotkeyModifiers.Alt;

    public static readonly IReadOnlyList<HotkeyPreset> Presets = new[]
    {
        new HotkeyPreset("streamdeck", "Standard · Strg + Umschalt + Ziffern",
            "Sounds auf Strg + Umschalt + 1 bis 8, Marke auf M, Stopp auf 0 – passt zu Stream Deck und Makro-Tasten.", Standard),
        new HotkeyPreset("numpad", "Ziffernblock · Strg + Num 1–8",
            "Sounds auf dem Ziffernblock, ideal mit separater Zehnertastatur neben der Tastatur.", Numpad),
        new HotkeyPreset("function", "Funktionstasten · F13–F24",
            "Belegt die Zusatz-Funktionstasten, die viele Makro-Pads und das Stream Deck senden – ohne jede Überschneidung.", FunctionKeys),
        new HotkeyPreset("altkeys", "Alt-Taste · Strg + Alt + Ziffern",
            "Wie der Standard, aber mit Strg + Alt – falls andere Programme Strg + Umschalt nutzen.", CtrlAltDigits),
    };

    public static IReadOnlyList<HotkeyBinding> Standard()
    {
        var list = new List<HotkeyBinding>();
        for (int i = 1; i <= HotkeyNames.SoundSlots; i++) list.Add(Bind(HotkeyAction.Sound, i, CtrlShift, 0x30 + i));
        list.Add(Bind(HotkeyAction.Marker, 0, CtrlShift, 0x4D)); // M
        list.Add(Bind(HotkeyAction.StopSounds, 0, CtrlShift, 0x30)); // 0
        for (int i = 1; i <= HotkeyNames.MicSlots; i++) list.Add(Bind(HotkeyAction.ToggleMute, i, CtrlShift, 0x6F + i)); // F1–F4
        list.Add(Bind(HotkeyAction.ToggleRecording, 0, 0, 0));
        return list;
    }

    public static IReadOnlyList<HotkeyBinding> Numpad()
    {
        var list = new List<HotkeyBinding>();
        for (int i = 1; i <= HotkeyNames.SoundSlots; i++) list.Add(Bind(HotkeyAction.Sound, i, HotkeyModifiers.Control, 0x60 + i));
        list.Add(Bind(HotkeyAction.Marker, 0, HotkeyModifiers.Control, 0x6B)); // Num +
        list.Add(Bind(HotkeyAction.StopSounds, 0, HotkeyModifiers.Control, 0x60)); // Num 0
        for (int i = 1; i <= HotkeyNames.MicSlots; i++) list.Add(Bind(HotkeyAction.ToggleMute, i, CtrlShift, 0x60 + i));
        list.Add(Bind(HotkeyAction.ToggleRecording, 0, 0, 0));
        return list;
    }

    public static IReadOnlyList<HotkeyBinding> FunctionKeys()
    {
        var list = new List<HotkeyBinding>();
        for (int i = 1; i <= HotkeyNames.SoundSlots; i++) list.Add(Bind(HotkeyAction.Sound, i, 0, 0x7B + i)); // F13–F20
        list.Add(Bind(HotkeyAction.Marker, 0, 0, 0x84)); // F21
        list.Add(Bind(HotkeyAction.StopSounds, 0, 0, 0x85)); // F22
        for (int i = 1; i <= HotkeyNames.MicSlots; i++) list.Add(Bind(HotkeyAction.ToggleMute, i, HotkeyModifiers.Shift, 0x7B + i)); // Umschalt + F13–F16
        list.Add(Bind(HotkeyAction.ToggleRecording, 0, 0, 0));
        return list;
    }

    public static IReadOnlyList<HotkeyBinding> CtrlAltDigits()
    {
        var list = new List<HotkeyBinding>();
        for (int i = 1; i <= HotkeyNames.SoundSlots; i++) list.Add(Bind(HotkeyAction.Sound, i, CtrlAlt, 0x30 + i));
        list.Add(Bind(HotkeyAction.Marker, 0, CtrlAlt, 0x4D));
        list.Add(Bind(HotkeyAction.StopSounds, 0, CtrlAlt, 0x30));
        for (int i = 1; i <= HotkeyNames.MicSlots; i++) list.Add(Bind(HotkeyAction.ToggleMute, i, CtrlAlt, 0x6F + i));
        list.Add(Bind(HotkeyAction.ToggleRecording, 0, 0, 0));
        return list;
    }

    /// <summary>Gespeicherte Belegung, ergänzt um neue Aktionen; ohne Speicherung die Standardbelegung.</summary>
    public static List<HotkeyBinding> Effective(IReadOnlyList<HotkeyBinding>? saved)
    {
        if (saved == null) return Standard().Select(b => b.Clone()).ToList();
        var result = new List<HotkeyBinding>();
        foreach (var (action, argument) in HotkeyNames.AllActions())
            result.Add(saved.FirstOrDefault(b => b.Action == action && b.Argument == argument)?.Clone()
                ?? new HotkeyBinding { Action = action, Argument = argument });
        return result;
    }

    /// <summary>Gruppen von Aktionen, die dieselbe Taste nutzen.</summary>
    public static IReadOnlyList<IReadOnlyList<HotkeyBinding>> Conflicts(IEnumerable<HotkeyBinding> bindings) =>
        bindings.Where(b => b.IsAssigned).GroupBy(b => (b.Modifiers, b.Key)).Where(g => g.Count() > 1)
            .Select(g => (IReadOnlyList<HotkeyBinding>)g.ToArray()).ToArray();

    private static HotkeyBinding Bind(HotkeyAction action, int argument, HotkeyModifiers modifiers, int key) =>
        new() { Action = action, Argument = argument, Modifiers = modifiers, Key = key };
}
