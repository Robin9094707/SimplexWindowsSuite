using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Controls;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Pages;

/// <summary>Frei belegbare Tastenkürzel für Sounds, Jingles, Marken, Stummschalten und Aufnahme.</summary>
public sealed partial class StudioPage
{
    private void ApplyHotkeys()
    {
        if (_keys == null) return;
        _keys.Apply(HotkeyDefaults.Effective(_settings.Hotkeys));
        HotkeySummary.Text = HotkeyText();
    }

    private string HotkeyText()
    {
        var active = HotkeyDefaults.Effective(_settings.Hotkeys).Where(b => b.IsAssigned).ToArray();
        if (active.Length == 0) return "Keine Tastenkürzel belegt.";
        var sound = active.FirstOrDefault(b => b.Action == HotkeyAction.Sound && b.Argument == 1);
        var marker = active.FirstOrDefault(b => b.Action == HotkeyAction.Marker);
        string text = string.Join(" · ", new[]
        {
            sound != null ? $"Sound 1: {sound.Gesture}" : null,
            marker != null ? $"Marke: {marker.Gesture}" : null,
            $"{active.Length} Kürzel aktiv",
        }.Where(t => t != null));
        if (_keys?.Failed.Count > 0) text += $" · {_keys.Failed.Count} von anderem Programm belegt";
        return text;
    }

    /// <summary>Gilt systemweit – auch wenn ein anderes Fenster vorne ist.</summary>
    private void OnHotkey(HotkeyBinding binding)
    {
        try
        {
            switch (binding.Action)
            {
                case HotkeyAction.Sound:
                    TriggerSound(binding.Argument);
                    break;
                case HotkeyAction.Marker:
                    AddTakeMarker();
                    break;
                case HotkeyAction.StopSounds:
                    _soundPlayer.StopAll();
                    break;
                case HotkeyAction.ToggleMute:
                    ToggleMute(binding.Argument - 1);
                    break;
                case HotkeyAction.ToggleRecording:
                    if (!Busy && !_checkingLevels) Record_Click(this, new RoutedEventArgs());
                    break;
            }
        }
        catch (Exception ex) { App.MainWindow?.ShowError("Tastenkürzel", ex.Message); }
    }

    private void ToggleMute(int index)
    {
        if (index < 0 || index >= _rows.Count || index >= _settings.ActiveHost.Mics.Count) return;
        var slot = _settings.ActiveHost.Mics[index];
        if (slot.DeviceId == null) return;
        slot.Muted = !slot.Muted;
        _rows[index].Mute.Button.IsChecked = slot.Muted;
        _capture?.Mute(index, slot.Muted);
        SavePreferences();
        App.MainWindow?.ShowMessage(slot.Muted ? "Stumm" : "Mikrofon an", $"{index + 1} · {slot.Name}", InfoBarSeverity.Informational);
    }

    private async void Hotkeys_Click(object sender, RoutedEventArgs e)
    {
        if (_keys == null) return;
        var editor = new HotkeyEditor(_settings.Hotkeys, slot => _settings.Sounds.FirstOrDefault(s => s.Slot == slot)?.Name,
            mic => mic - 1 < _settings.ActiveHost.Mics.Count ? _settings.ActiveHost.Mics[mic - 1].Name : null,
            Recording ? null : new Func<int, Task>(ImportSoundAsync), App.MainWindow!.Hwnd, _keys.Failed);
        // Solange eine Taste aufgenommen wird, dürfen die eigenen Kürzel sie nicht abfangen.
        editor.CaptureStarted += () => _keys.Clear();
        var dialog = new ContentDialog
        {
            Title = "Tastenkürzel & Stream Deck",
            Content = editor,
            PrimaryButtonText = "Speichern", CloseButtonText = "Abbrechen", DefaultButton = ContentDialogButton.None,
        };
        var result = await Ui.ShowDialogAsync(dialog);
        if (result == ContentDialogResult.Primary)
        {
            _settings.Hotkeys = editor.Result.ToList();
            SavePreferences();
        }
        ApplyHotkeys();
        BuildSounds();
        if (result == ContentDialogResult.Primary && _keys.Failed.Count > 0)
            App.MainWindow?.ShowError("Einige Kürzel sind belegt",
                "Diese Kombinationen nutzt bereits ein anderes Programm: " + string.Join(", ", _keys.Failed.Select(f => f.Gesture)));
    }
}
