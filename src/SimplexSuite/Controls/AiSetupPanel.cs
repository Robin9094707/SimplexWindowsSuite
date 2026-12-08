using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Services;

namespace SimplexSuite.Controls;

/// <summary>Optionalen KI-Anbieter wählen: Anbieter, Schlüssel, Modell, Verbindungstest.</summary>
internal sealed class AiSetupPanel : UserControl
{
    private readonly ComboBox _provider = new() { Header = "Anbieter", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _about = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly HyperlinkButton _getKey = new() { Content = "Kostenlosen Schlüssel holen ↗", Padding = new Thickness(0) };
    private readonly PasswordBox _key = new() { Header = "API-Schlüssel", PlaceholderText = "Schlüssel einfügen" };
    private readonly TextBlock _keyState = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly HyperlinkButton _removeKey = new() { Content = "Gespeicherten Schlüssel entfernen", Padding = new Thickness(0), FontSize = 12 };
    private readonly ComboBox _model = new() { Header = "Modell", IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _loadModels = new() { Content = "Modelle laden", VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Button _test = new() { Content = "Speichern & testen" };
    private readonly TextBlock _testResult = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly CheckBox _auto = new() { Content = "Nach dem Transkribieren Spuren, Aufnahmen und Kapitel automatisch benennen" };
    private readonly StackPanel _details;
    private bool _loading;

    public AiSetupPanel()
    {
        _about.Foreground = _keyState.Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush");
        _provider.Items.Add(new ComboBoxItem { Content = "Aus – keine KI verwenden", Tag = "off" });
        foreach (var provider in PodcastAi.Providers) _provider.Items.Add(new ComboBoxItem { Content = provider.Name, Tag = provider.Id });
        _provider.SelectionChanged += (_, _) => { if (!_loading) ShowProvider(); };
        _loadModels.Click += async (_, _) => await LoadModelsAsync();
        _test.Click += async (_, _) => await TestAsync();
        _removeKey.Click += (_, _) =>
        {
            if (Selected is not { } provider) return;
            try { AiKeys.Delete(provider); }
            catch (Exception ex) { _testResult.Text = "⚠ " + ex.Message; }
            ShowProvider();
            _testResult.Text = "Schlüssel entfernt.";
        };
        _auto.IsChecked = AppSettings.Current.AiAutoName;

        var modelRow = new Grid { ColumnSpacing = 8 };
        modelRow.ColumnDefinitions.Add(new ColumnDefinition());
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_loadModels, 1);
        modelRow.Children.Add(_model);
        modelRow.Children.Add(_loadModels);

        _details = new StackPanel
        {
            Spacing = 10,
            Children = { _about, _getKey, _key, _keyState, _removeKey, modelRow, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _test } }, _testResult, _auto },
        };
        Content = new StackPanel
        {
            Spacing = 12, Width = 480,
            Children =
            {
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = "Ganz optional: Eine Sprach-KI fasst Folgen zusammen, benennt Mikrofonspuren nach den Sprechern, gibt Aufnahmen und Kapiteln Titel " +
                           "und schlägt Folgentitel und Shownotes vor. Gesendet wird nur das Transkript – und nur, wenn du die Funktion startest.",
                },
                _provider, _details,
            },
        };
        _loading = true;
        _provider.SelectedItem = _provider.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == AppSettings.Current.AiProvider) ?? _provider.Items[0];
        _loading = false;
        ShowProvider();
    }

    private AiProvider? Selected => PodcastAi.Find((_provider.SelectedItem as ComboBoxItem)?.Tag as string);

    private void ShowProvider()
    {
        var provider = Selected;
        _details.Visibility = provider == null ? Visibility.Collapsed : Visibility.Visible;
        _testResult.Text = "";
        if (provider == null) return;
        _about.Text = provider.FreeTier;
        _getKey.Visibility = provider.KeyUrl != null ? Visibility.Visible : Visibility.Collapsed;
        if (provider.KeyUrl != null) _getKey.NavigateUri = new Uri(provider.KeyUrl);
        _key.Visibility = _keyState.Visibility = provider.NeedsKey ? Visibility.Visible : Visibility.Collapsed;
        _key.Password = "";
        _removeKey.Visibility = provider.NeedsKey && AiKeys.Exists(provider) ? Visibility.Visible : Visibility.Collapsed;
        _keyState.Text = AiKeys.Exists(provider) ? "Ein Schlüssel ist verschlüsselt im Windows-Benutzerkonto gespeichert. Leer lassen, um ihn zu behalten."
            : "Noch kein Schlüssel gespeichert.";
        _model.Items.Clear();
        var model = PodcastAiService.Model(provider);
        if (model.Length > 0) _model.Items.Add(model);
        if (provider.DefaultModel.Length > 0 && provider.DefaultModel != model) _model.Items.Add(provider.DefaultModel);
        _model.Text = model;
        _model.PlaceholderText = provider.Local ? "Modelle laden und ein installiertes Modell wählen" : provider.DefaultModel;
    }

    /// <summary>Speichert Anbieter, Modell und ggf. den neuen Schlüssel.</summary>
    public void Save()
    {
        var settings = AppSettings.Current;
        var provider = Selected;
        settings.AiProvider = provider?.Id ?? "off";
        settings.AiAutoName = _auto.IsChecked == true;
        if (provider != null)
        {
            var model = (_model.Text ?? _model.SelectedItem as string ?? "").Trim();
            if (model.Length > 0) settings.AiModels[provider.Id] = model;
            if (provider.NeedsKey && _key.Password.Trim().Length > 0) AiKeys.Save(provider, _key.Password);
        }
        settings.Save();
    }

    private async Task LoadModelsAsync()
    {
        if (Selected is not { } provider) return;
        _loadModels.IsEnabled = false;
        _testResult.Text = "Modelle werden geladen …";
        try
        {
            if (provider.NeedsKey && _key.Password.Trim().Length > 0) AiKeys.Save(provider, _key.Password);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var models = await PodcastAiService.ModelsAsync(provider, timeout.Token);
            string current = _model.Text;
            _model.Items.Clear();
            foreach (var model in models) _model.Items.Add(model);
            _model.Text = models.Contains(current) || models.Length == 0 ? current : models.Contains(provider.DefaultModel) ? provider.DefaultModel : models[0];
            _testResult.Text = models.Length == 0 ? "Keine passenden Modelle gefunden." : $"{models.Length} Modelle verfügbar.";
        }
        catch (Exception ex) { _testResult.Text = "⚠ " + Message(ex, provider); }
        finally { _loadModels.IsEnabled = true; }
    }

    private async Task TestAsync()
    {
        if (Selected is not { } provider) return;
        _test.IsEnabled = false;
        _testResult.Text = "Verbindung wird geprüft …";
        try
        {
            Save();
            ShowProvider();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var answer = await PodcastAiService.ChatAsync("Antworte nur mit dem Wort: bereit", false, 20, timeout.Token, provider);
            _testResult.Text = $"✅ {provider.Name} antwortet ({PodcastAiService.Model(provider)}): „{answer.Trim().Trim('.', '"')}“";
        }
        catch (Exception ex) { _testResult.Text = "⚠ " + Message(ex, provider); }
        finally { _test.IsEnabled = true; }
    }

    private static string Message(Exception ex, AiProvider provider) => ex switch
    {
        HttpRequestException { StatusCode: null } when provider.Local => "Ollama läuft nicht. Starte Ollama und lade ein Modell, z. B. „ollama pull llama3.2“.",
        TaskCanceledException or OperationCanceledException => "Keine Antwort in der erwarteten Zeit.",
        _ => ex.Message,
    };
}
