<img src="docs/bilder/symbol.png" width="96" align="right" alt="Symbol von Dienstplan Wachdienst">

# Dienstplan Wachdienst

Dienstplanung für Wachdienste und Sicherheitsunternehmen unter Windows: Schichten planen, Lücken automatisch füllen, Ruhezeit und Arbeitszeit prüfen, Pläne als PDF per Mail verschicken. Auf Wunsch arbeiten mehrere PCs über eine [Nextcloud](https://nextcloud.com/) am selben Plan, und eure Mitarbeiter nutzen dazu eine [Web-App](#web-app-für-mitarbeiter-optional).

*Duty roster / shift planning software for security companies (Windows, C#/WPF). Works offline on one PC or shared through a Nextcloud. User interface and guide are in German.*

Das Projekt ist **mit Hilfe von KI und einem Wachdienst** entstanden.

**[⬇ Programm herunterladen](https://github.com/WsISMoto/Dienstplan-Wachdienst/releases/latest)** (Windows 10/11, 64 Bit)

![Monatsplan](docs/bilder/dienstplan.png)

| Planungsassistent | Plan für den Mitarbeiter (PDF) |
|---|---|
| <img src="docs/bilder/assistent.png" width="430" alt="Planungsassistent"> | <img src="docs/bilder/mitarbeiter-pdf.png" width="330" alt="Dienstplan eines Mitarbeiters als PDF"> |

Alle Namen in den Bildern sind erfunden.

## Was es kann

- **Planen:** Monatsplan zum Anklicken und Ziehen, Rhythmen je Mitarbeiter (z. B. 4 Tage Arbeit, 2 Tage frei), [Import aus einer Tabelle](#plan-aus-einer-tabelle-importieren)
- **Lücken füllen:** Der Planungsassistent schlägt passende Mitarbeiter vor; „Wer kann einspringen?“ hilft bei Ausfällen
- **Prüfen:** Besetzung, Ruhezeit, Arbeitszeit, Mindest- und Höchststunden, Feiertage je Bundesland
- **Abwesenheiten:** Urlaub, Krankheit, Schule
- **Verteilen:** Gesamtplan und Einzelpläne als PDF, Versand per Mail

Mitarbeiter bekommen ihren Plan als PDF per Mail. Wer mehr möchte, z. B. Stempeln und Urlaubsanträge am Handy, richtet zusätzlich die [Web-App](#web-app-für-mitarbeiter-optional) ein.

## Brauche ich eine Cloud?

Nein. Ohne weitere Einrichtung liegt der Plan nur auf eurem PC. Eine Cloud braucht ihr erst, wenn mehrere PCs denselben Plan nutzen sollen. Einen **eigenen Server** braucht ihr nur für die [Web-App](#web-app-für-mitarbeiter-optional).

| Speicherort | Geht das? |
|---|---|
| Nur dieser PC | ja, ohne Einrichtung |
| Eigene Nextcloud | ja |
| Gemietete Nextcloud bei einem Hoster eurer Wahl | ja, wenn ihr dort App-Passwörter anlegen könnt |
| ownCloud 10 | sollte gehen, weil die Schnittstelle dieselbe ist; nicht getestet |
| Google Drive, OneDrive, Dropbox, iCloud, reine WebDAV-Speicher | nein, dafür müsste der Quellcode angepasst werden |

Wer eine andere Cloud anbinden möchte, findet den Zugriff in `src/DienstplanWachdienst.Common/Nextcloud/WebDav.cs`.

## Einrichten

### 1. Installieren

`Dienstplan-Wachdienst-Setup-….exe` [herunterladen](https://github.com/WsISMoto/Dienstplan-Wachdienst/releases/latest) und starten. Das Setup ist nicht mit einem gekauften Zertifikat signiert. Windows zeigt deshalb „Der Computer wurde durch Windows geschützt“: **Weitere Informationen → Trotzdem ausführen**.

Der Planungsassistent braucht zusätzlich die kostenlose [Microsoft Visual C++ Redistributable (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe). Auf vielen PCs ist sie schon vorhanden. Fehlt sie, sagt euch das Programm Bescheid. Alles andere läuft auch ohne sie.

### 2. Grundeinstellungen

1. **Einstellungen** öffnen und Firmenname und Bundesland eintragen.
2. Bei **Arbeitszeit** „Gesetz“ stehen lassen oder „Tarifvertrag“ wählen, [siehe unten](#arbeitszeit).
3. Für den Mailversand die SMTP-Daten eures Mailanbieters eintragen.
4. **Speichern** klicken.

### 3. Dienstarten anlegen

![Dienstarten](docs/bilder/dienstarten.png)

Unter **Dienstarten** sind Früh-, Tag-, Spät- und Nachtdienst schon als Beispiel angelegt. Passt Zeiten und Farben an. Tragt bei **Soll** ein, wie viele Personen gebraucht werden. Ohne Soll zeigt das Programm keine Lücken an.

### 4. Mitarbeiter anlegen

![Mitarbeiter](docs/bilder/mitarbeiter.png)

1. **Mitarbeiter → Neuer Mitarbeiter**: Name und E-Mail eintragen.
2. **Erlaubte Dienstarten** eintragen, z. B. `T1,S1`. Nur dann teilt der Planungsassistent den Mitarbeiter ein.
3. **Rhythmus** und Startdatum eintragen, wenn der Mitarbeiter in einem festen Wechsel arbeitet, z. B. `4 Tage Arbeit, 2 Tage frei`.

### 5. Monat planen

1. Urlaub und Krankheit unter **Abwesenheiten** eintragen.
2. **Automatik anwenden …** trägt die Rhythmen ein.
3. **Planungsassistent …** füllt die Lücken. Er zeigt erst einen Vorschlag; eingetragen wird nach „Übernehmen“.
4. Einzelne Tage ändern: Dienst oben auswählen und Felder anklicken oder ziehen.
5. **Plan versenden …** schickt jedem Mitarbeiter seinen Plan als PDF.

#### Plan aus einer Tabelle importieren

**Mehr → Aus Tabelle importieren …** liest `.xlsx` und `.ods`, aber nur in einem bestimmten Aufbau: In Spalte A steht `Arbeitsplan Dezember 2026`, darunter folgt die Zeile mit den Tagen und danach je Mitarbeiter eine Zeile mit den Kürzeln. Ein Muster liegt unter `src/DienstplanWachdienst.Tests/Testdaten/import_beispiel.xlsx`.

### 6. Mit mehreren PCs planen (optional)

1. In der Nextcloud einen eigenen Benutzer anlegen, z. B. `dienstplan`. Benutzt nicht das Administratorkonto.
2. Als dieser Benutzer unter **Einstellungen → Sicherheit** für jeden PC ein eigenes **App-Passwort** erstellen.
3. Im Programm unter **Einstellungen** die Nextcloud-URL (mit **https**), Benutzer und App-Passwort eintragen und **Nextcloud testen** klicken.
4. **Plan auf Nextcloud speichern** ankreuzen, euren Namen als Bearbeiter eintragen und **Speichern**. Den Ordner legt das Programm selbst an.
5. Auf den anderen PCs dasselbe eintragen. Liegt schon ein Plan in der Nextcloud, fragt das Programm nach: **Ja** lädt ihn.

Es bearbeitet immer nur eine Person den Plan. Alle anderen sehen ihn schreibgeschützt. Wer nur schauen soll, bekommt zusätzlich das Häkchen **Nur ansehen**.

## Web-App für Mitarbeiter (optional)

[**Portal Wachdienst**](https://github.com/WsISMoto/Portal-Wachdienst) ist die passende Web-App für Handy und PC:

- Mitarbeiter stempeln, beantragen Urlaub und sehen Dienstplan und Lohnabrechnung
- Genehmigter Urlaub und übernommene offene Dienste landen automatisch im Plan
- Unter **Soll / Ist** seht ihr geplante und gestempelte Stunden
- Lohn-Export als CSV für Excel und Lohnprogramme

Ihr braucht dafür einen Linux-Server mit Docker, eine eigene Domain und eine Nextcloud. Ihr seid dann auch für Stempelzeiten, Standorte und Lohnunterlagen verantwortlich.

So verbindet ihr beides:

1. Alle PCs auf Version 1.1.0 oder neuer aktualisieren und [über die Nextcloud planen](#6-mit-mehreren-pcs-planen-optional).
2. Das Portal nach der [Installationsanleitung](https://github.com/WsISMoto/Portal-Wachdienst/blob/main/INSTALLATION.md) einrichten und die beiden Nextcloud-Ordner gegenseitig freigeben.
3. Im Dienstplan unter **Einstellungen** das Häkchen **Mit dem Portal verbinden** setzen und **Speichern**.
4. Beim **Versenden** ankreuzen, dass der Monat im Portal veröffentlicht wird.

Ohne das Häkchen arbeitet das Programm wie bisher, ganz ohne Portal.

## Arbeitszeit

Das Programm **warnt** bei zu langer Arbeitszeit, es sperrt nicht. Die Planung entscheidet. Trägt sie den Dienst trotzdem ein, vermerkt das Programm im Plan, wer das wann getan hat. Solche Tage sind unterstrichen, die Liste erscheint beim Klick auf **Arbeitszeit** über dem Plan.

| Einstellung | Geprüft wird |
|---|---|
| Gesetz (Vorgabe) | höchstens 10 Stunden am Tag, im Schnitt von 6 Monaten 8 Stunden je Werktag; ab 4 Nachtdiensten im Monat gilt der Schnitt für den Kalendermonat |
| Tarifvertrag | höchstens 10 Stunden am Tag, im Schnitt von 12 Monaten 8 Stunden je Werktag |

Wählt „Tarifvertrag“ nur, wenn ein Tarifvertrag mit dieser Regelung für eure Arbeitsverträge gilt. Die Prüfung rechnet mit den geplanten Zeiten, zieht keine Pausen ab und deckt nicht alle Vorschriften ab, z. B. keine Ersatzruhetage für Sonntagsarbeit. **Das ist keine Rechtsberatung.**

## Datenschutz

Ihr seid selbst für den Betrieb und die Daten verantwortlich. Das Programm speichert Namen, Mailadressen, Dienste und Abwesenheiten, **auch Krankheitstage**. Klärt vor dem Einsatz mindestens:

- Information der Mitarbeiter und, falls vorhanden, Beteiligung des Betriebsrats
- Wer den Gesamtplan sehen darf: Dort stehen auch Krankheitstage
- Löschfristen und Zugriff auf die Nextcloud

Die Daten liegen unter `%APPDATA%\Dienstplan-Wachdienst`. Sichert diesen Ordner regelmäßig. Kennwörter speichert das Programm verschlüsselt für den angemeldeten Windows-Benutzer.

## Selbst anpassen und bauen

Ihr dürft den Quellcode ändern und an euren Betrieb anpassen. Benötigt werden das .NET SDK 10 und Inno Setup 6. Danach in PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File .\bauen.ps1
```

Das fertige Setup liegt im Ordner `ausgabe`.

| Ordner | Inhalt |
|---|---|
| `src/DienstplanWachdienst.App` | Oberfläche (WPF) |
| `src/DienstplanWachdienst.Core` | Planlogik, Arbeitszeitprüfung, Abgleich, PDF, Mail |
| `src/DienstplanWachdienst.Tests` | Tests |
| `installer` | Setup (Inno Setup) |

Zum gefahrlosen Ausprobieren startet ihr das Programm mit `--datenordner <Ordner>`. Es nutzt dann einen eigenen Datenordner.

Passend dazu: [Wächterkontrolle](https://github.com/WsISMoto/Waechterkontrolle), das Kontrollsystem mit QR-Codes für die Streife.

## Lizenz

[MIT mit Commons Clause](LICENSE). Der Quellcode ist einsehbar, das Projekt ist aber wegen des Verkaufsverbots kein „Open Source“ im strengen Sinn.

- ✅ kostenlos nutzen, auch im eigenen Wachdienst
- ✅ ändern, anpassen und kostenlos weitergeben, mit Lizenzhinweis
- ❌ verkaufen, vermieten oder als bezahlten Dienst anbieten

Verbindlich ist der Text in [LICENSE](LICENSE). Verwendete Bibliotheken stehen in [DRITTLIZENZEN.md](DRITTLIZENZEN.md).

Die Software wird ohne Gewähr bereitgestellt. Es gibt keinen Anspruch auf Support. Fehler könnt ihr unter [Issues](https://github.com/WsISMoto/Dienstplan-Wachdienst/issues) melden. Schreibt dort bitte keine Mitarbeiterdaten oder Passwörter hinein.
