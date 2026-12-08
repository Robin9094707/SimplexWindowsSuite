# Lass mal quatschen Podcast

Das Podcast-Studio für die Lebenshilfe Duisburg. Windows 10 (ab 1809) und Windows 11, x64.

## Start

Unter [Releases](https://github.com/Robin9094707/SimplexWindowsSuite/releases) gibt es zwei Wege: **`LassMalQuatschen-Setup-…-x64.exe`** installiert die App ohne Administratorrechte mit Startmenü- und Desktop-Verknüpfung (Deinstallation über Windows-Einstellungen, Podcasts bleiben erhalten). Oder die Datei `LassMalQuatschen-Portable-…-x64.exe` herunterladen und öffnen. Die EXE entpackt beim ersten Start ihre Laufzeit in das Benutzerverzeichnis. Administratorrechte sind nicht erforderlich. Alternativ die ZIP entpacken und darin `LassMalQuatschenPodcast.exe` öffnen.

Entwicklungsstände baut [GitHub Actions](https://github.com/Robin9094707/SimplexWindowsSuite/actions). Unter einem erfolgreichen Lauf liegt das Artefakt **LassMalQuatschen-Windows-x64**. **Einstellungen → Nach Updates suchen** prüft veröffentlichte Releases. Öffne eine neue EXE nach dem Schließen des laufenden Studios.

## Aufnahme

1. Im Bereich **Aufnahme** ein Projekt wählen oder eine neue Folge anlegen.
2. Bis zu vier Windows-Mikrofone auswählen, mit **Soundcheck** einpegeln, Sprecher eintragen und bei Bedarf ein Moderationsprofil anlegen. Windows-Geräte-IDs werden gespeichert. Bei einem geänderten Treiber oder USB-Anschluss kann Windows eine neue Geräte-ID vergeben.
3. Für Video bis zu zwei DirectShow-Kameras auswählen. **Sparsam** rendert bis 720p bei 24 Bildern pro Sekunde, **Hoch** bis 1080p bei 30 Bildern pro Sekunde. Die Hardware bestimmt die erreichbare Qualität.
4. **Aufnahme starten**. Beim Anhalten wird der Take gespeichert. **Aufnahme fortsetzen** hängt weitere Takes an die Folge an. Windows verhindert den automatischen Standby und schaltet das Display während der Aufnahme nicht automatisch ab.

Mikrofone landen separat als Mono-WAV mit 48 kHz und 24 Bit (wahlweise 16 Bit). Die Anwendung schreibt laufend auf die Festplatte. Im Schnitt kann man Clips und Spuren einzeln bearbeiten. **Stimme klarer machen** verwendet Rauschminderung, Hochpass, EQ und Kompression. **Übersprechen reduzieren** vergleicht den Pegel der Mikrofone eines Takes und senkt schwächere, zugleich aktive Mikrofone ab. Bei leisen oder gleichzeitigen Sprechern kann das Ergebnis abweichen. Die Rohdateien bleiben erhalten.

### OBS und Soundboard

**OBS-Datei importieren** extrahiert jede Audiospur in eine eigene Datei. Das Bild kann separat mit übernommen werden. Wenn OBS eine fertige Mischung und einzelne Mikrofonspuren aufgezeichnet hat, im Schnitt die Mischung oder die Einzelspuren stummschalten, damit sie sich nicht doppeln.

Die bis zu acht Soundboard-Slots lassen sich mit einer Datei belegen. Im Stream Deck je Slot die Aktion **System → Hotkey** mit `Strg + Umschalt + 1` bis `8` anlegen. Jeder Tastendruck während der Aufnahme erzeugt einen verschiebbaren und löschbaren Soundclip. Für Live-Monitoring Kopfhörer nutzen.

## Schnitt, Transkript und Export

- Clips ziehen, an den Rändern trimmen oder am Abspielkopf teilen. **Bereich schneiden** entfernt einen Zeitraum synchron auf allen Spuren und setzt kurze Audioblenden. Lautstärke, Stummschaltung, Blenden und Stimmfilter sind pro Clip einstellbar. Video unterstützt mehrere Bildspuren, Titel und Bildkorrekturen.
- **Sprecher aus einem Clip aufteilen** erkennt Sprecherwechsel lokal und verteilt die Sprechabschnitte auf benannte Spuren. Bei gleichzeitigem Sprechen bleiben Stimmen im gleichen Ausschnitt hörbar.
- **Transkript** erstellt mit einem unter **Einstellungen** geladenen Sprachmodell (Parakeet v3 oder Whisper) Texte pro Mikrofon oder importierter Spur. **Parakeet v3** ist schnell und sehr genau. Für ältere PCs ist **Small** ein guter Einstieg. Sprecher können im Clip-Inspektor benannt werden. TXT, SRT und WebVTT stehen als Ausgabe zur Verfügung.
- Audioexport als MP3, WAV (24 Bit), FLAC oder M4A. **Spotify · MP3** nutzt 320 kbit/s und eine Lautheitsnormalisierung mit dem Zielwert −16 LUFS Stereo. MP4 ist für Videopodcasts verfügbar. **Spur einzeln exportieren** erzeugt eine WAV mit dem Zeitraster der vollständigen Folge.

## Projektdaten und Build

Projekte, Profile und Audio bleiben auf dem PC. Im Studio öffnet **Projektordner** den Speicherort. Gelöschte Projekte werden nach Bestätigung in **Gelöschte Projekte** verschoben. Spracherkennung verarbeitet die Aufnahmen auf dem PC. Der Modell-Download sowie die Update-Prüfung benötigen Internet.

Der Windows-Workflow baut die App inklusive .NET, Windows App SDK, FFmpeg und Whisper-Laufzeit. Der Standardbranch und Versions-Tags `v2.x.y` veröffentlichen EXE und ZIP nach erfolgreichem Build. Die FFmpeg-Binärdateien stammen aus BtbN (ersatzweise Gyan Essentials). Lizenzinformationen liegen im ausgelieferten FFmpeg-Ordner. Parakeet TDT 0.6B v3 stammt von NVIDIA und steht unter CC BY 4.0. Die sherpa-onnx-Konvertierung kommt von k2-fsa. Whisper-Modelle stehen unter MIT, Silero VAD unter MIT.

```powershell
dotnet test tests/SimplexSuite.Core.Tests -c Release
dotnet publish src/SimplexSuite/SimplexSuite.csproj -c Release -r win-x64 -p:Platform=x64 --self-contained true
```


## Präzisionsschnitt und Wort-Untertitel

Wähle einen Clip und klicke **Clip-Zoom**. Ziehe die Ränder zum Kürzen oder nutze die genauen Werte im Clip-Inspektor. Halte die Umschalttaste und ziehe über die Timeline, um einen Bereich zu markieren. **Bereich schneiden** öffnet die genaue Zeit und die Blendenlänge. **Entf** fragt vor dem Entfernen nach. Beim Ziehen dürfen sich Clips überlappen, damit keine bestehenden Takes verschwinden.

In **Schnitt & Export → Podcast-Übersicht** folgt die Wortmarkierung dem Abspielkopf. Wähle eine Zeile und dann ein Wort aus. Umschalt + Klick erweitert die Auswahl auf weitere Wörter. **Wörter schneiden** entfernt nach Bestätigung denselben Zeitraum auf allen Spuren. **Video-Untertitel** blendet beim Abspielen und beim Videoexport den Satz ein und hebt das gesprochene Wort farbig hervor. Dafür wird ein lokales Transkript mit Wort-Zeitmarken verwendet.

## Live-Transkript und optionale OpenAI-Verbindung

Unter **Aufnahme → Transkription & OpenAI für dieses Projekt** lässt sich ein lokales Live-Transkript mit Tiny oder Base oder OpenAI-Live auswählen. Beide zeigen Ergebnisse abschnittsweise, die genaue lokale Transkription kann nach dem Speichern der Aufnahme automatisch starten. Die Auswahl gilt pro Folge. Die lokale Erkennung und die Soundaufnahme laufen auf dem PC. Wenn Live im Rückstand ist, kann die Vorschau Abschnitte auslassen, die in der gespeicherten Aufnahme für das finale Transkript erhalten bleiben.

Für OpenAI den Schlüssel unter **Einstellungen** hinterlegen und die Folge freigeben. Windows DPAPI verschlüsselt den Schlüssel für das aktuelle Benutzerkonto. Der Live-Modus sendet nur in ausdrücklich dafür eingestellten Folgen kurze Audioabschnitte pro Mikrofon an `gpt-4o-mini-transcribe`. GPT-6 Luna erstellt vorläufige oder abschließende Markdown-Zusammenfassungen aus dem Transkript mit Sprecherbezeichnungen und Zeitmarken. Beim optionalen automatischen Zwischenstand ist der Abstand ungefähr drei Minuten. API-Nutzung wird separat abgerechnet.

Einzelne Whisper-Modelle lassen sich in den Einstellungen entfernen und erneut laden. Heruntergeladene MB und MB/s stehen neben dem Fortschrittsbalken. Projekt- und Transkriptdateien bleiben beim Update am bisherigen Speicherort.

## Neu in 2.7

- **Einrichtungsassistent beim ersten Start:** Der PC wird kurz vermessen. Passende Sprachmodelle werden vorgeschlagen und geladen. Danach richtest du Mikrofone und Sprechernamen ein, dein Podcast-Projekt mit Cover und optional die erste Folge. Unter *Einstellungen* lässt er sich jederzeit erneut starten.
- **PC prüfen & Modelle empfehlen:** Arbeitsspeicher, Prozessorkerne und eine kurze Rechenprobe bestimmen das beste Modell für fertige Transkripte und für das Live-Mitschreiben. Dazu kommt eine Zeitschätzung pro Stunde Podcast.
- **Transkribieren:** Ein eigener Bereich für beliebige Audio- und Videodateien, auch für alte, schon fertige Podcasts. Die Transkription läuft komplett lokal, erkennt optional verschiedene Stimmen und zeigt den Text live wie Liedtexte. Danach kannst du exportieren, kopieren oder die Datei als Folge im Schnitt weiterbearbeiten.
- **Transkript-Export:** Word (.docx), Text, Markdown, SRT, WebVTT, LRC und Podcasting-2.0-JSON. Wählbar sind die Layouts Protokoll, Fließtext oder Zeilen mit Uhrzeit, jeweils mit oder ohne Sprecher. Es gibt eine Vorschau, und alles lässt sich direkt in die Zwischenablage kopieren.
- **Export mit Untertiteln:** MP4, MOV, M4A, MKV und WebM bekommen die Untertitel als abschaltbare Spur. MP3 bekommt den Text als Lyrics. Zusätzlich werden SRT-, VTT- und LRC-Dateien neben dem Export abgelegt.
- **Studio-Bühne (F11):** eine Vollbildansicht mit großen Mikrofonkacheln, die zeigen, wer gerade spricht. Dazu kommen Aufnahmezeit und Live-Text im Lyrics-Stil. Die Startseite des Studios hat einen neuen Kopfbereich mit Cover und Animationen.
- **Mikrofonprofile verwalten:** Profile lassen sich anlegen, umbenennen, duplizieren und löschen. In den Einstellungen gibt es außerdem *Einstellungen zurücksetzen*. Gespeicherte KI-Schlüssel und Sprachmodelle können jederzeit entfernt werden.
- Neue Folgen schreiben standardmäßig live mit, sobald ein lokales Live-Modell installiert ist (Standard: Base).

## Neu in 2.6

- **Projekte und Folgen**: Ein Projekt (z. B. „Lass mal quatschen Podcast“) bündelt beliebig viele Folgen mit Cover, Metadaten-Vorlage und Standard-Jingles. Folgen lassen sich benennen, nach Nummer, Hand, Datum, Name oder Länge sortieren, zwischen Projekten verschieben und nur mit Bestätigungswort löschen. Die Schnittfläche merkt sich Position und Zoom.
- **Intro & Outro je Projekt**: Jingles werden automatisch an Anfang und Ende jeder Folge gesetzt – mit Lautstärke, Ein-/Ausblenden, Überlappung und optionalem Leiserwerden unter der Stimme. Im Schnitt unter **Intro & Outro** je Folge anpassbar.
- **Tastenkürzel**: Sounds, Jingles, Marken, Stummschalten, „alle Sounds stoppen“ und Aufnahme starten/stoppen frei belegen – auch während der Aufnahme systemweit. Fertige Belegungen für Stream Deck, Ziffernblock, F13–F24 und Alt-Tasten.
- **Mikrofon-Assistent**: Geführter Test (Stille + Vorlesen) prüft Grundrauschen, Brummen, Rauschunterdrückung, Pegel, Übersteuern, Bassanteil, Bandbreite und gibt eine Note mit konkreten Tipps.
- **Optionale KI (meist kostenlos)**: Google Gemini, Groq, Mistral, OpenRouter, Cerebras, lokales Ollama oder OpenAI. Fasst Folgen zusammen, benennt Spuren nach Sprechern, gibt Aufnahmen und Kapiteln Titel und schlägt Titel und Shownotes vor. Alles nur auf Knopfdruck, Vorschläge vor dem Übernehmen prüfbar. Einrichtung unter **Einstellungen → KI-Assistent**.
- **Installer**: Neben Portable-EXE und ZIP gibt es jetzt ein Setup. Updates aus der App heraus funktionieren in beiden Varianten.

## Neu in 2.5

- **Transkription mit Live-Fortschritt**: Prozent, Restzeit, Tempo (z. B. „4,2× schneller als Echtzeit“), aktuelle Spur und die gerade erkannten Sätze mit Zeitstempel.
- **Transkription im Hintergrund**: Im Schnitt läuft die Transkription nebenher, man kann weiter bearbeiten. Mehrere Aufträge werden nacheinander abgearbeitet. Auch die Endfassung nach einer Aufnahme blockiert das Studio nicht mehr.
- **Im Infobereich weiterlaufen**: Wird das Fenster während einer Aufnahme, Transkription oder eines Exports geschlossen, läuft alles weiter.
  - Ein Symbol neben der Uhr führt zurück ins Studio.
  - Ein kleines Bild-in-Bild-Fenster bleibt immer im Vordergrund. Es zeigt Aufnahmezeit, Pegel, wer gerade spricht und den Transkriptionsfortschritt.
  - Dort gibt es „Stoppen & speichern“ und „Kapitelmarke“.
  - Ist alles fertig, beendet sich das Programm von selbst.
- **Absturzsicherung**:
  - Während der Aufnahme schreibt das Studio ein Protokoll. Die WAV-Dateien werden alle 2 Sekunden gesichert.
  - Endet das Programm unerwartet (Absturz, Task-Manager, Stromausfall), wird die Aufnahme beim nächsten Start repariert und automatisch in die Timeline übernommen.
  - Lokale Transkriptionen setzen an der unterbrochenen Stelle fort.
- **Metadaten & Cover beim Export**:
  - Unterstützte Angaben: Titel, Folgen- und Staffelnummer, Podcastname, Sprecher, Genre, Jahr, Beschreibung, Copyright, Herausgeber und Webseite.
  - Wird als ID3-Tags in MP3 bzw. als MP4-Metadaten in MP4/M4A geschrieben, Kapitel inklusive.
  - Cover lassen sich direkt quadratisch zuschneiden und werden als JPEG mit 1400–3000 px eingebettet.
  - Eine Vorlage für die ganze Sendung merkt sich Podcastname, Cover und Genre.
- **Neue Projektübersicht** (Navigation → Projekte):
  - Folgen als Karten mit Cover, Suche, Ordnern und Sortierung.
  - Status-Abzeichen für Transkript, Notizen, Video und Export.
  - Live-Fortschritt laufender Transkriptionen.
  - Player mit Audiokurve, in die man zum Springen klicken kann.
- **Pausen & Füllwörter**: Kürzt lange Sprechpausen und entfernt „äh“ und „ähm“ anhand des Transkripts, wie in Descript. Geschnitten wird nur, wo niemand sonst spricht, und alles ist mit Strg + Z rückgängig zu machen.

## Neu in 2.4

- **Audio-Podcast ist Standard**: Im Studio wählst du unter „Podcast-Art“ zwischen 🎙 Audio-Podcast (nur Mikrofone) und 🎥 Videopodcast (zusätzlich bis zu zwei Kameras).
- **Timeline ohne Versatz**: Spurköpfe, Lineal und Clips stehen exakt auf gleicher Höhe, auch bei wenigen Spuren und beim Ändern der Fenstergröße.
- **Spuren wie im Schnittprogramm**: In der Timeline-Leiste gibt es jetzt „Spur hinzufügen“ für Audio-, Video- und Textspuren und einen direkten „Kapitel“-Knopf.
- **Datenordner und Sicherungen** (Einstellungen → Datenspeicherung & Sicherungen):
  - Den Datenordner kannst du auf eine andere Platte verschieben. Er wird kopiert, danach startet das Programm neu.
  - Automatische Sicherung einmal täglich und nach jeder längeren Aufnahme (Mindestlänge einstellbar).
  - Manuell mit „Jetzt sichern“.
  - Aufnahmen werden ohne Duplikate im Medienarchiv gespeichert. Nur die neuesten N Sicherungen bleiben erhalten.
  - „Wiederherstellen …“ holt alle Folgen oder einzelne Folgen zurück. Der vorherige Stand bleibt als `Podcast.vor-Wiederherstellung.json` erhalten.

## Neu in 2.3

### Spitzen-Transkription lokal
- **NVIDIA Parakeet v3** (rund 670 MB, neu in **Einstellungen → Sprachmodelle**) ist eines der derzeit genauesten offenen Spracherkennungsmodelle. Es arbeitet auf der CPU sehr schnell, setzt Satzzeichen und Großschreibung und liefert Wortzeiten für Wortschnitt und Untertitel. Es erkennt 25 europäische Sprachen, darunter Deutsch. Parakeet funktioniert auch als Live-Transkript und ist dort deutlich besser als Tiny oder Base.
- Neue Whisper-Modelle: **Large v3 (Q5)** (volles Large-v3 für Dialekt und Fachbegriffe), **Large v3 Turbo (Q8)**, **Small (Q5)** und **Base (Q5)**. Die Whisper-Engine ist auf den aktuellen whisper.cpp-Stand aktualisiert.
- **Sprechpausen-Filter (Silero VAD)**: Vor der Erkennung wird bestimmt, wo wirklich gesprochen wird. Dadurch entstehen in Pausen keine erfundenen Sätze, stille Mikrofonspuren werden übersprungen und lange Folgen sind schneller fertig. Blockgrenzen bei langen Aufnahmen liegen in Sprechpausen, so wird kein Wort mehr zerschnitten. Der Filter (0,9 MB) wird mit jedem Modell geladen und lässt sich in den Einstellungen abschalten.
- OpenAI bleibt optional und muss pro Folge freigegeben werden.

### Aufnahme
- **Studio-Qualität mit 24 Bit / 48 kHz** pro Mikrofon (Standard). Das gibt mehr Reserve gegen Übersteuern und Rauschen. **Kompakt · 16 Bit** steht weiterhin zur Wahl.
- **Soundcheck**: Alle gewählten Mikrofone, bis zu vier, werden 8 Sekunden lang gleichzeitig gemessen, ohne etwas zu speichern. Danach zeigt das Studio pro Person Spitzenpegel, Sprachpegel und Grundrauschen in dBFS und eine konkrete Empfehlung, zum Beispiel „Gain um etwa 6 dB erhöhen“.
- **Countdown** von 3 oder 5 Sekunden vor dem Start. Ein erneuter Klick bricht ihn ab.
- **Kapitelmarken während der Aufnahme**: Button **Kapitelmarke** oder **Strg + Umschalt + M**, auch per Stream Deck.
- **Übersteuerungs-Zähler** pro Mikrofon und ein **Speicher-Wächter**. Er zeigt die verbleibende Aufnahmezeit auf dem Laufwerk und warnt rechtzeitig.

### Schnitt & Export
- **Kapitel** in der Werkzeugleiste: Marken am Abspielkopf setzen (Taste **M**), umbenennen, anspringen und löschen. Die Marken erscheinen als Fähnchen in der Timeline und wandern bei **Bereich schneiden** und **Wörter schneiden** mit.
- Beim Export werden Kapitel in **MP3, M4A und MP4** eingebettet (Spotify, Apple Podcasts, YouTube und Podcast-Apps). **Kapitelliste kopieren** liefert die Zeitmarken für die Folgenbeschreibung.

Das Update wird wie gewohnt über **Einstellungen → Nach Updates suchen** installiert. Projekte, Modelle und Einstellungen bleiben erhalten.

## Neu in 2.2

In der Podcast-Übersicht einzelne Wörter oder eine Zeile auswählen und **Auswahl neu einsprechen**. Wähle das Mikrofon, tippe den neuen Wortlaut, nimm ihn auf und höre ihn vor der Bestätigung an. Der Ersatz wird mit tonhöhenerhaltender Tempoanpassung und kurzen Audioblenden in den ursprünglichen Zeitbereich gesetzt. Die optionale Stimmangleichung verarbeitet EQ, Rauschen und Dynamik lokal. Rechtsklick auf einem Clip öffnet Abhören, Clip-Zoom, Eigenschaften, Neuaufnahme und Löschen.

Die Übersicht bietet **Satz hören**, **Sprecher hören** und **Protokoll**. Protokolle lassen sich für die ganze Folge, eine Person oder eine Spur als TXT oder Markdown speichern. Die Zusammenfassung ist auch separat exportierbar.

Die Optionen pro Folge trennen Live-Vorschau und finales Transkript. Für Live nach Sprechpausen oder die Endfassung stehen lokale Modelle und mehrere OpenAI-Dateimodelle zur Wahl. Beim optionalen OpenAI-Wortstrom ersetzen endgültige Ereignisse die laufenden Entwürfe. Der Preis in den Dropdowns gilt pro gesendeter Audiominute und Mikrofon. Bei Cloud-Dateimodellen ohne genaue Wortzeitmarken erscheinen zeitlich zugeordnete Abschnitte. Wortgenauer Schnitt und Untertitel sind mit einer lokalen Endfassung oder dem auslaufenden Cloud-Modell Whisper verfügbar.

**Einstellungen → Studio-Farben** ändert die Akzente fürs Aufnehmen und Abspielen. Modell-Downloads zeigen ihren Fortschritt auch oberhalb der Modellliste.

## Aufnahmestudio und lokale Modelle

- Projektordner werden im Studio verwaltet. Folgen behalten ihre Medien und Projekt-ID beim Verschieben. Die Statistik zählt parallele Tonspuren nur einmal zur Gesamtaufnahmezeit.
- In den **Einstellungen** lassen sich Whisper-Modelle für Live-Transkript, Endfassung, Schnitt und Untertitel getrennt auswählen und herunterladen. Tiny (Q5) benötigt rund 31 MB. Lokal erscheinen kurze Sprechabschnitte. Das Studio zeigt die vier neuesten Zeilen, das Projekt speichert den erhaltenen Text.
- **Transkription & OpenAI für dieses Projekt** schaltet Live-Transkription und Endfassung unabhängig voneinander ein. OpenAI braucht weiterhin eine Freigabe je Folge und einen Schlüssel. Lokale Zusammenfassungen verwenden Originalzitate oder auf Wunsch ein lokal installiertes GGUF-Modell in Ollama.
- Im Schnitt Wörter im Transkript markieren und **Neu einsprechen** wählen. Nach dem Countdown läuft die Aufnahme exakt für die markierte Zeit. Der Pegelabgleich und die kurzen Übergänge bleiben lokal. Unter **Neuaufnahme angleichen** können zusätzlich RNNoise-Modelle installiert werden. Vor dem Einsetzen lässt sich der Übergang im Satz anhören.
- **Bild einblenden** legt Bilder einschließlich transparenter PNGs am Abspielkopf ab. **Sound** kopiert eigene Audioeffekte ins Projekt. Im Clip-Inspektor stehen Klangprofile, Lautstärke, Übergänge und Vorhören zur Verfügung. Spuren lassen sich im Kopf umbenennen oder am Symbol verschieben.
- Nach dem Wechsel auf diese Version lädt **Einstellungen → Nach Updates suchen** die Portable-EXE des nächsten GitHub-Releases, prüft die SHA-256-Prüfsumme und startet das Studio neu. Windows speichert die Projekte und Modelle getrennt vom Programm.
