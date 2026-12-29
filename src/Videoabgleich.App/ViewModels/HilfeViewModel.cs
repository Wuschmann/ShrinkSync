using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Videoabgleich.Kern;
using Microsoft.Win32;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.App.ViewModels;

/// <summary>Wo etwas liegt. Manche Ordner entstehen erst, wenn sie gebraucht werden.</summary>
public sealed record Ort(string Titel, string Zweck, string Pfad, bool Vorhanden)
{
    public string PfadText => Vorhanden ? Pfad : L($"{Pfad} (created only when needed)", $"{Pfad} (entsteht erst bei Bedarf)");
}

/// <param name="Version">leer = noch nicht nachgesehen oder nicht zu erkennen</param>
public sealed record Helfer(string Name, string Zweck, string Version, string Projektseite);

/// <summary>Eine Seite: Ablauf, Weg einer Datei, Orte, Zeichen und Angaben zur App, passend zur Betriebsart.</summary>
public sealed partial class HilfeViewModel(HauptViewModel haupt) : ObservableObject
{
    [ObservableProperty] private Ort[] _orte = [];
    [ObservableProperty] private Helfer[] _helfer = [];

    public HauptViewModel Haupt { get; } = haupt;
    public string[] Worum =>
    [
        L($"Video collections grow, especially through your own recordings from drone, camera or phone. {Programm.Name} shrinks videos, usually without a visible difference, and so frees up space.", $"Videosammlungen wachsen, vor allem durch eigene Aufnahmen von Drohne, Kamera oder Handy. {Programm.Name} verkleinert Videos, meist ohne sichtbaren Unterschied, und schafft so wieder Platz."),
        .. Haupt.NurEine ? [L($"{Programm.Name} keeps replaced originals until you delete them.", $"Ersetzte Originale hebt {Programm.Name} auf, bis du sie löschst.")] : new[]
        {
            L($"If a backup of your collection is on a second NAS or an external drive, {Programm.Name} keeps both in step. It recognizes which shrunk file belongs to which original and replaces it in the backup too. So you convert nothing twice and match nothing by hand.", $"Liegt eine Sicherung deiner Sammlung auf einem zweiten NAS oder einer externen Festplatte, hält {Programm.Name} beide auf demselben Stand. Es erkennt, welche verkleinerte Datei zu welchem Original gehört, und ersetzt sie auch in der Sicherung. So musst du nichts doppelt konvertieren und nichts von Hand zuordnen."),
            L($"{Programm.Name} keeps replaced originals until you delete them. A film you no longer want you delete in its details under Library. That applies to D1 and D2, otherwise it would be copied back at the next sync. It too goes into the backup first.", $"Ersetzte Originale hebt {Programm.Name} auf, bis du sie löschst. Einen Film, den du nicht mehr willst, löschst du in seinen Einzelheiten unter Bibliothek. Das gilt für D1 und D2, sonst würde er beim nächsten Synchronisieren zurückkopiert. Auch er kommt zuerst in die Sicherung."),
            L("D2 does not have to be connected all the time, an external drive for instance. If it is missing at a scan, the app asks whether to work only with D1. The next comparison with D2 connected catches up on everything.",
                "D2 muss nicht immer angeschlossen sein, etwa eine externe Festplatte. Fehlt sie beim Einlesen, fragt die App, ob sie nur mit D1 arbeiten soll. Der nächste Abgleich mit angeschlossener D2 holt alles nach."),
        },
        L("Space is only freed when you delete the replaced originals under Backups. Until then the collection even needs a little more space than before.",
            "Platz wird erst frei, wenn du die ersetzten Originale unter Sicherungen löschst. Bis dahin braucht die Sammlung sogar etwas mehr Platz als vorher."),
        L("If you use Plex, Jellyfin or another media server: MP4 and other formats become MKV. Let the server scan its library again afterwards.",
            "Nutzt du Plex, Jellyfin oder einen anderen Mediaserver: Aus MP4 und anderen Formaten wird MKV. Lass den Server danach seine Bibliothek neu einlesen."),
        L("Under “Set up” you can go through the most important settings step by step again, for example after buying a new graphics card.",
            "Unter „Einrichten“ gehst du die wichtigsten Einstellungen Schritt für Schritt noch einmal durch, etwa nach dem Kauf einer neuen Grafikkarte."),
    ];
    public string UeberTitel { get; } = L($"About {Programm.Name}", $"Über {Programm.Name}");
    public string UntertitelText { get; } = Programm.Untertitel;
    public string VersionText { get; } = L($"Version {Programm.Version} of {Datum(Programm.Neu.Datum)}", $"Version {Programm.Version} vom {Datum(Programm.Neu.Datum)}");
    public string RechteText { get; } = $"© {Programm.Neu.Datum.Year} {Programm.Autor}. " + L("Free software under the GNU General Public License 3.0, without any warranty.", "Freie Software unter der GNU General Public License 3.0, ohne jede Gewährleistung.");
    public string[] Neues { get; } = Programm.Neu.Punkte;
    public string Releases { get; } = Programm.Seite + "/releases";
    public string[] Rechtliches { get; } =
    [
        L($"Privacy: {Programm.Name} sends no data. Only winget goes online, when you have tools installed. Links open in your browser only when you click them.", $"Datenschutz: {Programm.Name} sendet keine Daten. Ins Internet geht nur winget, wenn du Werkzeuge installieren lässt. Links öffnen sich erst auf deinen Klick im Browser."),
        L("Liability: use at your own risk. Replaced originals are on the same drive and are therefore no substitute for a backup in another place.", "Haftung: Benutzung auf eigene Gefahr. Ersetzte Originale liegen auf demselben Laufwerk und sind deshalb kein Ersatz für eine Sicherung an einem anderen Ort."),
    ];
    /// <summary>Die Seite soll zu den Angaben über die App blättern.</summary>
    public event Action? UeberGewuenscht;
    public void ZeigeUeber() => UeberGewuenscht?.Invoke();
    public Schritt[] Schritte => AblaufViewModel.Alle(Haupt.NurEine, Tage);
    public KeyValuePair<string, Symbol[]>[] Zeichen => Symbole.Zeichenerklaerung(Haupt.NurEine);
    private int Tage => Haupt.Sitzung.Einstellungen.Gemeinsam.SicherungTage;

    public string ErsetztText => Haupt.NurEine ? L("The result takes the place of the original.", "Das Ergebnis nimmt den Platz des Originals ein.") : L("The result takes the place of the original on D1 and D2.", "Das Ergebnis nimmt auf D1 und D2 den Platz des Originals ein.");
    public string SicherungText => L($"The original moves to {Pfade.Sicherungsordner} and stays there until you delete it. After {Tage} days it counts as expired.", $"Das Original wandert nach {Pfade.Sicherungsordner} und bleibt dort, bis du es löschst. Nach {Tage} Tagen gilt es als abgelaufen.");
    public string[] Nie { get; } =
    [
        L("Delete anything. Even expired originals are deleted only by you, after a confirmation.", "Etwas löschen. Auch abgelaufene Originale löschst nur du, nach einer Rückfrage."),
        L("Replace an original when something stood out in the result. Then it asks you.", "Ein Original ersetzen, wenn am Ergebnis etwas aufgefallen ist. Dann fragt sie dich."),
        L("Change anything while scanning. It only touches your videos once you confirm a job.", "Beim Einlesen etwas ändern. An deine Videos geht sie erst, wenn du einen Auftrag bestätigst."),
        L("Touch a file that has changed since it was scanned.", "Eine Datei anfassen, die sich seit dem Einlesen geändert hat."),
    ];

    public async void Oeffne()
    {
        OnPropertyChanged(string.Empty);
        var (s, p, eine) = (Haupt.Sitzung, Haupt.Sitzung.Pfade, Haupt.NurEine);
        Helfer = await LiesHelferAsync(s.Werkzeuge);
        if (!s.Einstellungen.DieserRechner.IstEingerichtet) return;
        (string Titel, string Zweck, string Pfad)[] orte =
        [
            .. p.Seiten.Select(x => (eine ? L("Replaced originals", "Ersetzte Originale") : L($"Replaced originals on {x}", $"Ersetzte Originale auf {x}"), L("to restore or delete, see Backups", "zum Zurückholen oder Löschen, siehe Sicherungen"), p.Sicherung(x))),
            (L("Results waiting for you", "Ergebnisse, die auf dich warten"), L("appear under Decisions", "erscheinen unter Entscheidungen"), p.Ergebnisse),
            (L("Logs", "Protokolle"), L("what happened when, one table per day and computer, plus the output of HandBrake", "was wann geschah, eine Tabelle je Tag und Rechner, dazu die Ausgaben von HandBrake"), p.Protokolle),
            (L("Settings of this computer", "Einstellungen dieses Rechners"), L("also your decisions, and logs while the library cannot be reached", "auch deine Entscheidungen, und Protokolle, solange die Bibliothek nicht erreichbar ist"), s.Ordner),
        ];
        // Auf einer schlafenden Freigabe kann schon das Nachsehen dauern.
        Orte = await Task.Run(() => orte.Select(o => new Ort(o.Titel, o.Zweck, o.Pfad, Directory.Exists(o.Pfad))).ToArray());
    }

    private static Task<Helfer[]> LiesHelferAsync(Werkzeugkasten kasten) => Task.Run(() => Task.WhenAll(kasten.Pakete.Select(async p =>
    {
        try { return new Helfer(p.Paket.Name, p.Paket.Zweck, p.Fundort is null ? L("not found", "nicht gefunden") : await p.Paket.VersionAsync(p.Fundort), p.Paket.Projektseite); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { return new Helfer(p.Paket.Name, p.Paket.Zweck, L("does not start", "startet nicht"), p.Paket.Projektseite); }
    })));

    [RelayCommand]
    private Task OrtOeffnenAsync(Ort? o) => o is null ? Task.CompletedTask : Haupt.OeffneAsync(o.Pfad);

    /// <summary>Zum Lesen im gewohnten Textprogramm, dort lässt sich auch suchen.</summary>
    [RelayCommand]
    private Task LizenzenOeffnenAsync() => Haupt.VersucheAsync(async () =>
    {
        var pfad = Path.Combine(Haupt.Sitzung.Ordner, "Lizenzen.txt");
        Directory.CreateDirectory(Haupt.Sitzung.Ordner);
        using (var text = typeof(HilfeViewModel).Assembly.GetManifestResourceStream("Lizenzen.txt")!)
        using (var datei = File.Create(pfad)) await text.CopyToAsync(datei);
        await Haupt.OeffneAsync(pfad);
    });

    /// <summary>Für eine Fehlermeldung. Pfade und Dateinamen gehören nicht hinein.</summary>
    public string Angaben => string.Join("\r\n",
        $"{Programm.Name} {Programm.Version}, {Haupt.BetriebsartText}",
        $"{RuntimeInformation.OSDescription}, {Environment.ProcessorCount} Threads",
        L($"Graphics: {string.Join(", ", Grafikkarten())}", $"Grafik: {string.Join(", ", Grafikkarten())}"),
        string.Join(", ", Helfer.Select(h => $"{h.Name} {h.Version}")));

    [RelayCommand]
    private void AngabenKopieren()
    {
        try
        {
            Clipboard.SetText(Angaben);
            Haupt.Meldung = L("Copied. Paste the details with Ctrl+V.", "Kopiert. Mit Strg+V fügst du die Angaben ein.");
        }
        // Ein anderes Programm hält die Zwischenablage gerade fest.
        catch (ExternalException) { Haupt.Meldung = L("The clipboard is busy right now. Please try again.", "Die Zwischenablage ist gerade belegt. Bitte noch einmal versuchen."); }
    }

    private static List<string> Grafikkarten()
    {
        const string Klasse = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        using var k = Registry.LocalMachine.OpenSubKey(Klasse);
        var namen = new List<string>();
        foreach (var n in k?.GetSubKeyNames().Where(n => n.All(char.IsDigit)) ?? [])
        {
            using var karte = k!.OpenSubKey(n);
            if (karte?.GetValue("DriverDesc") is string { Length: > 0 } name) namen.Add(name);
        }
        return [.. namen.Distinct()];
    }
}
