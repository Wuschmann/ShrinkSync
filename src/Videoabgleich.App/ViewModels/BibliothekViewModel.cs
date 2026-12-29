using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.App.ViewModels;

public sealed partial class FilterChip(Gruppe gruppe, string text) : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Sichtbar))] private bool _aktiv;
    public Gruppe Gruppe { get; } = gruppe;
    public Symbol Symbol { get; } = Symbole.Gruppe(gruppe);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Anzeigetext))] private string _text = text;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Anzeigetext), nameof(Sichtbar))] private int _anzahl;
    public string Anzeigetext => $"{Text}  {Anzeige.Zahl(Anzahl)}";
    /// <summary>Der gewählte bleibt auch bei 0 sichtbar, sonst wäre die leere Liste nicht zu erklären. Die Zusammenfassung erscheint
    /// nur, wenn die Ablaufleiste sie gewählt hat. Sonst stünde jede Datei zweimal in der Reihe.</summary>
    public bool Sichtbar => Gruppe == Gruppe.Alle || Aktiv || (Anzahl > 0 && Gruppe != Gruppe.Auszufuehren);
}

public sealed partial class BibliothekViewModel : ObservableObject
{
    private readonly HauptViewModel _haupt;
    private readonly OrdnerKnoten _wurzel;
    private readonly Dictionary<string, OrdnerKnoten> _knoten = new(StringComparer.OrdinalIgnoreCase);
    private bool _sammelaenderung;

    /// <summary>Zeilen des aktiven Ordners, damit der Filter keine Pfade vergleichen muss.</summary>
    private HashSet<EintragZeile> _imOrdner = [];

    public BibliothekViewModel(HauptViewModel haupt)
    {
        _haupt = haupt;
        _aktiverFilter = Filter[0];
        _wurzel = new OrdnerKnoten(L("All folders", "Alle Ordner"), "", null) { IstOffen = true, AuswahlGewuenscht = WaehleOrdner };
        _knoten[""] = _wurzel;
        Liste = new ListCollectionView(haupt.Zeilen) { Filter = o => Passt((EintragZeile)o) };
        _aktiverOrdner = _wurzel;
        Neuberechnen();
    }

    public HauptViewModel Haupt => _haupt;
    public ObservableCollection<OrdnerKnoten> SichtbareOrdner { get; } = [];
    public ListCollectionView Liste { get; }
    public string NichtLesbarText => _haupt.Ergebnis?.NichtLesbareOrdner is { Count: > 0 } o
        ? L($"{Anzeige.Anzahl(o.Count, "folder was not readable and counts", "folders were not readable and count")} as unknown: {string.Join("; ", o)}",
            $"{Anzeige.Anzahl(o.Count, "Ordner war nicht lesbar und gilt", "Ordner waren nicht lesbar und gelten")} als unbekannt: {string.Join("; ", o)}")
        : "";

    public FilterChip[] Filter { get; } =
    [
        new(Gruppe.Alle, L("All", "Alle")), new(Gruppe.Auszufuehren, L("Sync", "Synchronisieren")), new(Gruppe.Entscheidung, L("Decide", "Entscheiden")), new(Gruppe.Konvertieren, L("Convert", "Konvertieren")), new(Gruppe.Kopieren, L("Copy", "Kopieren")),
        new(Gruppe.Ersetzen, L("Replace", "Ersetzen")), new(Gruppe.Verschieben, L("Move", "Verschieben")), new(Gruppe.Vermerken, L("Note", "Vermerken")), new(Gruppe.Eingereiht, L("In the queue", "In der Warteschlange")), new(Gruppe.Uebersprungen, L("Skipped", "Übersprungen")),
        new(Gruppe.Fertig, L("Nothing to do", "Nichts zu tun")), new(Gruppe.Unbekannt, L("Unknown", "Unbekannt")),
    ];

    public string[] Sortierungen { get; } = ["Name", L("Savings", "Ersparnis"), L("Decisions", "Entscheidungen")];

    [ObservableProperty] private string _sortierung = "Name";
    [ObservableProperty] private string _suche = "";
    /// <summary>Schränkt zusätzlich zum Filter ein. Eine Datei ohne Untertitel kann ja jeden Zustand haben.</summary>
    [ObservableProperty] private bool _nurOhneUntertitel;
    [ObservableProperty] private string _untertitelText = "";
    [ObservableProperty] private bool _zeigtUntertitelfilter;
    /// <summary>Wie viele Dateien die Einstellung "zu wenig gespart ausblenden" im Ordner verbirgt, leer = keine.</summary>
    [ObservableProperty] private string _ausgeblendetText = "";
    [ObservableProperty] private FilterChip _aktiverFilter;
    [ObservableProperty] private OrdnerKnoten? _aktiverOrdner;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HatZeile), nameof(DarfKonvertieren), nameof(DarfLoeschen), nameof(LoeschenTipp))] private EintragZeile? _aktiveZeile;
    [ObservableProperty] private string _auswahlText = "";
    public string SchaetzungText => _haupt.Erfahrung.Herkunft;
    public string GespartErklaerung => L("What converting has already saved here, based on the size of the original stored in every converted file.", "Was das Konvertieren hier schon eingespart hat, nach der Größe des Originals, die in jeder konvertierten Datei steht.") +
        (_haupt.NurEine ? "" : L(" A file on D1 and D2 counts once.", " Liegt eine Datei auf D1 und D2, zählt sie einmal.")) + L(" Space is only freed when you delete the originals in the backup.", " Platz wird erst frei, wenn du die Originale in der Sicherung löschst.");
    /// <summary>Statt einer leeren Liste.</summary>
    [ObservableProperty] private string _leerText = "";
    /// <summary>Die Spalte im Ordnerbaum gibt es nur, solange etwas in der Warteschlange steht.</summary>
    [ObservableProperty] private bool _zeigtEingereihte;

    /// <summary>Kästchen im Tabellenkopf: gilt für alle gerade angezeigten Zeilen.</summary>
    public bool? AlleAngezeigten
    {
        get => _alleAngezeigten;
        set => WaehleAlle([.. Liste.Cast<EintragZeile>()], value == true || _alleAngezeigten is null);
    }
    private bool? _alleAngezeigten = false;

    public bool HatZeile => AktiveZeile is not null;
    /// <summary>Einzelne Datei ausdrücklich konvertieren, obwohl der Plan etwas anderes vorsieht.</summary>
    public bool DarfKonvertieren => AktiveZeile is { IstKonvertierung: false, Eingereiht: false } z && Aktionsregeln.KannKonvertieren(z.Eintrag, _haupt.Sitzung.Einstellungen.Gemeinsam);

    /// <summary>Leer = darf gelöscht werden, sonst der Grund.</summary>
    private string LoeschenGrund => AktiveZeile switch
    {
        null => L("No file selected.", "Keine Datei gewählt."),
        { Eingereiht: true } => L("The file is waiting in the queue. Remove it there first.", "Die Datei wartet in der Warteschlange. Nimm sie dort zuerst heraus."),
        { Eintrag.Kandidaten.Count: > 0 } => L("The match is ambiguous. First decide which files belong together.", "Die Zuordnung ist mehrdeutig. Entscheide zuerst, welche Dateien zusammengehören."),
        { Eintrag.Beteiligte.Count: 0 } => L("There is no file to delete here.", "Hier gibt es keine Datei zu löschen."),
        _ when _haupt.Sitzung.Sync is null => L("Scan the library first.", "Erst die Bibliothek einlesen."),
        _ => "",
    };
    public bool DarfLoeschen => LoeschenGrund.Length == 0;
    public string LoeschenTipp => DarfLoeschen
        ? L($"{(_haupt.NurEine ? "Puts the file" : "Puts the file on D1 and D2")} into the backup. It stays there for {_haupt.Sitzung.Einstellungen.Gemeinsam.SicherungTage} days and can be restored.",
            $"{(_haupt.NurEine ? "Legt die Datei" : "Legt die Datei auf D1 und D2")} in die Sicherung. Dort bleibt sie {_haupt.Sitzung.Einstellungen.Gemeinsam.SicherungTage} Tage und lässt sich wiederherstellen.")
        : LoeschenGrund;

    private List<EintragZeile> Gewaehlte(Func<EintragZeile, bool> bedingung) => [.. _haupt.Zeilen.Where(z => z.Ausgewaehlt && bedingung(z))];
    private List<EintragZeile> ZuKonvertieren => Gewaehlte(z => z.IstKonvertierung);
    private List<EintragZeile> ZuSynchronisieren => Gewaehlte(z => z.IstSync);
    /// <summary>Bei nur einer Bibliothek gibt es nur diesen Knopf. Er vermerkt und übernimmt dann auch.</summary>
    private List<EintragZeile> FuerKnopfKonvertieren => _haupt.NurEine ? Gewaehlte(z => z.Waehlbar) : ZuKonvertieren;
    public string KonvertierenText => FuerKnopfKonvertieren.Count is > 0 and var n ? L($"Convert ({Anzeige.Zahl(n)})", $"Konvertieren ({Anzeige.Zahl(n)})") : L("Convert", "Konvertieren");
    public string SynchronisierenText => ZuSynchronisieren.Count is > 0 and var n ? L($"Sync ({Anzeige.Zahl(n)})", $"Synchronisieren ({Anzeige.Zahl(n)})") : L("Sync", "Synchronisieren");

    partial void OnSucheChanged(string value) => AktualisiereListe();
    partial void OnNurOhneUntertitelChanged(bool value) => WechsleOrdner();
    partial void OnAktiverFilterChanged(FilterChip value)
    {
        // Beim Umschalten setzt die Leiste kurz null.
        foreach (var f in Filter) f.Aktiv = f == value;
        if (value is not null) AktualisiereListe();
    }

    /// <summary>Für die Ablaufleiste: alle Dateien der Bibliothek, die zu einem Schritt gehören.</summary>
    public void ZeigeGruppe(Gruppe g)
    {
        (Suche, NurOhneUntertitel, AktiverOrdner) = ("", false, _wurzel);
        // Ist alles davon eingereiht, führt der Schritt dorthin.
        AktiverFilter = new[] { g, Gruppe.Eingereiht }.Select(x => Filter.First(f => f.Gruppe == x)).FirstOrDefault(f => f.Anzahl > 0) ?? Filter[0];
    }
    partial void OnAktiverOrdnerChanged(OrdnerKnoten? value) => WechsleOrdner();
    partial void OnSortierungChanged(string value) => FuelleBaum();

    private bool Passt(EintragZeile z) =>
        (AktiverFilter.Gruppe switch { Gruppe.Alle => true, Gruppe.Auszufuehren => Auszufuehren(z), var g => z.Gruppe == g }) && _imOrdner.Contains(z) &&
        (Suche.Length == 0 || z.Name.Contains(Suche, StringComparison.CurrentCultureIgnoreCase) ||
         z.Ordner.Contains(Suche, StringComparison.CurrentCultureIgnoreCase));

    private bool Auszufuehren(EintragZeile z) => _haupt.NurEine ? z.Waehlbar : z.IstSync;

    private void AktualisiereListe()
    {
        Liste.Refresh();
        LeerText = !_haupt.HatErgebnis || Liste.Count > 0 ? "" : Suche.Length > 0 ? L("Nothing found.", "Nichts gefunden.") : L($"There is nothing under “{AktiverFilter.Text}”.", $"Hier ist nichts unter „{AktiverFilter.Text}“.");
        AktualisiereKopfauswahl();
    }

    private void WechsleOrdner()
    {
        if (AktiverOrdner is null) return; // nur kurz während des Neuaufbaus
        var ausblenden = _haupt.Sitzung.Einstellungen.DieserRechner.ZuWenigGespartAusblenden;
        List<EintragZeile> zeilen = [.. AktiverOrdner.Zeilen.Where(z => !(ausblenden && z.SpartZuWenig))];
        var verborgen = AktiverOrdner.Zeilen.Count - zeilen.Count;
        AusgeblendetText = verborgen == 0 ? "" : L($"{Anzeige.Zahl(verborgen)} hidden, saves too little", $"{Anzeige.Zahl(verborgen)} ausgeblendet, spart zu wenig");
        List<EintragZeile> ohne = [.. zeilen.Where(z => z.UntertitelHinweis.Length > 0)];
        // Eingeschaltet bleibt er auch bei 0 sichtbar, sonst wäre die leere Liste nicht zu erklären.
        (UntertitelText, ZeigtUntertitelfilter) = (L($"Subtitles missing  {Anzeige.Zahl(ohne.Count)}", $"Untertitel fehlen  {Anzeige.Zahl(ohne.Count)}"), ohne.Count > 0 || NurOhneUntertitel);
        _imOrdner = [.. NurOhneUntertitel ? ohne : zeilen];
        var je = _imOrdner.CountBy(z => z.Gruppe).ToDictionary();
        foreach (var f in Filter) f.Anzahl = f.Gruppe switch { Gruppe.Alle => _imOrdner.Count, Gruppe.Auszufuehren => _imOrdner.Count(Auszufuehren), var g => je.GetValueOrDefault(g) };
        Filter[1].Text = _haupt.NurEine ? L("Open", "Offen") : L("Sync", "Synchronisieren");
        AktualisiereListe();
    }

    // --- Baum ---------------------------------------------------------------

    /// <summary>Baut den Baum aus den Zeilen. Bekannte Ordner bleiben dieselben Objekte und damit aufgeklappt.</summary>
    public void Lade()
    {
        foreach (var k in _knoten.Values)
        {
            k.Zeilen.Clear();
            k.Kinder.Clear();
        }
        foreach (var z in _haupt.Zeilen)
        {
            z.AuswahlGeaendert = ZeileGeaendert;
            foreach (var k in KnotenVon(z)) k.Zeilen.Add(z);
        }
        foreach (var (pfad, k) in _knoten.ToList())
            if (k.Zeilen.Count == 0 && k != _wurzel) _knoten.Remove(pfad);
        OnPropertyChanged(nameof(NichtLesbarText));
        // Eine andere Bibliothek beginnt ohne Filter.
        if (_haupt.Zeilen.Count == 0) AktiverFilter = Filter[0];
        Neuberechnen();
        if (AktiveZeile is not null && !_haupt.Zeilen.Contains(AktiveZeile)) AktiveZeile = null;
    }

    /// <summary>Kein echter Pfad, damit er sich mit keinem Ordner überschneidet.</summary>
    private const string Hauptordner = "\\";

    /// <summary>Der Ordner der Zeile und alle darüber, fehlende werden angelegt. Was direkt in der Bibliothek liegt, hat eine
    /// eigene Zeile unter L("All folders", "Alle Ordner"), sonst ginge es dort zwischen allen Dateien unter.</summary>
    private List<OrdnerKnoten> KnotenVon(EintragZeile z)
    {
        List<OrdnerKnoten> alle = [_wurzel];
        if (z.Eintrag.Ordner.Length == 0)
        {
            if (!_knoten.TryGetValue(Hauptordner, out var h)) _knoten[Hauptordner] = h = new(L("Main folder", "Hauptordner"), "", _wurzel) { AuswahlGewuenscht = WaehleOrdner };
            return [_wurzel, h];
        }
        foreach (var teil in z.Eintrag.Ordner.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            var eltern = alle[^1];
            var pfad = eltern == _wurzel ? teil : $"{eltern.Pfad}\\{teil}";
            if (!_knoten.TryGetValue(pfad, out var k)) _knoten[pfad] = k = new(teil, pfad, eltern) { AuswahlGewuenscht = WaehleOrdner };
            eltern.Kinder.TryAdd(teil, k);
            alle.Add(k);
        }
        return alle;
    }

    private IEnumerable<OrdnerKnoten> Geordnet(OrdnerKnoten k)
    {
        var nachName = k.Kinder.Values.OrderBy(x => x.Name, StringComparer.Create(Kultur, ignoreCase: true));
        return Sortierung switch
        {
            var s when s == Sortierungen[1] => nachName.OrderByDescending(x => x.Ersparnis),
            var s when s == Sortierungen[2] => nachName.OrderByDescending(x => x.Entscheidungen),
            _ => nachName,
        };
    }

    private IEnumerable<OrdnerKnoten> SichtbarUnter(OrdnerKnoten k) => k.IstOffen ? Geordnet(k).SelectMany(x => SichtbarUnter(x).Prepend(x)) : [];

    private void FuelleBaum()
    {
        List<OrdnerKnoten> soll = [_wurzel, .. _knoten.TryGetValue(Hauptordner, out var h) ? [h] : (OrdnerKnoten[])[], .. SichtbarUnter(_wurzel)];
        if (soll.SequenceEqual(SichtbareOrdner)) return;
        var aktiv = AktiverOrdner;
        SichtbareOrdner.Clear();
        foreach (var k in soll) SichtbareOrdner.Add(k);
        AktiverOrdner = aktiv is not null && soll.Contains(aktiv) ? aktiv : _wurzel;
    }

    [RelayCommand]
    private void Klappe(OrdnerKnoten? k)
    {
        if (k is not { Klappbar: true }) return;
        var pos = SichtbareOrdner.IndexOf(k);
        if (k.IstOffen)
        {
            var anzahl = SichtbarUnter(k).Count();
            // Liegt die Markierung im zugeklappten Teil, wandert sie auf den Ordner selbst.
            for (var o = AktiverOrdner; o is not null; o = o.Eltern)
                if (o == k) { AktiverOrdner = k; break; }
            for (var i = pos + anzahl; i > pos; i--) SichtbareOrdner.RemoveAt(i);
            k.IstOffen = false;
        }
        else
        {
            k.IstOffen = true;
            foreach (var kind in SichtbarUnter(k).ToList()) SichtbareOrdner.Insert(++pos, kind);
        }
    }

    // --- Auswahl ------------------------------------------------------------

    private void ZeileGeaendert(EintragZeile z)
    {
        if (_sammelaenderung) return;
        foreach (var k in KnotenVon(z)) k.ZaehleAuswahl(z.Ausgewaehlt ? 1 : -1);
        AktualisiereAuswahltext();
    }

    private void WaehleAlle(IEnumerable<EintragZeile> zeilen, bool an)
    {
        _sammelaenderung = true;
        foreach (var z in zeilen) z.Ausgewaehlt = an;
        _sammelaenderung = false;
        foreach (var k in _knoten.Values) k.Berechne();
        AktualisiereAuswahltext();
    }

    private void WaehleOrdner(OrdnerKnoten k, bool an) => WaehleAlle(k.Zeilen, an);

    private bool HatAuswahl() => _haupt.Zeilen.Any(z => z.Ausgewaehlt);

    [RelayCommand(CanExecute = nameof(HatAuswahl))]
    private void AuswahlAufheben() => WaehleAlle(_haupt.Zeilen, false);

    private void AktualisiereKopfauswahl()
    {
        int waehlbar = 0, gewaehlt = 0;
        foreach (EintragZeile z in Liste)
        {
            if (z.Waehlbar) waehlbar++;
            if (z.Ausgewaehlt) gewaehlt++;
        }
        _alleAngezeigten = gewaehlt == 0 ? false : gewaehlt == waehlbar ? true : null;
        OnPropertyChanged(nameof(AlleAngezeigten));
    }

    private void AktualisiereAuswahltext()
    {
        AktualisiereKopfauswahl();
        var konv = ZuKonvertieren;
        var sync = ZuSynchronisieren;
        var teile = new List<string>();
        if (konv.Count > 0)
            teile.Add(L($"Convert {Anzeige.Anzahl(konv.Count, "file", "files")}", $"{Anzeige.Anzahl(konv.Count, "Datei", "Dateien")} konvertieren") +
                (konv.Sum(z => z.Ersparnis ?? 0) is > 0 and var s ? L($", saves about {Anzeige.Groesse(s)}", $", spart etwa {Anzeige.Groesse(s)}") : ""));
        if (sync.Count > 0 && _haupt.NurEine)
        {
            var fertig = sync.Count(z => z.Eintrag.Ergebnis is not null);
            if (fertig > 0) teile.Add(Anzeige.Anzahl(fertig, L("finished result", "fertiges Ergebnis"), L("finished results", "fertige Ergebnisse")));
            if (sync.Count > fertig) teile.Add(L($"Note {Anzeige.Anzahl(sync.Count - fertig, "file", "files")}", $"{Anzeige.Anzahl(sync.Count - fertig, "Datei", "Dateien")} vermerken"));
        }
        else if (sync.Count > 0)
            teile.Add(L($"Sync {Anzeige.Anzahl(sync.Count, "file", "files")}", $"{Anzeige.Anzahl(sync.Count, "Datei", "Dateien")} synchronisieren") +
                (sync.Sum(z => z.Kopiermenge) is > 0 and var m ? L($", transfers {Anzeige.Groesse(m)}", $", überträgt {Anzeige.Groesse(m)}") : ""));
        AuswahlText = teile.Count == 0 ? L("Tick folders or files to do something.", "Ordner oder Dateien ankreuzen, um etwas zu tun.") : string.Join("  ·  ", teile);
        OnPropertyChanged(nameof(KonvertierenText));
        OnPropertyChanged(nameof(SynchronisierenText));
        KonvertierenCommand.NotifyCanExecuteChanged();
        SynchronisierenCommand.NotifyCanExecuteChanged();
        AuswahlAufhebenCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Nach geänderten Entscheidungen oder Einstellungen alles neu zählen.</summary>
    public void Neuberechnen()
    {
        foreach (var k in _knoten.Values) k.Berechne();
        ZeigtEingereihte = _wurzel.Eingereiht > 0;
        OnPropertyChanged(nameof(SchaetzungText));
        OnPropertyChanged(nameof(GespartErklaerung));
        OnPropertyChanged(nameof(DarfKonvertieren));
        OnPropertyChanged(nameof(DarfLoeschen));
        OnPropertyChanged(nameof(LoeschenTipp));
        FuelleBaum();
        WechsleOrdner();
        AktualisiereAuswahltext();
    }

    // --- Aktionen -----------------------------------------------------------

    private bool KannKonvertieren() => FuerKnopfKonvertieren.Count > 0;
    private bool KannSynchronisieren() => ZuSynchronisieren.Count > 0;

    [RelayCommand(CanExecute = nameof(KannKonvertieren))]
    private Task KonvertierenAsync() => _haupt.FuehreAusAsync(ZuKonvertieren, _haupt.NurEine ? ZuSynchronisieren : []);

    [RelayCommand(CanExecute = nameof(KannSynchronisieren))]
    private Task SynchronisierenAsync() => _haupt.FuehreAusAsync([], ZuSynchronisieren);

    [RelayCommand]
    private Task TrotzdemKonvertierenAsync() => AktiveZeile is { } z && DarfKonvertieren ? _haupt.FuehreAusAsync([z], []) : Task.CompletedTask;

    [RelayCommand]
    private Task VergleichenAsync() => AktiveZeile is { } z ? _haupt.VergleicheAsync(z.Eintrag) : Task.CompletedTask;

    [RelayCommand]
    private Task AbspielenAsync(string seite) => Voll(seite) is { } p ? _haupt.OeffneAsync(p) : Task.CompletedTask;

    [RelayCommand]
    private Task OrdnerOeffnenAsync(string seite) => Voll(seite) is { } p ? _haupt.ZeigeImOrdnerAsync(p) : Task.CompletedTask;

    private string? Voll(string seite) => (seite == "D1" ? AktiveZeile?.Eintrag.D1 : AktiveZeile?.Eintrag.D2) is { } d ? _haupt.Sitzung.Pfade.Voll(d) : null;

    /// <summary>Löscht die Datei auf allen Seiten, dazu ein wartendes Ergebnis. Wie jede Änderung geht es über die Sicherung.</summary>
    [RelayCommand]
    private async Task LoeschenAsync()
    {
        if (AktiveZeile is not { } z || !DarfLoeschen || _haupt.Sitzung.Sync is not { } sync) return;
        var e = z.Eintrag;
        var tage = _haupt.Sitzung.Einstellungen.Gemeinsam.SicherungTage;
        var text = Deutsch
            ? $"{e.Name} kommt {(_haupt.NurEine ? "" : "auf D1 und D2 ")}in die Sicherung{(e.Ergebnis is not null ? ", das wartende Ergebnis auch" : "")}. " +
              $"Dort bleibt sie {tage} Tage und lässt sich wiederherstellen. Platz wird erst frei, wenn du sie dort löschst."
            : $"{e.Name} goes into the backup{(_haupt.NurEine ? "" : " on D1 and D2")}{(e.Ergebnis is not null ? ", and so does the waiting result" : "")}. " +
              $"It stays there for {tage} days and can be restored. Space is only freed when you delete it there.";
        if (!_haupt.Bestaetigt(new(L("Delete", "Löschen"), text, [], L("Into the backup", "In die Sicherung"), Gefahr: true))) return;
        await _haupt.VersucheAsync(async () =>
        {
            var weg = await Task.Run(() => sync.Loesche(e));
            foreach (var d in weg)
                _haupt.Sitzung.Protokoll.Schreibe("Done", "Delete", d.RelativerPfad, d.Groesse, TimeSpan.Zero, _haupt.NurEine ? "" : d.Seite.ToString());
            _haupt.Meldung = L($"{e.Name} is now in the backup.", $"{e.Name} liegt jetzt in der Sicherung.");
        });
        // Auch nach einem Fehler, meist hat sich dann etwas außerhalb der App geändert.
        await _haupt.Sitzung.LiesNeuAsync(e.Beteiligte.Select(d => (d.Seite, d.Ordner)).Concat(_haupt.Sitzung.Pfade.Seiten.Select(s => (s, e.Leitdatei.Ordner))));
        _haupt.MerkeAenderung();
    }

    [RelayCommand]
    private void ZuordnungLoesen()
    {
        if (AktiveZeile is not { } z) return;
        _haupt.Sitzung.Merkliste.Trenne(z.Eintrag);
        _haupt.MerkeAenderung();
    }

    [RelayCommand]
    private Task CsvSpeichernAsync() => _haupt.VersucheAsync(() =>
    {
        var d = new SaveFileDialog { FileName = $"{(_haupt.NurEine ? L("Library", "Bibliothek") : L("Comparison", "Abgleich"))}_{DateTime.Now:yyyy-MM-dd_HHmm}.csv", Filter = L("CSV for Excel|*.csv", "CSV für Excel|*.csv") };
        if (d.ShowDialog() != true) return Task.CompletedTask;
        CsvAusgabe.Schreibe(d.FileName, [.. _haupt.Zeilen.Select(z => z.Eintrag)], _haupt.Sitzung.Einstellungen.Gemeinsam, Anzeige.Aktion);
        _haupt.Meldung = L($"Saved: {Path.GetFileName(d.FileName)}", $"Gespeichert: {Path.GetFileName(d.FileName)}");
        return Task.CompletedTask;
    });
}
