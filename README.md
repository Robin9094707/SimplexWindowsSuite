# Lass mal quatschen Podcast

Das Podcast-Studio für die Lebenshilfe Duisburg. Windows 10 (ab 1809) und Windows 11, x64.

## Start

Unter [Releases](https://github.com/Robin9094707/SimplexWindowsSuite/releases) die Datei `LassMalQuatschen-Portable-…-x64.exe` herunterladen und öffnen. Die EXE entpackt beim ersten Start ihre Laufzeit in das Benutzerverzeichnis. Administratorrechte sind nicht erforderlich. Alternativ die ZIP entpacken und darin `LassMalQuatschenPodcast.exe` öffnen.

Entwicklungsstände baut [GitHub Actions](https://github.com/Robin9094707/SimplexWindowsSuite/actions). Unter einem erfolgreichen Lauf liegt das Artefakt **LassMalQuatschen-Windows-x64**. **Einstellungen → Nach Updates suchen** prüft veröffentlichte Releases. Öffne eine neue EXE nach dem Schließen des laufenden Studios.

## Aufnahme

1. Im Bereich **Aufnahme** ein Projekt wählen oder eine neue Folge anlegen.
2. Bis zu vier Windows-Mikrofone auswählen, Sprecher eintragen und bei Bedarf ein Moderationsprofil anlegen. Windows-Geräte-IDs werden gespeichert. Bei einem geänderten Treiber oder USB-Anschluss kann Windows eine neue Geräte-ID vergeben.
3. Für Video bis zu zwei DirectShow-Kameras auswählen. **Sparsam** rendert bis 720p bei 24 Bildern pro Sekunde, **Hoch** bis 1080p bei 30 Bildern pro Sekunde. Die Hardware bestimmt die erreichbare Qualität.
4. **Aufnahme starten**. Beim Anhalten wird der Take gespeichert. **Aufnahme fortsetzen** hängt weitere Takes an die Folge an. Windows verhindert den automatischen Standby und schaltet das Display während der Aufnahme nicht automatisch ab.

Mikrofone landen separat als Mono-WAV mit 48 kHz und 16 Bit. Die Anwendung schreibt laufend auf die Festplatte. Im Schnitt kann man Clips und Spuren einzeln bearbeiten. **Stimme klarer machen** verwendet Rauschminderung, Hochpass, EQ und Kompression. **Übersprechen reduzieren** vergleicht den Pegel der Mikrofone eines Takes und senkt schwächere, zugleich aktive Mikrofone ab. Bei leisen oder gleichzeitigen Sprechern kann das Ergebnis abweichen. Die Rohdateien bleiben erhalten.

### OBS und Soundboard

**OBS-Datei importieren** extrahiert jede Audiospur in eine eigene Datei. Das Bild kann separat mit übernommen werden. Wenn OBS eine fertige Mischung und einzelne Mikrofonspuren aufgezeichnet hat, im Schnitt die Mischung oder die Einzelspuren stummschalten, damit sie sich nicht doppeln.

Die bis zu acht Soundboard-Slots lassen sich mit einer Datei belegen. Im Stream Deck je Slot die Aktion **System → Hotkey** mit `Strg + Umschalt + 1` bis `8` anlegen. Jeder Tastendruck während der Aufnahme erzeugt einen verschiebbaren und löschbaren Soundclip. Für Live-Monitoring Kopfhörer nutzen.

## Schnitt, Transkript und Export

- Clips ziehen, an den Rändern trimmen oder am Abspielkopf teilen. **Bereich schneiden** entfernt einen Zeitraum synchron auf allen Spuren und setzt kurze Audioblenden. Lautstärke, Stummschaltung, Blenden und Stimmfilter sind pro Clip einstellbar. Video unterstützt mehrere Bildspuren, Titel und Bildkorrekturen.
- **Sprecher aus einem Clip aufteilen** erkennt Sprecherwechsel lokal und verteilt die Sprechabschnitte auf benannte Spuren. Bei gleichzeitigem Sprechen bleiben Stimmen im gleichen Ausschnitt hörbar.
- **Transkript** erstellt mit einem unter **Einstellungen** geladenen Whisper-Modell Texte pro Mikrofon oder importierter Spur. **Small** ist ein guter Einstieg für 8 GB RAM. Sprecher können im Clip-Inspektor benannt werden. TXT, SRT und WebVTT stehen als Ausgabe zur Verfügung.
- Audioexport als MP3, WAV (24 Bit), FLAC oder M4A. **Spotify · MP3** nutzt 320 kbit/s und eine Lautheitsnormalisierung mit dem Zielwert −16 LUFS Stereo. MP4 ist für Videopodcasts verfügbar. **Spur einzeln exportieren** erzeugt eine WAV mit dem Zeitraster der vollständigen Folge.

## Projektdaten und Build

Projekte, Profile und Audio bleiben auf dem PC. Im Studio öffnet **Projektordner** den Speicherort. Gelöschte Projekte werden nach Bestätigung in **Gelöschte Projekte** verschoben. Spracherkennung verarbeitet die Aufnahmen auf dem PC. Der Modell-Download sowie die Update-Prüfung benötigen Internet.

Der Windows-Workflow baut die App inklusive .NET, Windows App SDK, FFmpeg und Whisper-Laufzeit. Der Standardbranch und Versions-Tags `v2.x.y` veröffentlichen EXE und ZIP nach erfolgreichem Build. Die FFmpeg-Binärdateien stammen aus BtbN (ersatzweise Gyan Essentials). Lizenzinformationen liegen im ausgelieferten FFmpeg-Ordner.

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
