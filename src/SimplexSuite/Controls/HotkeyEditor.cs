using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Services;
using Windows.System;
using Windows.UI.Core;

namespace SimplexSuite.Controls;

/// <summary>
/// Tastenkürzel frei belegen: Aktion wählen, Taste drücken, fertig. Mit Standardbelegungen, Konfliktprüfung
/// und direkter Sound-Zuweisung für die Soundboard-Plätze.
/// </summary>
internal sealed class HotkeyEditor : UserControl
{
    private readonly List<HotkeyBinding> _bindings;
    private readonly Func<int, string?> _soundName;
    private readonly Func<int, string?> _micName;
    private readonly Func<int, Task>? _assignSound;
    private readonly nint _window;
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly InfoBar _info = new() { IsClosable = false, IsOpen = false };
    private readonly ComboBox _presets = new() { Header = "Standardbelegung", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = HotkeyDefaults.Presets };
    private readonly TextBlock _presetHint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private HotkeyBinding? _capturing;
    private Button? _captureButton;

    /// <summary>Wird aufgerufen, bevor eine Taste aufgenommen wird – die App gibt dann ihre eigenen Kürzel frei.</summary>
    public event Action? CaptureStarted;

    public HotkeyEditor(IReadOnlyList<HotkeyBinding>? saved, Func<int, string?> soundName, Func<int, string?> micName,
        Func<int, Task>? assignSound, nint window, IReadOnlyList<HotkeyBinding>? failed = null)
    {
        _bindings = HotkeyDefaults.Effective(saved);
        _soundName = soundName;
        _micName = micName;
        _assignSound = assignSound;
        _window = window;
        _presetHint.Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush");

        _presets.SelectionChanged += (_, _) => _presetHint.Text = (_presets.SelectedItem as HotkeyPreset)?.Description ?? "";
        _presets.SelectedIndex = 0;
        var applyPreset = new Button { Content = "Übernehmen", VerticalAlignment = VerticalAlignment.Bottom };
        applyPreset.Click += (_, _) =>
        {
            // Kein zweiter Dialog möglich – stattdessen Hinweis, dass „Abbrechen“ alles verwirft.
            if (_presets.SelectedItem is not HotkeyPreset preset) return;
            var next = HotkeyDefaults.Effective(preset.Create());
            _bindings.Clear();
            _bindings.AddRange(next);
            Build();
            Show(InfoBarSeverity.Success, "Belegung übernommen", $"„{preset.Name}“ ist eingestellt. Zugewiesene Sounds bleiben erhalten. Mit „Abbrechen“ bleibt alles beim Alten.");
        };
        var presetRow = new Grid { ColumnSpacing = 8 };
        presetRow.ColumnDefinitions.Add(new ColumnDefinition());
        presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(applyPreset, 1);
        presetRow.Children.Add(_presets);
        presetRow.Children.Add(applyPreset);

        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
            Text = "Die Kürzel gelten in ganz Windows, auch wenn gerade OBS oder der Browser vorne ist. Klicke auf ein Kürzel und drücke die neue Kombination. " +
                   "Im Stream Deck legst du dafür die Aktion „System → Hotkey“ an.",
        };
        Content = new StackPanel
        {
            Spacing = 10, Width = 560,
            Children = { intro, presetRow, _presetHint, _info, new ScrollViewer { Content = _rows, MaxHeight = 380, Padding = new Thickness(0, 0, 12, 0) } },
        };
        PreviewKeyDown += OnPreviewKeyDown;
        Build();
        if (failed is { Count: > 0 })
            Show(InfoBarSeverity.Warning, "Nicht alle Kürzel aktiv",
                "Diese Kombinationen sind schon von einem anderen Programm belegt: " + string.Join(", ", failed.Select(f => f.Gesture)) + ". Wähle dafür eine andere Taste.");
    }

    public IReadOnlyList<HotkeyBinding> Result => _bindings.Select(b => b.Clone()).ToArray();

    private void Build()
    {
        _rows.Children.Clear();
        string? group = null;
        foreach (var binding in _bindings)
        {
            string heading = binding.Action switch
            {
                HotkeyAction.Sound => "Soundboard & Jingles",
                HotkeyAction.ToggleMute => "Mikrofone",
                _ => "Aktionen",
            };
            if (heading != group)
            {
                group = heading;
                _rows.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, _rows.Children.Count == 0 ? 0 : 8, 0, 0) });
            }
            _rows.Children.Add(Row(binding));
        }
        ShowConflicts();
    }

    private FrameworkElement Row(HotkeyBinding binding)
    {
        var name = new TextBlock
        {
            Text = HotkeyNames.ActionName(binding.Action, binding.Argument, _soundName, _micName),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (binding.Action == HotkeyAction.Sound && _soundName(binding.Argument) == null)
            name.Foreground = Ui.ThemeBrush("TextFillColorTertiaryBrush");
        var key = new Button { Content = binding.Gesture, MinWidth = 190, HorizontalContentAlignment = HorizontalAlignment.Left };
        AutomationName(key, $"Kürzel für {name.Text}: {binding.Gesture}. Zum Ändern klicken.");
        key.Click += (_, _) => BeginCapture(binding, key);
        var clear = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, IsEnabled = binding.IsAssigned };
        ToolTipService.SetToolTip(clear, "Kürzel entfernen");
        clear.Click += (_, _) =>
        {
            binding.Key = 0;
            binding.Modifiers = 0;
            Build();
        };
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(name);
        Grid.SetColumn(key, 1);
        Grid.SetColumn(clear, 2);
        grid.Children.Add(key);
        grid.Children.Add(clear);
        if (binding.Action == HotkeyAction.Sound && _assignSound != null)
        {
            var sound = new Button { Content = new FontIcon { Glyph = "", FontSize = 13 } };
            ToolTipService.SetToolTip(sound, "Sound oder Jingle zuweisen");
            sound.Click += async (_, _) =>
            {
                await _assignSound(binding.Argument);
                Build();
            };
            Grid.SetColumn(sound, 3);
            grid.Children.Add(sound);
        }
        return grid;
    }

    private void BeginCapture(HotkeyBinding binding, Button button)
    {
        if (_captureButton != null) _captureButton.Content = _capturing?.Gesture;
        CaptureStarted?.Invoke();
        _capturing = binding;
        _captureButton = button;
        button.Content = "Taste drücken … (Esc = abbrechen)";
        button.Focus(FocusState.Programmatic);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_capturing == null || _captureButton == null) return;
        e.Handled = true;
        var key = e.Key;
        if (key == VirtualKey.Escape)
        {
            _captureButton.Content = _capturing.Gesture;
            _capturing = null;
            _captureButton = null;
            return;
        }
        // Reine Umschalttasten abwarten, bis die eigentliche Taste kommt.
        if (key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows
            or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftMenu or VirtualKey.RightMenu)
            return;
        var modifiers = HotkeyModifiers.None;
        if (Down(VirtualKey.Control)) modifiers |= HotkeyModifiers.Control;
        if (Down(VirtualKey.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (Down(VirtualKey.Menu)) modifiers |= HotkeyModifiers.Alt;
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) modifiers |= HotkeyModifiers.Windows;
        int code = (int)key;
        if (HotkeyNames.Validate(modifiers, code) is { } problem)
        {
            Show(InfoBarSeverity.Warning, HotkeyNames.Describe(modifiers, code) + " geht nicht", problem);
            return;
        }
        var binding = _capturing;
        _capturing = null;
        _captureButton = null;
        // Gleiche Taste bei einer anderen Aktion? Dort freigeben – so lassen sich Tasten einfach tauschen.
        var other = _bindings.FirstOrDefault(b => !ReferenceEquals(b, binding) && b.IsAssigned && b.Key == code && b.Modifiers == modifiers);
        binding.Key = code;
        binding.Modifiers = modifiers;
        string? message = null;
        if (other != null)
        {
            message = $"{binding.Gesture} war bei „{HotkeyNames.ActionName(other.Action, other.Argument, _soundName, _micName)}“ – dort ist es jetzt frei.";
            other.Key = 0;
            other.Modifiers = 0;
        }
        Build();
        if (!GlobalHotkeys.IsFree(_window, modifiers, code))
            Show(InfoBarSeverity.Warning, "Von einem anderen Programm belegt",
                $"{binding.Gesture} nutzt schon ein anderes Programm (z. B. OBS, Discord oder ein Treiber). Es funktioniert dort weiter, aber nicht hier.");
        else if (message != null) Show(InfoBarSeverity.Informational, "Kürzel verschoben", message);
        else _info.IsOpen = false;
    }

    private static bool Down(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void ShowConflicts()
    {
        var conflicts = HotkeyDefaults.Conflicts(_bindings);
        if (conflicts.Count == 0) return;
        Show(InfoBarSeverity.Error, "Doppelt belegt", string.Join(" · ", conflicts.Select(g => g[0].Gesture)));
    }

    private void Show(InfoBarSeverity severity, string title, string message)
    {
        _info.Severity = severity;
        _info.Title = title;
        _info.Message = message;
        _info.IsOpen = true;
    }

    private static void AutomationName(DependencyObject element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);
}
