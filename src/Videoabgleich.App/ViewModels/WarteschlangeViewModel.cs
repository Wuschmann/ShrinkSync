using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;

namespace Videoabgleich.App.ViewModels;

/// <summary>Laufende Arbeit auf einem Platz.</summary>
public sealed partial class PlatzZeile(string schluessel) : ObservableObject
{
    /// <summary>Bezeichnung einer Kopie übers Netz.</summary>
    public static string Netz => L("Network", "Netz");

    public string Schluessel { get; } = schluessel;
    [ObservableProperty] private string _bezeichnung = "";
    [ObservableProperty] private string _zeichen = "";
    [ObservableProperty] private string _datei = "";
    [ObservableProperty] private string _ordner = "";
    [ObservableProperty] private string _phase = "";
    [ObservableProperty] private double _prozent;
    [ObservableProperty] private string _tempo = "";
    [ObservableProperty] private string _rest = "";
    [ObservableProperty] private bool _eigener;

    public void Setze(Platzstand p, bool eigener)
    {
        (Bezeichnung, Datei, Ordner, Phase, Prozent, Tempo, Eigener) = (p.Bezeichnung, p.Datei, p.Ordner, p.Phase, p.Prozent, p.Tempo, eigener);
        Rest = p.Rest.Length > 0 ? L($"{p.Rest} left", $"noch {p.Rest}") : "";
        Zeichen = p.Bezeichnung == Netz ? "\uE8AB" : p.Phase.StartsWith(L("fetching", "holt")) ? "\uE896" : p.Phase.StartsWith(L("copying", "kopiert")) ? "\uE898"
            : p.Phase.StartsWith(L("waiting", "wartet")) ? "\uE823" : Symbole.Konvertieren.Zeichen;
    }
}

public sealed partial class RechnerKarte(string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] private string _beschreibung = "";
    public ObservableCollection<PlatzZeile> Plaetze { get; } = [];

    public void Setze(IReadOnlyList<Platzstand> soll, bool eigener)
    {
        for (var i = 0; i < soll.Count; i++)
        {
            var da = Plaetze.Skip(i).FirstOrDefault(p => p.Schluessel == soll[i].Schluessel);
            if (da is null) Plaetze.Insert(i, da = new(soll[i].Schluessel));
            else if (Plaetze.IndexOf(da) is var alt && alt != i) Plaetze.Move(alt, i);
            da.Setze(soll[i], eigener);
        }
        while (Plaetze.Count > soll.Count) Plaetze.RemoveAt(Plaetze.Count - 1);
    }
}

/// <summary>Wartender Auftrag, entweder zum Konvertieren (alle Rechner) oder zum Synchronisieren (nur dieser).</summary>
public sealed record Wartend(Symbol Symbol, string Art, string Name, string Ordner, long Groesse, string Hinweis, Auftrag? Auftrag, Syncvorgang? Vorgang)
{
    public string GroesseText => Anzeige.Groesse(Groesse);
}

/// <summary>Woran sich Original und Ergebnis einer Konvertierung später wiederfinden lassen.</summary>
public sealed record Vergleichsauftrag(string Ordner, string? OrdnerD2, string Name, long OriginalBytes, long ErgebnisBytes);

/// <param name="Vergleich">null = es gibt nichts zu vergleichen, der Grund steht in <paramref name="OhneVergleich"/>.</param>
/// <param name="Konvertierung">Zeitpunkt in der gemeinsamen Liste, null = Vorgang nur auf diesem Rechner</param>
/// <param name="Ort">Ordner in der Bibliothek, um die Datei wiederzufinden</param>
public sealed record ErledigtZeile(DateTime Zeit, Symbol Symbol, string Aufgabe, string Name, string Ordner, string Rechner, Plakette Ergebnis, string Hinweis,
    Plakette? Bild, string BildText, Vergleichsauftrag? Vergleich, string OhneVergleich, DateTime? Konvertierung, string Ort)
{
    public string ZeitText => Zeit.ToLocalTime() is var t && t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString(L("MM-dd HH:mm", "dd.MM. HH:mm"));

    public bool HatBild => Bild is not null;
    /// <summary>Um wie viel das Ergebnis einer Konvertierung kleiner ist als sein Original, 0 = keine oder nichts ersetzt.</summary>
    public long Gespart { get; init; }

    public static ErledigtZeile Aus(Erledigt e) => new(e.Zeit, Symbole.Konvertieren, L($"Convert, {e.Stufe}", $"Konvertieren, {e.Stufe}"), e.Name, Anzeige.Ordner(e.Ordner), e.Rechner, Anzeige.Ergebnis(e), e.Hinweis,
        e.Bildqualitaet is { } b ? Anzeige.Bild(b) : e.NichtMessbar ? Anzeige.BildNichtMessbar : null, e.Bildqualitaet is { } c ? Anzeige.BildText(c) : Anzeige.BildNichtMessbarText,
        e.Ausgang is Ausgang.Ersetzt or Ausgang.Bereitgelegt ? new(e.Ordner, e.OrdnerD2, e.Name, e.VorherBytes, e.NachherBytes) : null,
        e.Ausgang == Ausgang.Verworfen ? L("The result saved too little and was not kept.", "Das Ergebnis sparte zu wenig und wurde nicht aufgehoben.") : L("The conversion failed, there is no result.", "Die Konvertierung ist fehlgeschlagen, es gibt kein Ergebnis."), e.Zeit, e.Ordner)
    { Gespart = e.Gespart };

    public static ErledigtZeile Aus(Syncvorgang v)
    {
        var (e, fertig) = (v.Eintrag, v.Stand == Vorgangsstand.Fertig);
        // Immer wenn es zwei Fassungen gab, lassen sie sich vergleichen, auch nach einer Entscheidung.
        var (alt, neu) = v.Plan.Aktion switch
        {
            SyncAktion.ErgebnisUebernehmen or SyncAktion.ErgebnisVerwerfen => (e.Original, e.Ergebnis),
            SyncAktion.D1Ersetzen => (e.D1, e.D2),
            SyncAktion.D2Ersetzen => (e.D2, e.D1),
            _ => (null, null),
        };
        var bild = Bildqualitaet.Aus(neu?.Info);
        return new(v.Beendet, Symbole.Aktion(v.Plan.Aktion, e.Einordnung), Anzeige.Aktion(v.Plan), e.Name, Anzeige.Ordner(e.Ordner), Environment.MachineName, v.Stand switch
        {
            Vorgangsstand.Fertig => alt is not null && neu?.Groesse < alt.Groesse && v.Plan.Aktion != SyncAktion.ErgebnisVerwerfen ? Anzeige.Kleiner(alt.Groesse, neu.Groesse) : new(L("done", "fertig"), Ton.Gut, Symbole.Fertig.Zeichen),
            Vorgangsstand.Abgebrochen => new(L("cancelled", "abgebrochen"), Ton.Neutral, Symbole.Uebersprungen.Zeichen),
            _ => new(L("failed", "fehlgeschlagen"), Ton.Fehler, Symbole.Fehler.Zeichen),
        }, v.Meldung, bild is null ? null : Anzeige.Bild(bild), bild is null ? "" : Anzeige.BildText(bild),
            alt is not null && neu is not null ? new(e.Ordner, e.D2?.Ordner, alt.Name, alt.Groesse, neu.Groesse) : null, L("There was only one version here, so nothing to compare.", "Hier gab es nur eine Fassung, also nichts zu vergleichen."), null, e.Ordner)
        {
            // Nur ein übernommenes Ergebnis ist eine Konvertierung. Ersetzen beim Synchronisieren zählt die Konvertierung nicht noch einmal.
            Gespart = fertig && v.Plan.Aktion == SyncAktion.ErgebnisUebernehmen && alt is not null && neu is not null ? Math.Max(0, alt.Groesse - neu.Groesse) : 0,
        };
    }
}

public sealed partial class WarteschlangeViewModel : ObservableObject
{
    private readonly HauptViewModel _haupt;
    private readonly DispatcherTimer _anzeige = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly DispatcherTimer _ablage = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly RechnerKarte _eigene = new(Environment.MachineName);
    private Momentaufnahme _stand = new([], [], []);
    private bool _siehtNach;

    public WarteschlangeViewModel(HauptViewModel haupt)
    {
        _haupt = haupt;
        Rechner = [_eigene];
        _anzeige.Tick += (_, _) => Zeige();
        _ablage.Tick += (_, _) => SieNach();
        _anzeige.Start();
        _ablage.Start();
        Zeige();
        SieNach();
    }

    private Sitzung S => _haupt.Sitzung;
    /// <summary>Was in einer der beiden Schlangen steht oder zuletzt fehlgeschlagen ist.</summary>
    private Dictionary<string, Schlangenstand> _bekannt = [];
    private object? _gemeldet;

    public Schlangenstand Stand(Eintrag e)
    {
        if (_bekannt.Count == 0) return Schlangenstand.Leer;
        if (_bekannt.TryGetValue(e.Kennung, out var s) && s.Aktion is not null || e.Original is not { } o) return s ?? Schlangenstand.Leer;
        return _bekannt.GetValueOrDefault(Quelle(o)) ?? s ?? _bekannt.GetValueOrDefault(Auftragsschluessel.Von(o)) ?? Schlangenstand.Leer;
    }

    private Dictionary<string, Schlangenstand> Sammle(IReadOnlyList<Syncvorgang> vorgaenge)
    {
        var d = new Dictionary<string, Schlangenstand>();
        // Fehlgeschlagenes nur, solange es unter "Erledigt" steht, und nur, wenn es seitdem nicht geklappt hat.
        foreach (var e in Aufgelistete().DistinctBy(e => e.Schluessel).Where(e => e.Ausgang == Ausgang.Fehlgeschlagen)) d[e.Schluessel] = new(null, false, e.Hinweis);
        foreach (var v in vorgaenge.Where(v => v.Stand == Vorgangsstand.Fehler)) d[v.Eintrag.Kennung] = new(null, false, v.Meldung);
        foreach (var v in vorgaenge.Where(v => v.Stand is Vorgangsstand.Wartet or Vorgangsstand.Laeuft)) d[v.Eintrag.Kennung] = new(v.Plan.Aktion, v.Stand == Vorgangsstand.Laeuft);
        foreach (var (a, bei) in _stand.Auftraege) d[Quelle(a.Quelle)] = new(SyncAktion.Konvertieren, bei is not null);
        return d;
    }

    /// <summary>Die Konvertierungen unter "Erledigt", jüngste zuerst.</summary>
    private IEnumerable<Erledigt> Aufgelistete() => _stand.Erledigte.Where(e => e.Zeit > S.Einstellungen.DieserRechner.ErledigtAufgeraeumtBis);
    private static string Quelle(Videodatei d) => $"Quelle {d.Seite}:{d.RelativerPfad}|{d.Groesse}".ToLowerInvariant();
    public int WartendeAuftraege { get; private set; }

    public ObservableCollection<RechnerKarte> Rechner { get; }
    public ObservableCollection<Wartend> Wartende { get; } = [];
    public ObservableCollection<ErledigtZeile> Erledigte { get; } = [];

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(NachVornCommand), nameof(EntfernenCommand))] private Wartend? _markiert;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OrdnerOeffnenCommand))] private ErledigtZeile? _markiertErledigt;
    /// <summary>Am Knopf "Bild vergleichen": was er tut, oder warum er gesperrt ist.</summary>
    [ObservableProperty] private string _vergleichText = L("First select a row.", "Wähle zuerst eine Zeile aus.");
    /// <summary>Sonst stünde in jeder Zeile derselbe Name.</summary>
    [ObservableProperty] private bool _mehrereRechner;
    [ObservableProperty] private string _wartendText = "";
    [ObservableProperty] private string _erledigtSumme = "";
    [ObservableProperty] private string _standText = "";
    [ObservableProperty] private string _stoerung = "";
    [ObservableProperty] private string _umschaltText = "";
    [ObservableProperty] private string _umschaltZeichen = "";
    [ObservableProperty] private bool _laeuft;
    /// <summary>Alles Laufende und Wartende, als Zahl an der Navigation.</summary>
    [ObservableProperty] private int _anzahl;

    /// <summary>Sieht sofort in der gemeinsamen Ablage nach, nicht erst im nächsten Takt.</summary>
    public async void SieNach()
    {
        if (_siehtNach) return;
        _siehtNach = true;
        try
        {
            (_stand, var geaendert) = await S.SieNachAsync();
            if (geaendert) _haupt.MerkeAenderung();
            Zeige();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Stoerung = L($"Job list cannot be reached: {e.Message}", $"Auftragsliste nicht erreichbar: {e.Message}"); }
        finally { _siehtNach = false; }
    }

    private void Zeige()
    {
        var k = S.Konverter;
        var vorgaenge = S.Schlange?.Vorgaenge ?? [];
        var plaetze = (k?.Laeuft == true ? k.Plaetze : []).ToList();
        if (vorgaenge.FirstOrDefault(v => v.Stand == Vorgangsstand.Laeuft) is { } l)
            plaetze.Add(new(PlatzZeile.Netz, l.Eintrag.Name, l.Eintrag.Ordner, l.Arbeit.Phase ?? "", l.Arbeit.Prozent, l.Arbeit.Tempo ?? "", l.Arbeit.Rest ?? "") { Schluessel = l.Eintrag.Kennung });
        _eigene.Setze(plaetze, true);
        _eigene.Beschreibung = L("this computer", "dieser Rechner") + (k?.Laeuft == true ? $", {Plaetze(k.GpuPlaetze, "GPU")}{(k.GpuPlaetze > 0 && k.CpuPlaetze > 0 ? L(" and ", " und ") : "")}{Plaetze(k.CpuPlaetze, "CPU")}" : "");

        foreach (var r in _stand.Andere)
        {
            var karte = Rechner.FirstOrDefault(x => x.Name == r.Rechner);
            if (karte is null) Rechner.Add(karte = new(r.Rechner));
            karte.Beschreibung = r.HaeltAn ? L("on the network, pausing", "im Netz, hält an") : L("on the network", "im Netz");
            karte.Setze(r.Plaetze, false);
        }
        foreach (var weg in Rechner.Where(x => x != _eigene && !_stand.Andere.Any(r => r.Rechner == x.Name)).ToList()) Rechner.Remove(weg);

        var laufend = plaetze.Select(p => p.Schluessel).ToHashSet();
        var wartend = vorgaenge.Where(v => v.Stand == Vorgangsstand.Wartet)
            .Select(v => new Wartend(Symbole.Aktion(v.Plan.Aktion, v.Eintrag.Einordnung), Anzeige.Aktion(v.Plan), v.Eintrag.Name, Anzeige.Ordner(v.Eintrag.Ordner), v.Eintrag.Leitdatei.Groesse, "", null, v))
            .Concat(_stand.Auftraege.Where(a => a.Bei is null && !laufend.Contains(a.Auftrag.Schluessel)).Select(a => new Wartend(Symbole.Konvertieren, L($"Convert, {a.Auftrag.Stufe}", $"Konvertieren, {a.Auftrag.Stufe}"),
                a.Auftrag.Quelle.Name, Anzeige.Ordner(a.Auftrag.Ordner), a.Auftrag.Quelle.Groesse, a.Auftrag.LetzterFehler.Length > 0 ? L($"Second attempt: {a.Auftrag.LetzterFehler}", $"Zweiter Versuch: {a.Auftrag.LetzterFehler}")
                    : !a.Auftrag.NurD1 && !S.Pfade.HatD2 ? L("Also applies to D2, which this computer does not know", "Gilt auch für D2, das dieser Rechner nicht kennt") : "", a.Auftrag, null))).ToList();
        Gleiche(Wartende, wartend);
        WartendText = wartend.Count == 0 ? L("Nothing waiting", "Nichts wartet")
            : L($"{Anzeige.Anzahl(wartend.Count, "job waiting", "jobs waiting")}, {Anzeige.Groesse(wartend.Sum(w => w.Groesse))}", $"{Anzeige.Anzahl(wartend.Count, "Auftrag wartet", "Aufträge warten")}, {Anzeige.Groesse(wartend.Sum(w => w.Groesse))}");
        Anzahl = wartend.Count + plaetze.Count;

        Gleiche(Erledigte, [.. vorgaenge.Where(v => v.Stand is Vorgangsstand.Fertig or Vorgangsstand.Fehler or Vorgangsstand.Abgebrochen).Select(ErledigtZeile.Aus)
            .Concat(Aufgelistete().Select(ErledigtZeile.Aus))
            .OrderByDescending(e => e.Zeit).Take(200)]);
        var konvertiert = Erledigte.Where(e => e.Gespart > 0).ToList();
        // Die Liste lässt sich aufräumen, die Summe der Bibliothek steht in den Dateien selbst und deshalb vorn.
        var insgesamt = _haupt.Zeilen.Sum(z => z.Gespart);
        ErledigtSumme = string.Join(" · ", new[]
        {
            insgesamt > 0 ? L($"Library: {Anzeige.Groesse(insgesamt)} saved", $"Bibliothek: {Anzeige.Groesse(insgesamt)} gespart") : "",
            konvertiert.Count == 0 ? "" : L($"List: {Anzeige.Anzahl(konvertiert.Count, "file", "files")} converted, {Anzeige.Groesse(konvertiert.Sum(e => e.Gespart))} smaller",
                $"Liste: {Anzeige.Anzahl(konvertiert.Count, "Datei", "Dateien")} konvertiert, {Anzeige.Groesse(konvertiert.Sum(e => e.Gespart))} kleiner"),
        }.Where(t => t.Length > 0));
        MehrereRechner = Rechner.Count > 1 || Erledigte.Any(e => e.Rechner != Environment.MachineName);

        Laeuft = k is { Laeuft: true, HaeltAn: false };
        WartendeAuftraege = wartend.Count(x => x.Auftrag is { } a && (a.NurD1 || S.Pfade.HatD2));
        (UmschaltText, UmschaltZeichen) = Laeuft ? (L("Finish running jobs, then pause", "Laufendes fertigstellen, dann Pause"), "\uE769") : (L("Start converting", "Konvertieren starten"), "\uE768");
        StandText = k is { Laeuft: true, HaeltAn: true } ? L("Pause as soon as running jobs are done", "Pause, sobald Laufendes fertig ist") : plaetze.Count > 0 ? k?.Laeuft == true ? L("Working", "Arbeitet") : L("Syncing", "Synchronisiert")
            : WartendeAuftraege == 0 ? L("Nothing to do", "Nichts zu tun") : Laeuft ? L("Starting soon", "Beginnt gleich") : L("Paused", "Pause");
        // Steht der Konverter und wartet nichts mehr, ist der Grund von vorhin überholt.
        Stoerung = k is null || (!k.Laeuft && WartendeAuftraege == 0) ? "" : k.Stoerung;
        UmschaltenCommand.NotifyCanExecuteChanged();
        AufraeumenCommand.NotifyCanExecuteChanged();
        AllesAbbrechenCommand.NotifyCanExecuteChanged();
        var bekannt = Sammle(vorgaenge);
        var neu = (Anzahl, WartendeAuftraege, Laeuft, Stoerung);
        if (!neu.Equals(_gemeldet) || bekannt.Count != _bekannt.Count || bekannt.Any(p => _bekannt.GetValueOrDefault(p.Key) != p.Value))
        {
            (_gemeldet, _bekannt) = (neu, bekannt);
            _haupt.ZeigeSchlange();
        }

        static string Plaetze(int n, string art) => n == 0 ? "" : $"{n} × {art}";
    }

    /// <summary>Ändert nur, was sich unterscheidet. Sonst sprängen Markierung und Blätterstand im Sekundentakt.</summary>
    private static void Gleiche<T>(ObservableCollection<T> ist, IReadOnlyList<T> soll) where T : notnull
    {
        var bleibt = soll.ToHashSet();
        for (var i = ist.Count - 1; i >= 0; i--) if (!bleibt.Contains(ist[i])) ist.RemoveAt(i);
        for (var i = 0; i < soll.Count; i++)
        {
            if (i < ist.Count && ist[i].Equals(soll[i])) continue;
            if (ist.IndexOf(soll[i]) is > 0 and var alt) ist.Move(alt, i);
            else ist.Insert(i, soll[i]);
        }
        while (ist.Count > soll.Count) ist.RemoveAt(ist.Count - 1);
    }

    private bool KannUmschalten() => S.Konverter is { Laeuft: true } k ? !k.HaeltAn : WartendeAuftraege > 0;

    [RelayCommand(CanExecute = nameof(KannUmschalten))]
    private Task UmschaltenAsync() => _haupt.VersucheAsync(async () =>
    {
        if (S.Konverter is { Laeuft: true } k) k.HalteAn();
        else await S.StarteKonverterAsync();
        Zeige();
    });

    [RelayCommand]
    private void Abbrechen(PlatzZeile? p)
    {
        if (p is null || !_haupt.Bestaetigt(new(L("Cancel", "Abbrechen"), L($"Cancel {p.Datei} and remove it from the queue? The originals stay unchanged.",
            $"{p.Datei} abbrechen und aus der Warteschlange nehmen? Die Originale bleiben unverändert."), [], L("Cancel job", "Abbrechen")))) return;
        if (S.Schlange?.Vorgaenge.FirstOrDefault(v => v.Stand == Vorgangsstand.Laeuft && v.Eintrag.Kennung == p.Schluessel) is { } v) S.Schlange.BrichAb(v);
        else S.Konverter?.Entferne(p.Schluessel);
    }

    private bool KannAllesAbbrechen() => Anzahl > 0 && !_haupt.StelltEin;

    [RelayCommand(CanExecute = nameof(KannAllesAbbrechen))]
    private Task AllesAbbrechenAsync() => _haupt.VersucheAsync(async () =>
    {
        var (laufend, wartend) = (_eigene.Plaetze.Count, Wartende.Count);
        var text = (laufend, wartend) switch
        {
            (0, _) => Anzeige.Anzahl(wartend, L("waiting job", "wartenden Auftrag"), L("waiting jobs", "wartende Aufträge")),
            (_, 0) => Anzeige.Anzahl(laufend, L("running job", "laufenden Auftrag"), L("running jobs", "laufende Aufträge")),
            _ => L($"{Anzeige.Anzahl(laufend, "running", "running")} and {Anzeige.Anzahl(wartend, "waiting job", "waiting jobs")}",
                $"{Anzeige.Anzahl(laufend, "laufenden", "laufende")} und {Anzeige.Anzahl(wartend, "wartenden Auftrag", "wartende Aufträge")}"),
        };
        if (!_haupt.Bestaetigt(new(L("Cancel all", "Alles abbrechen"), L($"Cancel {text} and remove them from the queue?\nWhat is already finished stays. All other originals stay unchanged.",
                $"{text} abbrechen und aus der Warteschlange nehmen?\nWas schon fertig ist, bleibt. Alle anderen Originale bleiben unverändert.")
            + (Rechner.Count > 1 ? L("\nThe queue applies to all computers. What others are working on right now continues there.", "\nDie Warteschlange gilt für alle Rechner. Was andere gerade bearbeiten, läuft dort weiter.") : ""),
            [], L("Cancel all", "Alles abbrechen")))) return;
        _haupt.Meldung = L("Cancelling ...", "Bricht ab ...");
        var andere = await S.BrichAllesAbAsync();
        _haupt.Meldung = L("All cancelled.", "Alles abgebrochen.") + (andere > 0 ? L($" {Anzeige.Anzahl(andere, "job continues", "jobs continue")} on other computers.",
            $" {Anzeige.Anzahl(andere, "Auftrag läuft", "Aufträge laufen")} auf anderen Rechnern weiter.") : "");
        SieNach();
    });

    private bool IstAuftrag() => Markiert?.Auftrag is not null;
    private bool HatMarkierung() => Markiert is not null;

    [RelayCommand(CanExecute = nameof(IstAuftrag))]
    private Task NachVornAsync() => _haupt.VersucheAsync(async () =>
    {
        var vorn = Math.Min(0, _stand.Auftraege.Min(a => a.Auftrag.Rang)) - 1;
        var a = Markiert!.Auftrag!;
        await Task.Run(() => S.Ablage!.Aendere(a with { Rang = vorn }));
        SieNach();
    });

    [RelayCommand(CanExecute = nameof(HatMarkierung))]
    private Task EntfernenAsync() => _haupt.VersucheAsync(async () =>
    {
        if (Markiert?.Vorgang is { } v) S.Schlange!.BrichAb(v);
        else if (Markiert?.Auftrag is { } a && !await Task.Run(() => S.Ablage!.Entferne(a))) _haupt.Meldung = L("The job is already being worked on.", "Der Auftrag wird schon bearbeitet.");
        SieNach();
    });

    private bool KannAufraeumen() => Erledigte.Count > 0;

    /// <summary>Bis zum jüngsten angezeigten Eintrag statt bis jetzt: Was inzwischen dazukam, hat noch niemand gesehen.</summary>
    [RelayCommand(CanExecute = nameof(KannAufraeumen))]
    private Task AufraeumenAsync() => _haupt.VersucheAsync(() =>
    {
        S.RaeumeErledigteAuf(Erledigte.Max(e => e.Konvertierung));
        Zeige();
        return Task.CompletedTask;
    });

    private bool _dateienFehlen;
    private bool KannVergleichen() => MarkiertErledigt?.Vergleich is not null && !_dateienFehlen;

    /// <summary>Ob beide Dateien noch da sind, zeigt erst ein Blick auf die Laufwerke. Bis dahin ist der Knopf frei.</summary>
    async partial void OnMarkiertErledigtChanged(ErledigtZeile? value)
    {
        _dateienFehlen = false;
        VergleichText = value is null ? L("First select a row.", "Wähle zuerst eine Zeile aus.") : value.Vergleich is null ? value.OhneVergleich : L("Play original and result side by side", "Original und Ergebnis nebeneinander abspielen");
        VergleichenCommand.NotifyCanExecuteChanged();
        if (value?.Vergleich is not { } v) return;
        try { await FindeAsync(v); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SyncFehler)
        {
            if (MarkiertErledigt != value) return;
            (_dateienFehlen, VergleichText) = (true, e.Message);
            VergleichenCommand.NotifyCanExecuteChanged();
        }
    }

    private bool HatErledigte() => MarkiertErledigt is not null;

    [RelayCommand(CanExecute = nameof(HatErledigte))]
    private Task OrdnerOeffnenAsync() => _haupt.VersucheAsync(async () =>
    {
        var e = MarkiertErledigt!;
        await _haupt.ZeigeImOrdnerAsync(await Task.Run(() => S.FindeErledigte(e.Ort, e.Name, e.Vergleich?.ErgebnisBytes)));
    });

    private Task<(string Original, string Ergebnis)> FindeAsync(Vergleichsauftrag v) =>
        Task.Run(() => S.FindeVergleich(v.Ordner, v.OrdnerD2, v.Name, v.OriginalBytes, v.ErgebnisBytes));

    [RelayCommand(CanExecute = nameof(KannVergleichen))]
    private Task VergleichenAsync() => _haupt.VersucheAsync(async () =>
    {
        // Neu suchen: Seit dem Markieren kann über das Ergebnis entschieden worden sein.
        var v = MarkiertErledigt!.Vergleich!;
        var (original, ergebnis) = await FindeAsync(v);
        await _haupt.VergleicheAsync(original, ergebnis, v.Name);
    });

    [RelayCommand]
    private Task ProtokolleOeffnenAsync() => _haupt.VersucheAsync(async () =>
    {
        var ordner = await Task.Run(() => S.Protokoll.Ordner);
        if (Directory.Exists(ordner)) await _haupt.OeffneAsync(ordner);
        else _haupt.Meldung = L("There are no logs yet. The first one is created with the first job.", "Es gibt noch keine Protokolle. Das erste entsteht mit dem ersten Auftrag.");
    });
}
