using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

/// <summary>Mikrofonprofile verwalten und Einstellungen aus dem Einrichtungsassistenten übernehmen.</summary>
public sealed partial class StudioPage
{
    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (Recording || Busy) return;
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Func<Task> action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            item.Click += async (_, _) =>
            {
                try { await action(); }
                catch (Exception ex) { Ui.Error("Profil", ex); }
            };
            menu.Items.Add(item);
        }
        var active = _settings.ActiveHost;
        Add("Neues Profil …", "", NewProfileAsync);
        Add($"„{active.Name}“ umbenennen …", "", () => RenameProfileAsync(active));
        Add($"„{active.Name}“ duplizieren", "", () => { DuplicateProfile(active); return Task.CompletedTask; });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add($"„{active.Name}“ löschen …", "", () => DeleteProfileAsync(active));
        menu.ShowAt((FrameworkElement)sender);
    }

    private async Task NewProfileAsync()
    {
        string? name = (await Ui.InputAsync("Neues Profil", "Name, z. B. „Studio zu zweit“ oder „Unterwegs“"))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var profile = new HostProfile { Name = UniqueProfileName(name) };
        _settings.Hosts.Add(profile);
        _settings.HostId = profile.Id;
        SavePreferences();
        ShowProfiles();
    }

    private async Task RenameProfileAsync(HostProfile profile)
    {
        string? name = (await Ui.InputAsync("Profil umbenennen", "Neuer Name", profile.Name))?.Trim();
        if (string.IsNullOrEmpty(name) || name == profile.Name) return;
        profile.Name = UniqueProfileName(name, profile);
        SavePreferences();
        ShowProfiles();
    }

    private void DuplicateProfile(HostProfile profile)
    {
        var copy = new HostProfile
        {
            Name = UniqueProfileName(profile.Name + " (Kopie)"),
            Mics = profile.Mics.Select(m => new MicrophoneSlot { DeviceId = m.DeviceId, Name = m.Name, Muted = m.Muted, ExcludeFromTranscription = m.ExcludeFromTranscription }).ToList(),
        };
        _settings.Hosts.Add(copy);
        _settings.HostId = copy.Id;
        SavePreferences();
        ShowProfiles();
    }

    /// <summary>Löscht ein Profil. Das letzte Profil wird stattdessen auf leere Mikrofone zurückgesetzt.</summary>
    private async Task DeleteProfileAsync(HostProfile profile)
    {
        bool last = _settings.Hosts.Count <= 1;
        string message = last
            ? $"„{profile.Name}“ ist das einzige Profil. Es wird auf vier leere Mikrofonplätze zurückgesetzt."
            : $"„{profile.Name}“ mit Mikrofonzuordnung und Sprechernamen wird entfernt. Aufnahmen und Folgen bleiben erhalten.";
        if (!await Ui.ConfirmAsync(last ? "Profil zurücksetzen?" : "Profil löschen?", message, last ? "Zurücksetzen" : "Löschen")) return;
        _settings.Hosts.Remove(profile);
        if (_settings.Hosts.Count == 0) _settings.Hosts.Add(new HostProfile());
        _settings.HostId = _settings.Hosts[0].Id;
        SavePreferences();
        ShowProfiles();
    }

    private string UniqueProfileName(string name, HostProfile? except = null)
    {
        string candidate = name;
        for (int i = 2; _settings.Hosts.Any(h => h != except && string.Equals(h.Name, candidate, StringComparison.CurrentCultureIgnoreCase)); i++)
            candidate = $"{name} {i}";
        return candidate;
    }

    /// <summary>Profile, Tastenkürzel, Soundboard und Studio-Optionen auf Anfang – Projekte und Folgen bleiben.</summary>
    internal void ResetStudioPreferences()
    {
        if (Recording || Busy) return;
        var fresh = new PodcastPreferences { Shows = _settings.Shows, LastProject = _settings.LastProject };
        fresh.Hosts.Add(new HostProfile());
        fresh.HostId = fresh.Hosts[0].Id;
        _settings = fresh;
        SavePreferences();
    }

    // ------------------------------------------------------------------ Einrichtungsassistent

    internal IReadOnlyList<StudioDevice> AvailableMicrophones()
    {
        try { return PodcastCapture.Microphones(); }
        catch { return _microphones; }
    }

    internal HostProfile ActiveProfile => _settings.ActiveHost;

    /// <summary>Übernimmt Profilname, Mikrofone und Sprechernamen aus dem Assistenten.</summary>
    internal void ApplyOnboardingProfile(string profileName, IReadOnlyList<(string? Device, string Name)> mics)
    {
        if (Recording || Busy) return;
        var profile = _settings.ActiveHost;
        profile.Name = string.IsNullOrWhiteSpace(profileName) ? profile.Name : profileName.Trim();
        for (int i = 0; i < profile.Mics.Count; i++)
        {
            var (device, name) = i < mics.Count ? mics[i] : (null, $"Mikrofon {i + 1}");
            profile.Mics[i].DeviceId = string.IsNullOrEmpty(device) ? null : device;
            profile.Mics[i].Name = string.IsNullOrWhiteSpace(name) ? $"Mikrofon {i + 1}" : name.Trim();
        }
        SavePreferences();
        ShowProfiles();
    }

    /// <summary>Legt ein Projekt (Sendung) ohne Dialog an – optional mit Cover.</summary>
    internal PodcastShow CreateShowQuick(string name, string description, string? cover)
    {
        var show = new PodcastShow { Name = name.Trim(), Description = description.Trim() };
        show.Template.Podcast = show.Name;
        if (!string.IsNullOrEmpty(cover) && File.Exists(cover))
        {
            var directory = Directory.CreateDirectory(Store.ShowDirectory(show.Id)).FullName;
            var target = Path.Combine(directory, "cover" + Path.GetExtension(cover).ToLowerInvariant());
            File.Copy(cover, target, true);
            show.CoverPath = target;
        }
        _settings.Shows.Add(show);
        try { Store.SavePreferences(_settings); }
        catch { _settings.Shows.Remove(show); throw; }
        RefreshProjectList();
        return show;
    }

    /// <summary>Legt die erste Folge an und wählt sie im Studio aus.</summary>
    internal void CreateEpisodeQuick(string title, Guid? show)
    {
        var created = new PodcastProject
        {
            Name = title, Host = _settings.ActiveHost.Name, ShowId = show, SortIndex = NextSortIndex(show),
            Episode = new EpisodeMetadata { Title = title, Episode = 1 },
            LiveTranscriptMode = DefaultLiveMode(), FinalTranscriptProvider = "off",
        };
        Store.Save(created);
        Project = created;
        _settings.LastProject = created.Id;
        SavePreferences();
        RefreshProjectList();
        ShowSavedLiveSpeech();
    }
}
