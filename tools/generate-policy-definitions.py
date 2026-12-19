"""Writes PolicyDefinitions/Henkan.admx and its English, German and Italian ADML files.

The table below is the one place the Group Policy templates are described. Its value
names must match Policy.Values and Policy.Locks in src/Henkan.Core/Settings/Policy.cs;
tests/Henkan.Core.Tests/PolicyTests.cs checks that they do, and that every language
has every string. Run it after changing either:

    python tools/generate-policy-definitions.py
"""

from pathlib import Path
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parent.parent / "PolicyDefinitions"
LANGUAGES = ["en-US", "de-DE", "it-IT"]
KEY = r"Software\Policies\Henkan"

# Text shared by every policy, per language.
COMMON = {
    "SUPPORTED": ["Henkan on Windows 10 and 11", "Henkan unter Windows 10 und 11", "Henkan su Windows 10 e 11"],
    "Henkan": ["Henkan", "Henkan", "Henkan"],
    "CatFixed": [
        "Fixed settings (people cannot change them)",
        "Feste Einstellungen (nicht durch Benutzer änderbar)",
        "Impostazioni fisse (gli utenti non possono cambiarle)",
    ],
    "CatRecommended": [
        "Default settings (people can change them)",
        "Standardeinstellungen (durch Benutzer änderbar)",
        "Impostazioni predefinite (gli utenti possono cambiarle)",
    ],
}

FIXED = [
    "This value is fixed: it applies to everyone it reaches and is locked in the app. Not configured, people decide for themselves.",
    "Dieser Wert ist fest: Er gilt für alle Betroffenen und ist in der App gesperrt. Ist er nicht konfiguriert, entscheiden die Benutzer selbst.",
    "Questo valore è fisso: vale per tutti coloro a cui si applica ed è bloccato nell'app. Se non è configurato, ciascuno sceglie da sé.",
]
DEFAULT = [
    "This value is a default: it applies until a person picks their own value in the app, and people can always change it.",
    "Dieser Wert ist ein Standard: Er gilt, bis ein Benutzer in der App einen eigenen Wert wählt, und kann jederzeit geändert werden.",
    "Questo valore è predefinito: vale finché un utente non sceglie un proprio valore nell'app, e gli utenti possono sempre cambiarlo.",
]

# name, kind, display name, what it does, and for each kind its extra: choices, a range, or a box label.
VALUES = [
    ("MaxParallelConversions", "number", (1, 64),
     ["Conversions running at the same time", "Gleichzeitig laufende Konvertierungen", "Conversioni eseguite contemporaneamente"],
     ["How many files are converted at once, from 1 to 64. Without a value, half the logical processors.",
      "Wie viele Dateien gleichzeitig konvertiert werden, von 1 bis 64. Ohne Wert die Hälfte der logischen Prozessoren.",
      "Quanti file vengono convertiti contemporaneamente, da 1 a 64. Senza valore, la metà dei processori logici."],
     ["Conversions", "Konvertierungen", "Conversioni"]),
    ("DefaultOutputPath", "text", None,
     ["Where results go, for new menu entries", "Speicherort der Ergebnisse für neue Menüeinträge", "Dove vanno i risultati, per le nuove voci di menu"],
     ["A path template for menu entries created from now on, such as {inputDir}\\converted\\{inputName}.{outputExt}. {inputDir}, {inputName}, {inputExt} and {outputExt} work.",
      "Eine Pfadvorlage für ab jetzt erstellte Menüeinträge, etwa {inputDir}\\converted\\{inputName}.{outputExt}. {inputDir}, {inputName}, {inputExt} und {outputExt} funktionieren.",
      "Un modello di percorso per le voci di menu create da ora in poi, come {inputDir}\\converted\\{inputName}.{outputExt}. Funzionano {inputDir}, {inputName}, {inputExt} e {outputExt}."],
     ["Path template", "Pfadvorlage", "Modello di percorso"]),
    ("DefaultConflict", "choice", [
        ["Rename with a number", "Mit einer Nummer umbenennen", "Rinominare con un numero"],
        ["Overwrite", "Überschreiben", "Sovrascrivere"],
        ["Skip the file", "Datei überspringen", "Saltare il file"],
        ["Report an error", "Einen Fehler melden", "Segnalare un errore"],
    ],
     ["When the result already exists, for new menu entries", "Wenn das Ergebnis bereits existiert, für neue Menüeinträge", "Quando il risultato esiste già, per le nuove voci di menu"],
     ["What a menu entry created from now on does when a file of the result's name is already there.",
      "Was ein ab jetzt erstellter Menüeintrag tut, wenn eine Datei mit dem Namen des Ergebnisses bereits existiert.",
      "Cosa fa una voce di menu creata da ora in poi quando esiste già un file con il nome del risultato."],
     None),
    ("WriteJobLogs", "bool", None,
     ["Write a log file for every conversion", "Für jede Konvertierung eine Protokolldatei schreiben", "Scrivere un file di log per ogni conversione"],
     ["Each conversion writes what its tool printed to %LOCALAPPDATA%\\Henkan\\logs\\jobs.",
      "Jede Konvertierung schreibt die Ausgabe ihres Werkzeugs nach %LOCALAPPDATA%\\Henkan\\logs\\jobs.",
      "Ogni conversione scrive l'output del suo strumento in %LOCALAPPDATA%\\Henkan\\logs\\jobs."],
     None),
    ("VerboseLogging", "bool", None,
     ["Detailed application log", "Ausführliches Anwendungsprotokoll", "Log dell'applicazione dettagliato"],
     ["The log in %LOCALAPPDATA%\\Henkan\\logs also records detail for tracking a problem down. It never holds file contents or passwords.",
      "Das Protokoll in %LOCALAPPDATA%\\Henkan\\logs enthält auch Details zur Fehlersuche. Es enthält nie Dateiinhalte oder Passwörter.",
      "Il log in %LOCALAPPDATA%\\Henkan\\logs registra anche dettagli per individuare un problema. Non contiene mai contenuti di file né password."],
     None),
    ("ProgressDisplay", "choice", [
        ["Stacked cards in a screen corner", "Gestapelte Karten in einer Bildschirmecke", "Schede impilate in un angolo dello schermo"],
        ["A floating window", "Ein schwebendes Fenster", "Una finestra mobile"],
        ["A Windows notification", "Eine Windows-Benachrichtigung", "Una notifica di Windows"],
        ["Nothing, unless it fails", "Nichts, außer bei einem Fehler", "Niente, a meno che non fallisca"],
    ],
     ["Show progress as", "Fortschritt anzeigen als", "Mostrare l'avanzamento come"],
     ["How a conversion started from the Explorer menu reports itself. A failure is always shown.",
      "Wie sich eine aus dem Explorer-Menü gestartete Konvertierung meldet. Ein Fehler wird immer angezeigt.",
      "Come si presenta una conversione avviata dal menu di Esplora file. Un errore viene sempre mostrato."],
     None),
    ("ToastCorner", "choice", [
        ["Top left", "Oben links", "In alto a sinistra"],
        ["Top right", "Oben rechts", "In alto a destra"],
        ["Bottom left", "Unten links", "In basso a sinistra"],
        ["Bottom right", "Unten rechts", "In basso a destra"],
    ],
     ["Corner the cards stack in", "Bildschirmecke für die Karten", "Angolo in cui si impilano le schede"],
     ["Where the progress cards appear.", "Wo die Fortschrittskarten erscheinen.", "Dove compaiono le schede di avanzamento."],
     None),
    ("ProgressDelay", "number", (0, 10000),
     ["Wait before showing progress (milliseconds)", "Wartezeit, bevor der Fortschritt erscheint (Millisekunden)", "Attesa prima di mostrare l'avanzamento (millisecondi)"],
     ["A conversion that finishes within this time is never shown. From 0 to 10000, 600 without a value.",
      "Eine Konvertierung, die in dieser Zeit fertig ist, wird nie angezeigt. Von 0 bis 10000, ohne Wert 600.",
      "Una conversione che finisce entro questo tempo non viene mai mostrata. Da 0 a 10000, 600 senza valore."],
     ["Milliseconds", "Millisekunden", "Millisecondi"]),
    ("ToastLinger", "number", (500, 60000),
     ["Keep a finished card up for (milliseconds)", "Eine fertige Karte anzeigen für (Millisekunden)", "Tenere visibile una scheda finita per (millisecondi)"],
     ["From 500 to 60000, 2500 without a value.", "Von 500 bis 60000, ohne Wert 2500.", "Da 500 a 60000, 2500 senza valore."],
     ["Milliseconds", "Millisekunden", "Millisecondi"]),
    ("StayOpenWhenFinished", "bool", None,
     ["Keep progress up until dismissed, even when everything worked", "Fortschritt bis zum Schließen anzeigen, auch wenn alles geklappt hat", "Tenere visibile l'avanzamento finché non viene chiuso, anche se tutto è andato bene"],
     ["A failure always stays until it is dismissed.", "Ein Fehler bleibt immer, bis er geschlossen wird.", "Un errore resta sempre finché non viene chiuso."],
     None),
    ("CheckForUpdates", "bool", None,
     ["Look for updates automatically", "Automatisch nach Updates suchen", "Cercare gli aggiornamenti automaticamente"],
     ["Henkan looks for a new version on GitHub when it starts and every few hours. Off, it only looks when a person asks, and nothing is installed by itself.",
      "Henkan sucht beim Start und alle paar Stunden auf GitHub nach einer neuen Version. Aus, sucht es nur auf Anfrage und installiert nichts von selbst.",
      "Henkan cerca una nuova versione su GitHub all'avvio e ogni poche ore. Disattivato, cerca solo su richiesta e non installa nulla da solo."],
     None),
    ("AutoInstallUpdates", "bool", None,
     ["Install updates automatically", "Updates automatisch installieren", "Installare gli aggiornamenti automaticamente"],
     ["A new version is downloaded, checked against the release signature and installed in the background once no conversion is running. Windows asks for administrator approval, as the installer needs it. Off, a person installs from Settings.",
      "Eine neue Version wird heruntergeladen, anhand der Release-Signatur geprüft und im Hintergrund installiert, sobald keine Konvertierung läuft. Windows fragt nach Administratorrechten, da das Setup sie braucht. Aus, installiert der Benutzer in den Einstellungen.",
      "Una nuova versione viene scaricata, verificata con la firma della release e installata in background quando nessuna conversione è in corso. Windows chiede l'approvazione dell'amministratore, perché il setup la richiede. Disattivato, l'utente installa dalle Impostazioni."],
     None),
    ("UpdatePreReleases", "bool", None,
     ["Include pre-releases when updating", "Vorabversionen bei Updates berücksichtigen", "Includere le versioni preliminari negli aggiornamenti"],
     ["Releases GitHub marks as pre-release are offered too. Off, only final releases are.",
      "Auch auf GitHub als Vorabversion markierte Releases werden angeboten. Aus, nur endgültige Releases.",
      "Vengono offerte anche le release che GitHub segna come preliminari. Disattivato, solo quelle definitive."],
     None),
    ("Theme", "choice", [
        ["Follow Windows", "Wie Windows", "Come Windows"],
        ["Dark", "Dunkel", "Scuro"],
        ["Light", "Hell", "Chiaro"],
    ],
     ["Theme", "Design", "Tema"],
     ["Light or dark, or as Windows is set.", "Hell oder dunkel, oder wie in Windows eingestellt.", "Chiaro o scuro, o come impostato in Windows."],
     None),
    ("ToolPaths", "map", None,
     ["Where the tools are", "Wo die Werkzeuge liegen", "Dove si trovano gli strumenti"],
     ["One line per tool, tool=path, such as libreoffice=C:\\Program Files\\LibreOffice\\program\\soffice.exe. Tools: ffmpeg, ghostscript, sevenzip, libreoffice, or the id of a tool someone added. Environment variables work. A path set here beats the copy that comes with Henkan and the one on PATH.",
      "Eine Zeile pro Werkzeug, Werkzeug=Pfad, etwa libreoffice=C:\\Program Files\\LibreOffice\\program\\soffice.exe. Werkzeuge: ffmpeg, ghostscript, sevenzip, libreoffice, oder die ID eines hinzugefügten Werkzeugs. Umgebungsvariablen funktionieren. Ein hier gesetzter Pfad hat Vorrang vor der mitgelieferten Kopie und der im PATH.",
      "Una riga per strumento, strumento=percorso, come libreoffice=C:\\Program Files\\LibreOffice\\program\\soffice.exe. Strumenti: ffmpeg, ghostscript, sevenzip, libreoffice, o l'id di uno strumento aggiunto. Funzionano le variabili d'ambiente. Un percorso impostato qui prevale sulla copia inclusa in Henkan e su quella nel PATH."],
     ["Tools, one per line as tool=path", "Werkzeuge, eines pro Zeile als Werkzeug=Pfad", "Strumenti, uno per riga come strumento=percorso"]),
    ("MenuEntries", "text", None,
     ["Menu entries", "Menüeinträge", "Voci di menu"],
     ["A JSON file of menu entries, in the format of %LOCALAPPDATA%\\Henkan\\presets.json, such as on a share everyone can read. Environment variables work.",
      "Eine JSON-Datei mit Menüeinträgen im Format von %LOCALAPPDATA%\\Henkan\\presets.json, etwa auf einer Freigabe, die alle lesen können. Umgebungsvariablen funktionieren.",
      "Un file JSON di voci di menu, nel formato di %LOCALAPPDATA%\\Henkan\\presets.json, ad esempio su una condivisione leggibile da tutti. Funzionano le variabili d'ambiente."],
     ["File", "Datei", "File"]),
]

# Extra sentence for MenuEntries, which means something different in each place.
MENU_FIXED = [
    "Everyone gets these entries in their Explorer menu, locked.",
    "Alle erhalten diese Einträge in ihrem Explorer-Menü, gesperrt.",
    "Tutti ricevono queste voci nel menu di Esplora file, bloccate.",
]
MENU_DEFAULT = [
    "These entries are added once to each person's own entries. They can change or delete them, and one they delete is not added again.",
    "Diese Einträge werden einmal zu den eigenen Einträgen jeder Person hinzugefügt. Sie kann sie ändern oder löschen, und ein gelöschter Eintrag kommt nicht wieder.",
    "Queste voci vengono aggiunte una volta alle voci di ciascuno. Si possono modificare o eliminare, e una voce eliminata non viene aggiunta di nuovo.",
]

LOCKS = [
    ("DisableOwnMenuEntries",
     ["Offer only the menu entries set by policy", "Nur die per Richtlinie gesetzten Menüeinträge anbieten", "Offrire solo le voci di menu impostate dai criteri"],
     ["The Explorer menu shows only the entries of the fixed Menu entries policy. People's own entries are kept but not shown, and none can be added or changed.",
      "Das Explorer-Menü zeigt nur die Einträge der festen Richtlinie Menüeinträge. Eigene Einträge bleiben erhalten, werden aber nicht angezeigt, und es können keine hinzugefügt oder geändert werden.",
      "Il menu di Esplora file mostra solo le voci del criterio fisso Voci di menu. Le voci proprie restano ma non vengono mostrate, e non se ne possono aggiungere o modificare."]),
    ("DisableCustomTools",
     ["Allow only the tools that come with Henkan", "Nur die mit Henkan gelieferten Werkzeuge zulassen", "Consentire solo gli strumenti inclusi in Henkan"],
     ["Tool definitions people wrote, in %LOCALAPPDATA%\\Henkan\\backends, are not loaded, and none can be added.",
      "Selbst geschriebene Werkzeugdefinitionen in %LOCALAPPDATA%\\Henkan\\backends werden nicht geladen, und es können keine hinzugefügt werden.",
      "Le definizioni di strumenti scritte dagli utenti, in %LOCALAPPDATA%\\Henkan\\backends, non vengono caricate e non se ne possono aggiungere."]),
    ("DisableUpdates",
     ["Turn off updates", "Updates ausschalten", "Disattivare gli aggiornamenti"],
     ["Henkan does not look for updates or install them, not even from Settings. Use this when you deploy new versions yourself.",
      "Henkan sucht nicht nach Updates und installiert keine, auch nicht in den Einstellungen. Verwenden Sie dies, wenn Sie neue Versionen selbst verteilen.",
      "Henkan non cerca né installa aggiornamenti, nemmeno dalle Impostazioni. Da usare quando le nuove versioni vengono distribuite dall'amministratore."]),
]

def policy(prefix, category, key, name, kind, extra):
    pid = f"{prefix}_{name}"
    explain = f"{name}_{'Fixed' if prefix == 'Fixed' else 'Rec'}"
    head = (f'    <policy name="{pid}" class="Both" displayName="$(string.{name})" '
            f'explainText="$(string.{explain})" key="{key}"')
    tail = f'      <parentCategory ref="{category}" />\n      <supportedOn ref="SUPPORTED" />\n'
    if kind == "bool":
        return (head + f' valueName="{name}">\n' + tail +
                '      <enabledValue><decimal value="1" /></enabledValue>\n'
                '      <disabledValue><decimal value="0" /></disabledValue>\n    </policy>\n')
    head += f' presentation="$(presentation.{name})">\n'
    if kind == "number":
        low, high = extra
        element = f'<decimal id="{name}" valueName="{name}" minValue="{low}" maxValue="{high}" />'
    elif kind == "text":
        expand = ' expandable="true"' if name == "MenuEntries" else ""
        element = f'<text id="{name}" valueName="{name}"{expand} />'
    elif kind == "map":
        element = f'<multiText id="{name}" valueName="{name}" />'
    else:
        items = "".join(
            f'\n        <item displayName="$(string.{name}_{i})"><value><decimal value="{i}" /></value></item>'
            for i in range(len(extra)))
        element = f'<enum id="{name}" valueName="{name}">{items}\n      </enum>'
    return head + tail + f"      <elements>{element}</elements>\n    </policy>\n"


def admx():
    out = ['<?xml version="1.0" encoding="utf-8"?>\n',
           '<policyDefinitions xmlns:xsd="http://www.w3.org/2001/XMLSchema" '
           'xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" revision="1.0" schemaVersion="1.0" '
           'xmlns="http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions">\n',
           '  <policyNamespaces>\n    <target prefix="henkan" namespace="MyDrift.Policies.Henkan" />\n  </policyNamespaces>\n',
           '  <resources minRequiredRevision="1.0" />\n',
           '  <supportedOn>\n    <definitions>\n      <definition name="SUPPORTED" displayName="$(string.SUPPORTED)" />\n'
           '    </definitions>\n  </supportedOn>\n',
           '  <categories>\n    <category name="Henkan" displayName="$(string.Henkan)" />\n'
           '    <category name="Fixed" displayName="$(string.CatFixed)"><parentCategory ref="Henkan" /></category>\n'
           '    <category name="Recommended" displayName="$(string.CatRecommended)"><parentCategory ref="Henkan" /></category>\n'
           '  </categories>\n  <policies>\n']
    for name, kind, extra, *_ in VALUES:
        out.append(policy("Fixed", "Fixed", KEY, name, kind, extra))
    for name, *_ in LOCKS:
        out.append(f'    <policy name="{name}" class="Both" displayName="$(string.{name})" '
                   f'explainText="$(string.{name}_Explain)" key="{KEY}" valueName="{name}">\n'
                   '      <parentCategory ref="Fixed" />\n      <supportedOn ref="SUPPORTED" />\n'
                   '      <enabledValue><decimal value="1" /></enabledValue>\n'
                   '      <disabledValue><decimal value="0" /></disabledValue>\n    </policy>\n')
    for name, kind, extra, *_ in VALUES:
        out.append(policy("Rec", "Recommended", KEY + r"\Recommended", name, kind, extra))
    out.append("  </policies>\n</policyDefinitions>\n")
    return "".join(out)


def adml(lang):
    i = LANGUAGES.index(lang)
    strings = [(k, v[i]) for k, v in COMMON.items()]
    presentations = []
    for name, kind, extra, display, what, label in VALUES:
        strings.append((name, display[i]))
        fixed_extra = f" {MENU_FIXED[i]}" if name == "MenuEntries" else ""
        default_extra = f" {MENU_DEFAULT[i]}" if name == "MenuEntries" else ""
        strings.append((f"{name}_Fixed", f"{what[i]}{fixed_extra} {FIXED[i]}"))
        strings.append((f"{name}_Rec", f"{what[i]}{default_extra} {DEFAULT[i]}"))
        if kind == "choice":
            strings += [(f"{name}_{n}", item[i]) for n, item in enumerate(extra)]
            presentations.append(f'<presentation id="{name}"><dropdownList refId="{name}" noSort="true" /></presentation>')
        elif kind == "number":
            presentations.append(f'<presentation id="{name}"><decimalTextBox refId="{name}" spinStep="1">'
                                 f'{escape(label[i])}</decimalTextBox></presentation>')
        elif kind == "text":
            presentations.append(f'<presentation id="{name}"><textBox refId="{name}"><label>'
                                 f'{escape(label[i])}</label></textBox></presentation>')
        elif kind == "map":
            presentations.append(f'<presentation id="{name}"><multiTextBox refId="{name}">'
                                 f'{escape(label[i])}</multiTextBox></presentation>')
    for name, display, what in LOCKS:
        strings.append((name, display[i]))
        strings.append((f"{name}_Explain", what[i]))
    body = "".join(f'      <string id="{k}">{escape(v)}</string>\n' for k, v in strings)
    pres = "".join(f"      {p}\n" for p in presentations)
    return ('<?xml version="1.0" encoding="utf-8"?>\n'
            '<policyDefinitionResources xmlns:xsd="http://www.w3.org/2001/XMLSchema" '
            'xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" revision="1.0" schemaVersion="1.0" '
            'xmlns="http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions">\n'
            '  <displayName>Henkan</displayName>\n  <description>Henkan</description>\n  <resources>\n'
            f'    <stringTable>\n{body}    </stringTable>\n'
            f'    <presentationTable>\n{pres}    </presentationTable>\n'
            '  </resources>\n</policyDefinitionResources>\n')


def main():
    ROOT.mkdir(exist_ok=True)
    (ROOT / "Henkan.admx").write_text(admx(), encoding="utf-8", newline="\r\n")
    for lang in LANGUAGES:
        (ROOT / lang).mkdir(exist_ok=True)
        (ROOT / lang / "Henkan.adml").write_text(adml(lang), encoding="utf-8", newline="\r\n")


if __name__ == "__main__":
    main()
