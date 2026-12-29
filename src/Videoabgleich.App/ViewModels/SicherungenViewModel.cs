using System.Collections;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Sync;

namespace Videoabgleich.App.ViewModels;

/// <param name="IstErgebnis">Verworfenes Ergebnis einer Konvertierung, das Original liegt weiter in der Bibliothek.</param>
/// <param name="Jetzt">Größe der Datei, die jetzt an ihrer Stelle liegt, null = keine oder nicht mehr da</param>
public sealed record SicherungZeile(Gesichert G, int Tage, bool IstErgebnis, long? Jetzt = null)
{
    /// <summary>Negativ, wenn das Ersetzte größer ist, etwa nach "D2 behalten".</summary>
    public long? Gespart => IstErgebnis ? null : Bytes - Jetzt;
    public string JetztText => Jetzt is { } j ? Anzeige.Groesse(j) : "";
    public string GespartText => Gespart switch { null => "", < 0 and var g => "+" + Anzeige.Groesse(-g), 0 => "0", var g => Anzeige.Groesse(g.Value) };
    public string ErsatzText => IstErgebnis ? L("discarded result", "verworfenes Ergebnis") : G is { ErsetztDurch: "", Zeit: not null } ? L("deleted", "gelöscht") : G.ErsetztDurch;
    private int? Rest => G.Zeit is { } z ? Tage - (int)(DateTime.UtcNow - z).TotalDays : null;
    public bool Abgelaufen => Rest <= 0;
    public string Seite => G.Seite.ToString();
    public string Name => Path.GetFileName(G.Urspruenglich);
    public string Ordner => Anzeige.Ordner(Path.GetDirectoryName(G.Urspruenglich) ?? "");
    public long Bytes => G.Groesse;
    public string GroesseText => Anzeige.Groesse(G.Groesse);
    public DateTime Zeit => G.Zeit ?? DateTime.MaxValue;
    public string ZeitText => G.Zeit is { } z ? Zeitpunkt(z.ToLocalTime()) : L("unknown", "unbekannt");
    public string ErsetztDurch => G.ErsetztDurch;
    public Plakette Ablauf => Rest switch
    {
        null => new(L("does not expire", "läuft nicht ab"), Ton.Neutral),
        <= 0 => new(L("expired", "abgelaufen"), Ton.Warnung, "\uE823"),
        var r => new(r == 1 ? L("1 day left", "noch 1 Tag") : L($"{r} days left", $"noch {r} Tage"), Ton.Neutral),
    };
}

/// <summary>Ersetzte Originale in der Sicherung. Gelöscht wird nur hier und nur nach Bestätigung. Ist eine Suche eingegeben,
/// gilt alles, auch "Abgelaufene löschen", nur für die angezeigten Dateien.</summary>
public sealed partial class SicherungenViewModel : ObservableObject
{
    private readonly HauptViewModel _haupt;
    private IReadOnlyList<SicherungZeile> _markierte = [];
    /// <summary>Freier Platz je Seite beim letzten Laden.</summary>
    private List<(Kern.Modell.Seite Seite, long? Frei)> _frei = [];
    /// <summary>Seiten, die beim letzten Laden nicht erreichbar waren. Ihre Sicherungen fehlen in der Liste.</summary>
    private List<Kern.Modell.Seite> _fehlen = [];

    public SicherungenViewModel(HauptViewModel haupt)
    {
        _haupt = haupt;
        Sichtbar = new ListCollectionView(Liste) { Filter = o => Passt((SicherungZeile)o) };
    }

    /// <summary>Alle Sicherungen. Die Zahlen der Ablaufleiste gelten für sie, gleich was die Suche zeigt.</summary>
    public ObservableCollection<SicherungZeile> Liste { get; } = [];
    /// <summary>Was die Suche übrig lässt.</summary>
    public ListCollectionView Sichtbar { get; }
    [ObservableProperty] private string _summe = "";
    [ObservableProperty] private string _suche = "";
    [ObservableProperty] private string _leerText = "";
    [ObservableProperty] private string _nichtErreichbar = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IstLeer))] private bool _laedt;

    public HauptViewModel Haupt => _haupt;
    public int Anzahl => Liste.Count;
    public long Bytes => Liste.Sum(z => z.Bytes);
    public int AbgelaufeneAnzahl => Liste.Count(z => z.Abgelaufen);
    public long AbgelaufeneBytes => Liste.Where(z => z.Abgelaufen).Sum(z => z.Bytes);
    private List<SicherungZeile> Angezeigt => [.. Liste.Where(Passt)];
    private List<SicherungZeile> Abgelaufene => [.. Angezeigt.Where(z => z.Abgelaufen)];
    public string AbgelaufeneText => Abgelaufene is { Count: > 0 } l ? L($"Delete expired ({l.Count}, {Anzeige.Groesse(l.Sum(z => z.Bytes))})", $"Abgelaufene löschen ({l.Count}, {Anzeige.Groesse(l.Sum(z => z.Bytes))})") : L("Nothing expired", "Nichts abgelaufen");
    public bool IstLeer => Liste.Count == 0 && !Laedt && _fehlen.Count == 0;

    private bool Passt(SicherungZeile z) => Suche.Trim() is not { Length: > 0 } s ||
        z.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase) || z.Ordner.Contains(s, StringComparison.CurrentCultureIgnoreCase);

    partial void OnSucheChanged(string value)
    {
        Sichtbar.Refresh();
        // Was nicht mehr zu sehen ist, darf auch nicht mehr gelöscht werden.
        _markierte = [.. _markierte.Where(Passt)];
        Fasse();
        Melde();
    }

    public void SetzeMarkierte(IList zeilen)
    {
        _markierte = [.. zeilen.Cast<SicherungZeile>().Where(Passt)];
        Melde();
    }

    /// <summary>Zahlen über der Liste. Mit Suche zählen nur die angezeigten Dateien.</summary>
    private void Fasse()
    {
        var p = _haupt.Sitzung.Pfade;
        var zeilen = Angezeigt;
        var gespart = zeilen.Sum(z => z.Gespart ?? 0);
        var abgelaufen = zeilen.Where(z => z.Abgelaufen).ToList();
        var gesucht = zeilen.Count < Liste.Count;
        string[] teile =
        [
            Liste.Count == 0 ? "" : $"{(gesucht ? L($"{Anzeige.Zahl(zeilen.Count)} of ", $"{Anzeige.Zahl(zeilen.Count)} von ") : "")}{Anzeige.Anzahl(Anzahl, L("file", "Datei"), L("files", "Dateien"))}, {Anzeige.Groesse(zeilen.Sum(z => z.Bytes))}.",
            gespart > 0 ? L($"Saved by replacing: {Anzeige.Groesse(gespart)}.", $"Durch das Ersetzen gespart: {Anzeige.Groesse(gespart)}.") : "",
            abgelaufen.Count == 0 ? "" : L($"Of these, {Anzeige.Zahl(abgelaufen.Count)} expired, {Anzeige.Groesse(abgelaufen.Sum(z => z.Bytes))}.", $"Davon {Anzeige.Zahl(abgelaufen.Count)} abgelaufen, {Anzeige.Groesse(abgelaufen.Sum(z => z.Bytes))}."),
            _frei.Count == 0 ? "" : $"{L("Free", "Frei")}{(p.HatD2 ? "" : L(" on the drive", " auf dem Laufwerk"))}: {string.Join(", ", _frei.Select(x => (p.HatD2 ? $"{x.Seite} " : "") + Anzeige.Groesse(x.Frei!.Value)))}.",
        ];
        Summe = string.Join("  ", teile.Where(t => t.Length > 0));
        LeerText = Liste.Count > 0 && zeilen.Count == 0 ? L("Nothing found.", "Nichts gefunden.") : "";
        NichtErreichbar = _fehlen.Count == 0 ? "" : p.HatD2
            ? L($"{string.Join(" and ", _fehlen)} cannot be reached, {(_fehlen.Count == 1 ? "its" : "their")} backups are missing from the list. Try again shortly with “Reload”.",
                $"{string.Join(" und ", _fehlen)} {(_fehlen.Count == 1 ? "ist" : "sind")} nicht erreichbar, {(_fehlen.Count == 1 ? "ihre" : "deren")} Sicherungen fehlen in der Liste. Versuch es gleich noch einmal mit „Neu laden“.")
            : L("The library cannot be reached, so the list is empty. Try again shortly with “Reload”.", "Die Bibliothek ist nicht erreichbar, die Liste ist deshalb leer. Versuch es gleich noch einmal mit „Neu laden“.");
    }

    private List<(Kern.Modell.Seite Seite, long? Frei)> Frei()
    {
        var p = _haupt.Sitzung.Pfade;
        return [.. p.Seiten.Select(s => (Seite: s, Frei: Dateikopie.Frei(p.Wurzel(s)))).Where(x => x.Frei is not null)];
    }

    private void Melde()
    {
        OnPropertyChanged(nameof(AbgelaufeneText));
        OnPropertyChanged(nameof(IstLeer));
        foreach (var b in new IRelayCommand[] { VergleichenCommand, ImOrdnerOeffnenCommand, WiederherstellenCommand, LoeschenCommand, AbgelaufeneLoeschenCommand }) b.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private Task LadeAsync() => _haupt.VersucheAsync(async () =>
    {
        if (!_haupt.Sitzung.Einstellungen.DieserRechner.IstEingerichtet) return;
        Laedt = true;
        try
        {
            var fehlen = new List<Kern.Modell.Seite>();
            (var alle, _frei) = await Task.Run(() => (_haupt.Sitzung.Sicherung.Liste(fehlen).Select(g => (G: g, Jetzt: Jetzt(g))).ToList(), Frei()));
            _fehlen = fehlen;
            Liste.Clear();
            var tage = _haupt.Sitzung.Einstellungen.Gemeinsam.SicherungTage;
            foreach (var (g, jetzt) in alle) Liste.Add(new(g, tage, Bestand.IstUnter(g.Urspruenglich, Pfade.Ergebnisordner), jetzt));
            Fasse();
        }
        finally { Laedt = false; }
        Melde();
        _haupt.Ablauf.Aktualisiere();

        long? Jetzt(Gesichert g)
        {
            if (g.ErsetztDurch.Length == 0) return null;
            try { return new FileInfo(Path.Combine(_haupt.Sitzung.Pfade.Wurzel(g.Seite), g.ErsetztDurch)) is { Exists: true } f ? f.Length : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
    });

    private bool EineMitErsatz() => _markierte is [{ ErsetztDurch.Length: > 0 }];
    private bool HatMarkierte() => _markierte.Count > 0;
    private bool EineMarkiert() => _markierte.Count == 1;
    private bool HatAbgelaufene() => Abgelaufene.Count > 0;

    [RelayCommand(CanExecute = nameof(EineMitErsatz))]
    private Task VergleichenAsync() => _markierte is [var z]
        ? _haupt.VergleicheAsync(_haupt.Sitzung.Sicherung.Voll(z.G), Path.Combine(_haupt.Sitzung.Pfade.Wurzel(z.G.Seite), z.ErsetztDurch), z.Name) : Task.CompletedTask;

    /// <summary>Zeigt das gesicherte Original im Explorer, zum Beispiel um es mit einem anderen Programm anzusehen.</summary>
    [RelayCommand(CanExecute = nameof(EineMarkiert))]
    private Task ImOrdnerOeffnenAsync() => _markierte is [var z] ? _haupt.ZeigeImOrdnerAsync(_haupt.Sitzung.Sicherung.Voll(z.G)) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HatMarkierte))]
    private Task WiederherstellenAsync()
    {
        var auswahl = _markierte;
        return !_haupt.Bestaetigt(new(L("Restore", "Wiederherstellen"), L($"{Anzeige.Anzahl(auswahl.Count, "file goes", "files go")} back to the former place. Whatever is there now goes into the backup instead.",
                $"{Anzeige.Anzahl(auswahl.Count, "Datei kommt", "Dateien kommen")} zurück an den früheren Platz. Was jetzt dort liegt, kommt dafür in die Sicherung."), [], L("Restore", "Wiederherstellen")))
            ? Task.CompletedTask : FuehreAusAsync(auswahl, _haupt.Sitzung.Sicherung.StelleWiederHer, "Restore backup", L("Restoring:", "Stellt wieder her:"), L("restored", "wiederhergestellt"));
    }

    [RelayCommand(CanExecute = nameof(HatMarkierte))]
    private Task LoeschenAsync() => LoescheAsync(_markierte);
    [RelayCommand(CanExecute = nameof(HatAbgelaufene))]
    private Task AbgelaufeneLoeschenAsync() => LoescheAsync(Abgelaufene);

    private Task LoescheAsync(IReadOnlyList<SicherungZeile> auswahl)
    {
        var seiten = _haupt.NurEine ? "" : $" ({string.Join(", ", auswahl.GroupBy(z => z.G.Seite).OrderBy(g => g.Key).Select(g => L($"{Anzeige.Zahl(g.Count())} on {g.Key}", $"{Anzeige.Zahl(g.Count())} auf {g.Key}")))})";
        // Dasselbe Original, auf D1 und D2 gesichert: Name und Größe genügen, die Sicherungen sind unveränderte Kopien.
        var beide = auswahl.Where(z => !z.IstErgebnis).GroupBy(z => (Name: z.Name.ToLowerInvariant(), z.Bytes)).Count(g => g.Select(z => z.G.Seite).Distinct().Count() > 1);
        string[] warnung =
        [
            _haupt.NurEine && auswahl.Any(z => !z.IstErgebnis) ? L("There is no second library: the backup is the only copy of these originals. Afterwards only the version now in the library remains.", "Es gibt keine zweite Bibliothek: Die Sicherung ist die einzige Kopie dieser Originale. Danach bleibt nur die Fassung, die jetzt in der Bibliothek liegt.") : "",
            beide switch
            {
                0 => "",
                1 => L("For one original you are deleting the backup on D1 and on D2. Afterwards this original no longer exists anywhere.", "Von einem Original löschst du die Sicherung auf D1 und auf D2. Danach gibt es dieses Original nirgends mehr."),
                _ => L($"For {Anzeige.Zahl(beide)} originals you are deleting the backup on D1 and on D2. Afterwards these originals no longer exist anywhere.", $"Von {Anzeige.Zahl(beide)} Originalen löschst du die Sicherung auf D1 und auf D2. Danach gibt es diese Originale nirgends mehr."),
            },
        ];
        return !_haupt.Bestaetigt(new(L("Delete permanently", "Endgültig löschen"),
                L($"Permanently delete {Anzeige.Anzahl(auswahl.Count, "file", "files")}{seiten} with a total of {Anzeige.Groesse(auswahl.Sum(z => z.Bytes))}? This cannot be undone.",
                    $"{Anzeige.Anzahl(auswahl.Count, "Datei", "Dateien")}{seiten} mit zusammen {Anzeige.Groesse(auswahl.Sum(z => z.Bytes))} endgültig löschen? Das lässt sich nicht rückgängig machen."),
                [], L("Delete permanently", "Endgültig löschen"), Gefahr: true, Warnung: string.Join("\n", warnung.Where(w => w.Length > 0))))
            ? Task.CompletedTask : FuehreAusAsync(auswahl, _haupt.Sitzung.Sicherung.Loesche, "Delete backup", L("Deleting", "Löscht"), L("deleted", L("deleted", "gelöscht")), aendertBibliothek: false);
    }

    /// <param name="aendertBibliothek">Nur dann wird die Bibliothek nachgelesen und die Liste neu geladen. Löschen ändert nur die Sicherung,
    /// und das Neuladen dauerte übers Netz lange, ohne dass man es sah.</param>
    private Task FuehreAusAsync(IReadOnlyList<SicherungZeile> auswahl, Action<Gesichert> tu, string aktion, string verlauf, string wort, bool aendertBibliothek = true) => _haupt.VersucheAsync(async () =>
    {
        var fehler = new List<string>();
        var fertig = new List<SicherungZeile>();
        var stand = new Progress<int>(i => _haupt.Meldung = L($"{verlauf} {Anzeige.Zahl(i)} of {Anzeige.Anzahl(auswahl.Count, "file", "files")} …", $"{verlauf} {Anzeige.Zahl(i)} von {Anzeige.Anzahl(auswahl.Count, "Datei", "Dateien")} …"));
        await Task.Run(() =>
        {
            foreach (var z in auswahl)
                try
                {
                    ((IProgress<int>)stand).Report(fertig.Count + fehler.Count + 1);
                    tu(z.G);
                    fertig.Add(z);
                    _haupt.Sitzung.Protokoll.Schreibe("Done", aktion, z.G.Urspruenglich, z.Bytes, TimeSpan.Zero, _haupt.NurEine ? "" : z.Seite);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or SyncFehler) { fehler.Add($"{z.Name}: {e.Message}"); }
        });
        var ergebnis = fehler.Count == 0 ? L($"{Anzeige.Anzahl(auswahl.Count, "file", "files")} {wort}.", $"{Anzeige.Anzahl(auswahl.Count, "Datei", "Dateien")} {wort}.")
            : L($"{fehler.Count} failed. {fehler[0]}", $"{fehler.Count} gescheitert. {fehler[0]}");
        if (aendertBibliothek)
        {
            _haupt.Meldung = L("Rereading the affected folders and the backups …", "Liest die betroffenen Ordner und die Sicherungen neu …");
            await _haupt.Sitzung.LiesNeuAsync(auswahl.SelectMany(z => new[] { z.G.Urspruenglich, z.ErsetztDurch }.Select(p => (z.G.Seite, Path.GetDirectoryName(p) ?? ""))));
            _haupt.MerkeAenderung();
            await LadeAsync();
        }
        else
        {
            foreach (var z in fertig) Liste.Remove(z);
            _markierte = [.. _markierte.Except(fertig)];
            _frei = await Task.Run(Frei);
            Fasse();
            Melde();
            _haupt.Ablauf.Aktualisiere();
        }
        _haupt.Meldung = ergebnis;
    });
}
