using System.IO;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.App;

/// <summary>Was alle Rechner gerade tun, für die Warteschlange.</summary>
public sealed record Momentaufnahme(IReadOnlyList<(Auftrag Auftrag, Reservierung? Bei)> Auftraege, IReadOnlyList<Rechnerstand> Andere, IReadOnlyList<Erledigt> Erledigte);

/// <summary>Hält die Teile des Kerns zusammen, die während einer Sitzung leben. Kennt keine Oberfläche.</summary>
public sealed class Sitzung
{
    /// <summary>Neben den Einstellungen, für alles, was nicht nach D1 kann.</summary>
    public const string Protokollordner = "protokolle";

    private readonly Einstellungsspeicher _speicher;
    private readonly InfoSpeicher _infos;
    private readonly Leitung _leitung = new();
    private readonly HashSet<string> _bekannteErgebnisse = [];
    private CvSchreiber? _schreiber;
    private DateTime _beginn = DateTime.UtcNow;

    private readonly Func<Werkzeugkasten> _suche;

    /// <param name="suche">Nur zum Ausprobieren, sonst wird auf dem Rechner gesucht.</param>
    public Sitzung(string einstellungsdatei, Func<Werkzeugkasten>? suche = null)
    {
        _suche = suche ?? Werkzeugkasten.Suche;
        Winget = Werkzeug.Winget.Suche();
        _speicher = new(einstellungsdatei);
        _infos = new(Path.Combine(_speicher.Ordner, "medien.json"));
        Merkliste = new(Path.Combine(_speicher.Ordner, "entscheidungen.json"));
        Einstellungen = _speicher.Lade();
        Pfade = new(Einstellungen);
        Protokoll = NeuesProtokoll();
        SucheWerkzeuge();
        Verbinde();
    }

    public AppEinstellungen Einstellungen { get; private set; }
    public Pfade Pfade { get; private set; }
    public Werkzeugkasten Werkzeuge { get; private set; } = null!;
    /// <summary>Zum Installieren fehlender Werkzeuge, null = auf diesem Rechner nicht vorhanden.</summary>
    public string? Winget { get; set; }
    public MedienLeser? Leser { get; private set; }
    public Merkliste Merkliste { get; }
    public Protokoll Protokoll { get; private set; }
    /// <summary>Was die App auf diesem Rechner ablegt.</summary>
    public string Ordner => _speicher.Ordner;
    public Auftragsablage? Ablage { get; private set; }
    public Bestand? Bestand { get; private set; }
    public Synchronisierer? Sync { get; private set; }
    public Syncschlange? Schlange { get; private set; }
    public Konverter? Konverter { get; private set; }
    public Sicherung Sicherung => new(Pfade, Environment.MachineName);

    public bool Eingerichtet => Einstellungen.DieserRechner.IstEingerichtet && Leser is not null;
    public bool Arbeitet => Konverter?.Laeuft == true || Schlange?.Laeuft == true;

    /// <summary>Beide kommen aus Hintergrundthreads.</summary>
    public event Action<Erledigt>? KonvertierungFertig;
    public event Action<Syncvorgang>? SyncFertig;

    public void SucheWerkzeuge()
    {
        var hatteSchreiber = _schreiber is not null;
        Werkzeuge = _suche();
        Leser = Werkzeuge.FFprobe is { } p ? new(p, _infos) : null;
        _schreiber = Werkzeuge.MkvPropEdit is null ? null : CvSchreiber.Suche();
        // Sonst fehlte MKVToolNix nach dem Installieren bis zum nächsten Start der App.
        if (!hatteSchreiber && _schreiber is not null && Sync is not null && !Arbeitet) VerbindeSync(Bestand!);
    }

    private void VerbindeSync(Bestand bestand)
    {
        Sync = new(Einstellungen, bestand, Leser!, _schreiber, Environment.MachineName);
        Schlange = new(Sync, _leitung, Protokoll);
        Schlange.Beendet += v => SyncFertig?.Invoke(v);
    }

    private Protokoll NeuesProtokoll() => new(Pfade, Path.Combine(_speicher.Ordner, Protokollordner), Environment.MachineName);

    /// <summary>Für Kleinigkeiten der Oberfläche, die nur diesen Rechner betreffen.</summary>
    public void SpeichereRechner() => _speicher.SpeichereRechner(Gespeichert());

    private void Verbinde() => Ablage = Einstellungen.DieserRechner.IstEingerichtet ? new(Pfade.Auftraege, Environment.MachineName) : null;

    // --- Ohne D2: Ist die Kopie gerade nicht angeschlossen, etwa eine externe Platte, arbeitet die App bis zum nächsten
    // Einlesen nur mit D1. Alles in der Sitzung sieht dann einen leeren Pfad D2, gespeichert bleibt er.

    /// <summary>Der gespeicherte Pfad D2, solange ohne ihn gearbeitet wird, sonst null.</summary>
    public string? OhneD2 { get; private set; }

    /// <summary>Die Einstellungen, wie sie in der Datei stehen. Nur von ihnen darf eine Kopie zum Bearbeiten ausgehen.</summary>
    public AppEinstellungen Gespeichert()
    {
        if (OhneD2 is null) return Einstellungen;
        var e = JsonDatei.AusZeile<AppEinstellungen>(JsonDatei.Zeile(Einstellungen))!;
        e.DieserRechner.PfadD2 = OhneD2;
        return e;
    }

    /// <summary>D2 ist eingetragen, aber nicht erreichbar, D1 schon. Kann auf einer schlafenden Freigabe dauern.</summary>
    public Task<bool> FehltD2Async()
    {
        var p = new Pfade(Gespeichert());
        return Task.Run(() => p.HatD2 && Directory.Exists(p.D1) && !Directory.Exists(p.D2));
    }

    /// <summary>Wechselt zwischen der Arbeit mit und ohne D2. Was eingelesen war, gilt danach nicht mehr.</summary>
    /// <exception cref="SyncFehler">Es läuft noch etwas.</exception>
    public void ArbeiteOhneD2(bool ohne)
    {
        if (ohne == OhneD2 is not null) return;
        if (Arbeitet) throw new SyncFehler(L("This is only possible when nothing is running.", "Das geht erst, wenn nichts mehr läuft."));
        var e = Gespeichert();
        if (ohne)
        {
            OhneD2 = e.DieserRechner.PfadD2;
            e = JsonDatei.AusZeile<AppEinstellungen>(JsonDatei.Zeile(e))!;
            e.DieserRechner.PfadD2 = "";
        }
        else OhneD2 = null;
        (Einstellungen, Pfade) = (e, new(e));
        (Bestand, Sync, Schlange, Konverter, Protokoll) = (null, null, null, null, NeuesProtokoll());
        Verbinde();
    }

    /// <returns>true, wenn jetzt andere Bibliotheken gemeint sind und neu eingelesen werden muss.</returns>
    public bool Uebernimm(AppEinstellungen neu)
    {
        var bisher = new Pfade(Gespeichert());
        var andere = new Pfade(neu) is var p && (p.D1 != bisher.D1 || p.D2 != bisher.D2);
        if (andere && Arbeitet) throw new SyncFehler(L("The libraries can only be changed when nothing is running.", "Die Bibliotheken lassen sich erst wechseln, wenn nichts mehr läuft."));
        try { p.LegeOrdnerAn(); }
        // Ist eine schon eingerichtete Bibliothek gerade nicht da, sollen sich die übrigen Werte trotzdem speichern lassen.
        catch (IOException) when (!andere) { }
        if (andere)
        {
            // Beim ersten Verbinden mit D1 gelten die gemeinsamen Werte, die dort schon liegen. Erst lesen, dann schreiben.
            _speicher.SpeichereRechner(neu);
            neu = _speicher.Lade();
        }
        _speicher.Speichere(neu);
        if (andere) OhneD2 = null;
        // Ohne D2 weiterarbeiten, bis das nächste Einlesen sie wieder findet.
        else if (OhneD2 is not null)
        {
            OhneD2 = neu.DieserRechner.PfadD2;
            neu = JsonDatei.AusZeile<AppEinstellungen>(JsonDatei.Zeile(neu))!;
            neu.DieserRechner.PfadD2 = "";
            p = new(neu);
        }
        (Einstellungen, Pfade) = (neu, p);
        if (andere) (Bestand, Sync, Schlange, Konverter, Protokoll) = (null, null, null, null, NeuesProtokoll());
        else Konverter?.Uebernimm(neu.DieserRechner);
        Verbinde();
        return andere;
    }

    // --- Abgleich -----------------------------------------------------------------

    public async Task<AbgleichErgebnis> LiesEinAsync(IProgress<Fortschritt> fortschritt, CancellationToken abbruch)
    {
        var (alt, stand) = (Bestand, Bestand?.Stand ?? 0);
        var neu = await Task.Run(() => Bestand.Lies(Pfade, Einstellungen.Gemeinsam, n => fortschritt.Report(new(L($"{n:N0} videos found", $"{n:N0} Videos gefunden"), 0, 0)), abbruch), abbruch);
        // Erst umstellen, dann nachholen: Was dazwischen kopiert wird, steht so in jedem Fall im neuen Bestand.
        if (Sync is null) VerbindeSync(neu);
        else Sync.Bestand = neu;
        if (alt is not null) neu.HoleNach(alt, stand);
        Bestand = neu;
        return await WerteAusAsync(fortschritt, abbruch);
    }

    public Task<AbgleichErgebnis> WerteAusAsync(IProgress<Fortschritt>? fortschritt = null, CancellationToken abbruch = default) => Task.Run(() =>
        new Abgleicher(Einstellungen, Leser!, Merkliste).WerteAusAsync(Bestand!, Ablage!.Verworfene(), fortschritt, abbruch), abbruch);

    /// <summary>Liest die Ordner dieser Dateien neu, nachdem sie sich außerhalb der App geändert haben.</summary>
    public Task LiesNeuAsync(IEnumerable<(Seite Seite, string Ordner)> ordner) => Task.Run(() =>
    {
        foreach (var (s, o) in ordner.Distinct().ToList())
            try { Bestand?.LiesOrdnerNeu(Pfade, Einstellungen.Gemeinsam, s, o); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Der nächste volle Abgleich meldet es. */ }
    });

    // --- Konvertieren ----------------------------------------------------------------

    /// <param name="ausdruecklich">Gegen den Plan gewählt, siehe <see cref="Auftrag.OhneMindestersparnis"/>.</param>
    /// <returns>Anzahl der neuen Aufträge</returns>
    public Task<int> StelleEinAsync(IReadOnlyList<Eintrag> eintraege, Func<Eintrag, bool>? ausdruecklich = null) => Task.Run(() =>
        eintraege.Count(e => Ablage!.StelleEin(Auftrag.Aus(e, Einstellungen.Gemeinsam, ausdruecklich?.Invoke(e) == true))));

    public async Task StarteKonverterAsync()
    {
        if (Konverter?.Wecke() == true) return;
        if (Werkzeuge.HandBrake is null) throw new SyncFehler(L("HandBrakeCLI is missing, see Settings, Tools.", "HandBrakeCLI fehlt, siehe Einstellungen, Werkzeuge."));
        if (Sync is null) throw new SyncFehler(L("Scan first, the button for it is at the bottom left.", "Erst einlesen lassen, der Knopf dafür ist unten links."));
        if (Konverter is not null) await Konverter.WarteAsync();
        Konverter = new(Einstellungen, await HandBrake.OeffneAsync(Werkzeuge.HandBrake), Werkzeuge.FFmpeg, Leser!, _schreiber, Sync, Ablage!, _leitung, Protokoll);
        Konverter.Abgeschlossen += e => KonvertierungFertig?.Invoke(e);
        Konverter.Starte();
    }

    /// <summary>Bricht ab, was auf diesem Rechner läuft, und leert beide Schlangen.</summary>
    /// <returns>Anzahl der Aufträge, die andere Rechner noch bearbeiten.</returns>
    public async Task<int> BrichAllesAbAsync()
    {
        await Task.WhenAll(Konverter?.EntferneAlleAsync() ?? Task.CompletedTask, Schlange?.BrichAllesAbAsync() ?? Task.CompletedTask);
        if (Ablage is not { } ablage) return 0;
        return await Task.Run(() => ablage.Liste().Count(a => a.Bei is not null || !ablage.Entferne(a.Auftrag)));
    }

    /// <summary>Blendet alles Erledigte bis zu diesem Zeitpunkt aus, nur auf diesem Rechner und auch nach einem Neustart.</summary>
    public void RaeumeErledigteAuf(DateTime? bis)
    {
        Schlange?.RaeumeAuf();
        if (bis is not { } t) return;
        Einstellungen.DieserRechner.ErledigtAufgeraeumtBis = t;
        SpeichereRechner();
    }

    /// <summary>Stand aller Rechner. Merkt nebenbei, welche Ordner andere Rechner seit dem letzten Mal verändert haben.</summary>
    public async Task<(Momentaufnahme Stand, bool BestandGeaendert)> SieNachAsync()
    {
        if (Ablage is not { } ablage) return (new([], [], []), false);
        var m = await Task.Run(() => new Momentaufnahme(ablage.Liste(), ablage.AndereRechner(), ablage.Erledigte()));
        var neu = m.Erledigte.Where(e => e.Rechner != ablage.Rechner && e.Zeit > _beginn && _bekannteErgebnisse.Add($"{e.Schluessel} {e.Zeit:o}")).ToList();
        if (neu.Count == 0 || Bestand is null) return (m, false);
        await LiesNeuAsync(neu.SelectMany(e => new[]
        {
            (Seite.D1, e.Ordner), (Seite.D2, e.Ordner), (Seite.D2, e.OrdnerD2 ?? e.Ordner),
            (Seite.D1, Path.Combine(Pfade.Ergebnisordner, e.Ordner)),
        }));
        return (m, true);
    }

    public async Task BeendeAsync()
    {
        await Task.WhenAll(Konverter?.BrichAbAsync() ?? Task.CompletedTask, Schlange?.BrichAllesAbAsync() ?? Task.CompletedTask);
        _infos.Speichere();
    }

    // --- Bildvergleich -----------------------------------------------------------------

    /// <summary>Welche beiden Dateien sich zum Vergleich anbieten, links die ältere Fassung.</summary>
    public static (Videodatei Links, Videodatei Rechts)? Vergleichbar(Eintrag e) => e switch
    {
        { Einordnung: Einordnung.Unmarkiert } => e.Original == e.D1 ? (e.D1!, e.D2!) : (e.D2!, e.D1!),
        { Original: { } o, Konvertierte: { } k } => (o, k),
        { Einordnung: Einordnung.Abweichend or Einordnung.ZweiFassungen or Einordnung.Mehrdeutig, D1: { } a, D2: { } b } => (a, b),
        _ => null,
    };

    /// <summary>Original und Ergebnis einer Konvertierung, wo immer sie inzwischen liegen: in der Bibliothek, im
    /// Ergebnisordner oder in der Sicherung. Erkannt werden sie an Name und Größe.</summary>
    /// <param name="ordnerD2">Ordner auf D2, falls er abweicht</param>
    /// <exception cref="SyncFehler">Eine der beiden Dateien gibt es nicht mehr.</exception>
    public (string Original, string Ergebnis) FindeVergleich(string ordner, string? ordnerD2, string name, long originalBytes, long ergebnisBytes)
    {
        bool IstErgebnis(string n) => Bestand.Vergleichsname(n) == Bestand.Vergleichsname(name);
        bool IstOriginal(string n) => n.Equals(name, StringComparison.OrdinalIgnoreCase);
        var plaetze = Fassungen(ordner, ordnerD2, name);
        // Jüngste zuerst: Derselbe Film kann mehrmals konvertiert worden sein.
        var gesichert = Sicherung.Liste().Where(g => g.Groesse == originalBytes || g.Groesse == ergebnisBytes).Reverse().ToList();
        var original = Suche(IstOriginal, originalBytes) ?? throw new SyncFehler(L("The original no longer exists, not even in the backup.", "Das Original gibt es nicht mehr, auch nicht in der Sicherung."));
        var ergebnis = Suche(IstErgebnis, ergebnisBytes) ?? throw new SyncFehler(L("The result no longer exists or has changed since.", "Das Ergebnis gibt es nicht mehr oder es hat sich seitdem geändert."));
        return (original, ergebnis);

        string? Suche(Func<string, bool> passt, long bytes) => plaetze.FirstOrDefault(f => f.Length == bytes && passt(f.Name))?.FullName
            ?? (gesichert.FirstOrDefault(g => g.Groesse == bytes && passt(Path.GetFileName(g.Urspruenglich))) is { } g ? Sicherung.Voll(g) : null);
    }

    /// <summary>Alle Fassungen einer Datei in der Bibliothek und unter den wartenden Ergebnissen, D1 zuerst. Ergebnisse können eine
    /// andere Endung und Zusätze wie [pruefen] tragen.</summary>
    private List<FileInfo> Fassungen(string ordner, string? ordnerD2, string name)
    {
        var stamm = Bestand.Vergleichsname(name);
        return [.. Pfade.Seiten.Select(s => Path.Combine(Pfade.Wurzel(s), s == Seite.D2 ? ordnerD2 ?? ordner : ordner)).Append(Path.Combine(Pfade.Ergebnisse, ordner))
            .Select(p => new DirectoryInfo(p)).Where(d => d.Exists).SelectMany(d => d.EnumerateFiles(stamm + "*")).Where(f => Bestand.Vergleichsname(f.Name) == stamm)];
    }

    /// <summary>Was nach einem erledigten Vorgang jetzt da liegt: das Ergebnis, sonst die Datei selbst.</summary>
    /// <exception cref="SyncFehler">Es gibt sie dort nicht mehr.</exception>
    public string FindeErledigte(string ordner, string name, long? ergebnisBytes)
    {
        var da = Fassungen(ordner, null, name);
        return (da.FirstOrDefault(f => f.Length == ergebnisBytes) ?? da.FirstOrDefault())?.FullName ?? throw new SyncFehler(L($"{name} is no longer in this folder.", $"{name} liegt nicht mehr in diesem Ordner."));
    }

    public Task<Vergleichspaar> OeffneVergleichAsync(string links, string rechts) => Werkzeuge.FFmpeg is { } f && Leser is { } l
        ? Task.Run(() => Vergleichspaar.OeffneAsync(f, l, links, rechts)) : throw new SyncFehler(L("FFmpeg is missing, see Settings, Tools.", "FFmpeg fehlt, siehe Einstellungen, Werkzeuge."));
}
