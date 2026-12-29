using System.Globalization;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Kern.Konvertierung;

/// <summary>Arbeitet die gemeinsame Auftragsliste auf diesem Rechner ab.
/// Ablauf je Auftrag: Quelle holen (nur GPU), encodieren, prüfen, markieren, einsetzen.</summary>
public sealed class Konverter
{
    private const int HoechstensVersuche = 2;
    /// <summary>So viele Fehlschläge hintereinander liegen nicht mehr an den Dateien.</summary>
    private const int FehlschlaegeBisHalt = 3;

    private enum Abschnitt { Vorab, Encode, Abschluss }

    private sealed class Arbeit(Auftrag auftrag, Reservierung bei, Recheneinheit einheit, CancellationToken alles)
    {
        private readonly Lock _sperre = new();
        private Arbeitsstand _stand = new(L("starting", "beginnt"), 0);
        public Auftrag Auftrag { get; set; } = auftrag;
        public Reservierung Bei => bei;
        public Recheneinheit Einheit => einheit;
        public CancellationTokenSource Abbruch { get; } = CancellationTokenSource.CreateLinkedTokenSource(alles);
        public volatile bool Entfernen;
        public volatile Abschnitt Abschnitt;
        public volatile int Platz;
        /// <summary>Worauf gerade gewartet wird, wenn ein Laufwerk voll ist.</summary>
        public volatile string Platzmangel = "";
        public volatile bool NichtMessbar;
        public Arbeitsstand Stand { get { lock (_sperre) return _stand; } }
        public void Melde(Arbeitsstand s) { lock (_sperre) _stand = s; }
        public void Sage(string phase) => Melde(new(phase, 0));
    }

    private readonly AppEinstellungen _einstellungen;
    private readonly GemeinsameEinstellungen _regeln;
    private readonly RechnerEinstellungen _rechner;
    private readonly Pfade _pfade;
    private readonly HandBrake _handbrake;
    private readonly string? _ffmpeg;
    private readonly MedienLeser _leser;
    private readonly CvSchreiber? _schreiber;
    private readonly Synchronisierer _sync;
    private readonly Auftragsablage _ablage;
    private readonly Leitung _leitung;
    private readonly Protokoll _protokoll;
    private readonly Rechenplan _plan;
    private readonly EncoderFund? _cpu, _gpu;

    private readonly Lock _sperre = new();
    private readonly List<Arbeit> _aktiv = [];
    private readonly SemaphoreSlim _wecker = new(0);
    private readonly CancellationTokenSource _alles = new(), _vorab = new();
    private Task? _schleife;
    private int _fehlschlaege;
    private bool _geweckt;

    public Konverter(AppEinstellungen einstellungen, HandBrake handbrake, string? ffmpeg, MedienLeser leser, CvSchreiber? schreiber,
        Synchronisierer sync, Auftragsablage ablage, Leitung leitung, Protokoll protokoll)
    {
        (_einstellungen, _regeln, _pfade, _handbrake, _ffmpeg, _leser, _schreiber, _sync, _ablage, _leitung, _protokoll) =
            (einstellungen, einstellungen.Gemeinsam, new(einstellungen), handbrake, ffmpeg, leser, schreiber, sync, ablage, leitung, protokoll);
        var r = einstellungen.DieserRechner;
        // Beide Encoder werden gesucht, auch ohne Platz: Die Zahl der Plätze lässt sich im laufenden Betrieb ändern.
        _cpu = handbrake.Suche(EncoderVorgabe.X265);
        _gpu = handbrake.Suche(EncoderVorgabe.FuerGrafikkarte(r.Grafikkarte));
        _rechner = new()
        {
            Grafikkarte = r.Grafikkarte, ReserveGb = r.ReserveGb, Zwischenspeicher = r.Zwischenspeicher, CpuNurDynamischesHdr = r.CpuNurDynamischesHdr,
        };
        SetzePlaetze(r);
        if (_rechner.CpuPlaetze + _rechner.GpuPlaetze == 0) throw new SyncFehler(L("No slot for converting: neither x265 nor the graphics card encoder is set up and available.", "Kein Platz zum Konvertieren: Weder x265 noch der Encoder der Grafikkarte ist eingestellt und vorhanden."));
        _plan = new(_regeln, _rechner, _cpu, _gpu, Environment.ProcessorCount);
    }

    /// <summary>Plätze ohne passenden Encoder gibt es nicht.</summary>
    private void SetzePlaetze(RechnerEinstellungen r)
    {
        lock (_sperre) (_rechner.CpuPlaetze, _rechner.GpuPlaetze) = (_cpu is null ? 0 : r.CpuPlaetze, _gpu is null ? 0 : r.GpuPlaetze);
    }

    /// <summary>Gespeicherte Einstellungen im laufenden Betrieb. Nur die Zahl der Plätze gilt sofort: Mehr Plätze werden gleich
    /// belegt, bei weniger laufen die Encodes fertig, und ein neuer beginnt erst, wenn die Zahl unterschritten ist.
    /// Alles andere gilt ab dem nächsten Start.</summary>
    public void Uebernimm(RechnerEinstellungen r)
    {
        SetzePlaetze(r);
        if (CpuPlaetze + GpuPlaetze == 0) HalteAn();
        else _wecker.Release();
    }

    /// <summary>Kommt aus einem Hintergrundthread.</summary>
    public event Action<Erledigt>? Abgeschlossen;

    public bool HaeltAn => _vorab.IsCancellationRequested;
    public bool Laeuft => _schleife is { IsCompleted: false };
    public int CpuPlaetze { get { lock (_sperre) return _rechner.CpuPlaetze; } }
    public int GpuPlaetze { get { lock (_sperre) return _rechner.GpuPlaetze; } }
    /// <summary>Warum gerade nichts vorangeht, leer = alles in Ordnung.</summary>
    public string Stoerung
    {
        get
        {
            if (_stoerung.Length > 0) return _stoerung;
            lock (_sperre) return _aktiv.Select(a => a.Platzmangel).FirstOrDefault(p => p.Length > 0) ?? "";
        }
        private set => _stoerung = value;
    }
    private volatile string _stoerung = "";

    public IReadOnlyList<Platzstand> Plaetze
    {
        get
        {
            lock (_sperre)
                return [.. _aktiv.OrderBy(a => a.Abschnitt != Abschnitt.Encode).ThenBy(a => a.Einheit == Recheneinheit.Cpu).ThenBy(a => a.Platz).Select(a =>
                {
                    var s = a.Stand;
                    var name = a.Einheit == Recheneinheit.Gpu ? "GPU" : "CPU";
                    return new Platzstand(a.Abschnitt switch { Abschnitt.Encode => $"{name} {a.Platz}", Abschnitt.Vorab => L($"{name} (next)", $"{name} (als Nächstes)"), _ => L($"{name} (finishing)", $"{name} (Abschluss)") },
                        a.Auftrag.Quelle.Name, a.Auftrag.Ordner, s.Phase, s.Prozent, s.Tempo, s.Rest) { Schluessel = a.Auftrag.Schluessel };
                })];
        }
    }

    public void Starte() => _schleife ??= Task.Run(SchleifeAsync);

    /// <summary>Nimmt nichts Neues mehr an, laufende Encodes werden fertig.</summary>
    public void HalteAn() { _vorab.Cancel(); _wecker.Release(); }

    /// <summary>Bricht alles ab. Die Aufträge bleiben in der Liste, fertige Encodes werden beim nächsten Mal eingesetzt.</summary>
    public async Task BrichAbAsync()
    {
        _vorab.Cancel();
        _alles.Cancel();
        _wecker.Release();
        if (_schleife is not null) await _schleife;
    }

    public Task WarteAsync() => _schleife ?? Task.CompletedTask;

    /// <summary>Neue Aufträge gleich ansehen, statt auf die nächste Runde zu warten.</summary>
    /// <returns>false, wenn er nichts mehr annimmt. Dann braucht es einen neuen Konverter.</returns>
    public bool Wecke()
    {
        lock (_sperre)
        {
            if (HaeltAn || !Laeuft) return false;
            _geweckt = true;
        }
        _wecker.Release();
        return true;
    }

    /// <summary>Bricht alles Laufende ab und nimmt es aus der Liste. Danach ist der Konverter zu Ende.</summary>
    public async Task EntferneAlleAsync()
    {
        HalteAn();
        Arbeit[] aktiv;
        lock (_sperre) aktiv = [.. _aktiv];
        foreach (var w in aktiv)
        {
            w.Entfernen = true;
            w.Abbruch.Cancel();
        }
        await WarteAsync();
    }

    /// <summary>Bricht einen laufenden Auftrag ab und nimmt ihn aus der Liste.</summary>
    public void Entferne(string schluessel)
    {
        lock (_sperre)
            if (_aktiv.FirstOrDefault(a => a.Auftrag.Schluessel == schluessel) is { } w)
            {
                w.Entfernen = true;
                w.Abbruch.Cancel();
            }
    }

    // --- Verteilung -------------------------------------------------------------------

    private async Task SchleifeAsync()
    {
        DateTime gemeldet = default, gelebt = DateTime.UtcNow;
        var ersteRunde = true;
        var leer = 0;
        while (true)
        {
            Arbeit[] aktiv;
            lock (_sperre)
            {
                aktiv = [.. _aktiv];
                if (_geweckt) (leer, _geweckt) = (0, false);
            }
            if (HaeltAn && aktiv.Length == 0) break;
            try
            {
                if (ersteRunde)
                {
                    Directory.CreateDirectory(_ablage.Ordner);
                    _ablage.GibEigeneFrei();
                    ersteRunde = false;
                }
                if (DateTime.UtcNow - gemeldet > TimeSpan.FromSeconds(10))
                {
                    gemeldet = DateTime.UtcNow;
                    _ablage.Melde(Plaetze, HaeltAn);
                }
                if (DateTime.UtcNow - gelebt > TimeSpan.FromSeconds(30))
                {
                    gelebt = DateTime.UtcNow;
                    foreach (var a in aktiv) _ablage.Lebenszeichen(a.Bei);
                }
                if (_fehlschlaege < FehlschlaegeBisHalt) Stoerung = "";
                if (!HaeltAn)
                {
                    // Fehlt der Ordner, ist das Netz weg und die Liste nur scheinbar leer.
                    var (gefunden, passtNicht) = Verteile();
                    leer = gefunden || aktiv.Length > 0 || !Directory.Exists(_ablage.Ordner) ? 0 : leer + 1;
                    // Erst beim dritten Blick: Eine Datei der Liste kann gerade geschrieben werden.
                    if (leer >= 3 && BeendeWennUngestoert())
                    {
                        if (passtNicht > 0) Stoerung = L($"{(passtNicht == 1 ? "One job fits" : $"{passtNicht} jobs fit")} no slot on this computer, see Settings under “Simultaneously on the CPU” and “GPU”.",
                            $"{(passtNicht == 1 ? "Ein Auftrag passt" : $"{passtNicht} Aufträge passen")} auf keinen Platz dieses Rechners, siehe Einstellungen unter „Gleichzeitig auf der CPU“ und „GPU“.");
                        break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Stoerung = L($"Job list cannot be reached: {e.Message}", $"Auftragsliste nicht erreichbar: {e.Message}");
            }
            await _wecker.WaitAsync(TimeSpan.FromSeconds(2));
        }
        _ablage.MeldeAb();
        _leser.SpeichereZwischenstand();
    }

    /// <summary>Unter derselben Sperre wie <see cref="Wecke"/>, sonst bliebe ein gerade eingestellter Auftrag liegen.</summary>
    private bool BeendeWennUngestoert()
    {
        lock (_sperre)
        {
            if (_geweckt) return false;
            _vorab.Cancel();
            return true;
        }
    }

    /// <returns>Ob es für diesen Rechner etwas zu tun gab, und wie viele Aufträge er nicht übernehmen kann.</returns>
    private (bool Gefunden, int PasstNicht) Verteile()
    {
        if (!Frei(Recheneinheit.Gpu) && !Frei(Recheneinheit.Cpu)) return (true, 0);
        var gefunden = false;
        // Wer selbst kein D2 kennt, kann es auch nicht beliefern. Das bleibt den anderen Rechnern.
        var vorrat = _ablage.Liste().Where(x => x.Bei is null && x.Auftrag.Quelle.Info?.Video is not null && (x.Auftrag.NurD1 || _pfade.HatD2)).Select(x => x.Auftrag).ToList();
        foreach (var einheit in (Recheneinheit[])[Recheneinheit.Gpu, Recheneinheit.Cpu])
            while (Frei(einheit) && Waehle(vorrat, einheit) is { } a)
            {
                gefunden = true;
                vorrat.Remove(a);
                if (_ablage.Reserviere(a.Schluessel) is not { } bei) continue;
                // Zwischen Liste und Reservierung kann ihn ein anderer Rechner erledigt haben.
                if (_ablage.Lade(a.Schluessel) is not { Quelle.Info.Video: not null } jetzt)
                {
                    _ablage.Gib(bei);
                    continue;
                }
                var w = new Arbeit(jetzt, bei, einheit, _alles.Token);
                bool zuSpaet;
                lock (_sperre) if (!(zuSpaet = HaeltAn)) _aktiv.Add(w);
                if (zuSpaet)
                {
                    _ablage.Gib(bei);
                    return (true, 0);
                }
                _ = Task.Run(() => BearbeiteAsync(w));
            }
        return (gefunden, vorrat.Count);
    }

    /// <summary>Je GPU-Platz ein Auftrag, dazu einer im Voraus, damit die Karte nicht auf das Netz wartet. Im Abschluss
    /// darf sich nicht beliebig viel stauen, sonst läuft der Zwischenspeicher voll.</summary>
    private bool Frei(Recheneinheit einheit)
    {
        lock (_sperre)
        {
            var meine = _aktiv.Where(a => a.Einheit == einheit).ToList();
            var (plaetze, voraus) = einheit == Recheneinheit.Gpu ? (_rechner.GpuPlaetze, 1) : (_rechner.CpuPlaetze, 0);
            return plaetze > 0 && meine.Count(a => a.Abschnitt != Abschnitt.Abschluss) < plaetze + voraus &&
                   meine.Count(a => a.Abschnitt == Abschnitt.Abschluss) <= plaetze + 1;
        }
    }

    private Auftrag? Waehle(List<Auftrag> vorrat, Recheneinheit einheit)
    {
        int belegt;
        lock (_sperre) belegt = Math.Min(_rechner.GpuPlaetze, _aktiv.Count(a => a.Einheit == Recheneinheit.Gpu && a.Abschnitt != Abschnitt.Abschluss));
        // Was der Benutzer vorgezogen hat, kommt vor der Regel "4K zuerst".
        foreach (var teil in (List<Auftrag>[])[[.. vorrat.Where(a => a.Rang < 0)], vorrat])
            if (_plan.Naechster([.. teil.Select(a => a.Quelle.Info!.Video!)], einheit, belegt) is >= 0 and var i) return teil[i];
        return null;
    }

    // --- Ein Auftrag --------------------------------------------------------------------

    private async Task BearbeiteAsync(Arbeit w)
    {
        var a = w.Auftrag;
        var beginn = DateTime.UtcNow;
        Erledigt? ergebnis = null;
        try
        {
            ergebnis = await KonvertiereAsync(w, beginn);
            _fehlschlaege = 0;
        }
        catch (OperationCanceledException)
        {
            Still(() => { if (w.Entfernen) _ablage.Entferne(a, w.Bei); else _ablage.Gib(w.Bei); });
        }
        catch (Exception e)
        {
            // Ein Netzausfall ist kein Fehlschlag der Datei.
            if (!Directory.Exists(_pfade.Wurzel(a.Quelle.Seite)) || !Directory.Exists(_pfade.D1))
            {
                Stoerung = L($"Library cannot be reached: {e.Message}", $"Bibliothek nicht erreichbar: {e.Message}");
                Still(() => _ablage.Gib(w.Bei));
                await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(30), _vorab.Token));
            }
            else if (a.Versuche + 1 < HoechstensVersuche && File.Exists(_pfade.Voll(a.Quelle)))
                Still(() =>
                {
                    _ablage.Aendere(a with { Versuche = a.Versuche + 1, LetzterFehler = e.Message });
                    _ablage.Gib(w.Bei);
                });
            else ergebnis = Erledige(w, beginn, Ausgang.Fehlgeschlagen, 0, "", e.Message);

            if (Interlocked.Increment(ref _fehlschlaege) >= FehlschlaegeBisHalt)
            {
                Stoerung = L($"{_fehlschlaege} failures in a row, so it stopped. Last: {e.Message}", $"{_fehlschlaege} Fehlschläge hintereinander, deshalb angehalten. Zuletzt: {e.Message}");
                HalteAn();
            }
        }
        if (ergebnis is not null)
        {
            Still(() => _ablage.SchliesseAb(w.Bei, ergebnis));
            _protokoll.Schreibe(Protokoll.Wort(ergebnis.Ausgang), "Convert", a.Quelle.RelativerPfad, ergebnis.NachherBytes, DateTime.UtcNow - beginn, ergebnis.Hinweis);
        }
        lock (_sperre) _aktiv.Remove(w);
        _wecker.Release();
        if (ergebnis is not null) Abgeschlossen?.Invoke(ergebnis);

        static void Still(Action tu)
        {
            // Ist die Ablage gerade weg, läuft die Reservierung von selbst ab.
            try { tu(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private Erledigt Erledige(Arbeit w, DateTime beginn, Ausgang ausgang, long nachher, string encoder, string hinweis, Bildqualitaet? bild = null)
    {
        var (a, q) = (w.Auftrag, w.Auftrag.Quelle);
        return new(DateTime.UtcNow, a.Schluessel, q.Name, a.Ordner, _ablage.Rechner, a.Stufe, ausgang, q.Groesse, nachher,
            (DateTime.UtcNow - beginn).TotalMinutes, encoder, hinweis) { OrdnerD2 = a.D2?.Ordner, Bildqualitaet = bild, NichtMessbar = bild is null && w.NichtMessbar };
    }

    private async Task<Erledigt> KonvertiereAsync(Arbeit w, DateTime beginn)
    {
        var (a, q, abbruch) = (w.Auftrag, w.Auftrag.Quelle, w.Abbruch.Token);
        var v = q.Info!.Video!;
        var quelle = _pfade.Voll(q);
        if (new FileInfo(quelle) is not { Exists: true } f || f.Length != q.Groesse) throw new SyncFehler(L("The source is missing or has changed.", "Die Quelle fehlt oder hat sich geändert."));
        // Ein Auftrag aus einer älteren Fassung kennt Drehung und Aufnahmeangaben noch nicht.
        if (a.Lesefassung < InfoSpeicher.Version && await _leser.LiesAsync(quelle, abbruch) is { Lesbar: true, Video: { } frisch } gelesen)
        {
            (q, v) = (q with { Info = gelesen }, frisch);
            w.Auftrag = a = a with { Quelle = q };
        }

        var lager = _pfade.Zwischenspeicher;
        Directory.CreateDirectory(lager);
        var stamm = $"{a.Schluessel}_{a.Stufe}";
        // Ist ein Encode fertig und nur das Einsetzen gescheitert, beginnt niemand von vorn.
        string fertigLokal = Path.Combine(lager, $"fertig_{stamm}.mkv"), fertigNetz = Path.Combine(_ablage.Ordner, $"fertig_{stamm}.mkv");
        var fertig = new[] { fertigLokal, fertigNetz }.FirstOrDefault(File.Exists);
        if (fertig is not null) return await SetzeEinAsync(w, beginn, fertig, fertig == fertigNetz);

        var wahl = _plan.Waehle(v, w.Einheit, a.Stufe);
        string? geholt = null;
        string? ausgabe = null;
        try
        {
            // Vorab heißt: noch ohne Platz. Wird angehalten, gehen diese Aufträge zurück in die Liste.
            using var vorab = CancellationTokenSource.CreateLinkedTokenSource(abbruch, _vorab.Token);
            await WarteAufPlatzAsync(w, vorab.Token);
            if (w.Einheit == Recheneinheit.Gpu) geholt = await HoleAsync(w, quelle, Path.Combine(lager, $"in_{a.Schluessel}{Path.GetExtension(q.Name)}"), vorab.Token);
            var lokal = geholt is not null;
            ausgabe = lokal ? Path.Combine(lager, $"aus_{a.Schluessel}.mkv") : _ablage.Teildatei(a.Schluessel);

            w.Sage(L("waiting for a free slot", "wartet auf einen freien Platz"));
            await NimmPlatzAsync(w, vorab.Token);
            Laufergebnis lauf;
            try
            {
                w.Sage(L("reading the source", "liest die Quelle ein"));
                lauf = await _handbrake.KonvertiereAsync(geholt ?? quelle, ausgabe, wahl, q, _regeln, a.Mindestersparnis(_regeln),
                    text => _protokoll.SchreibeLog(a.Schluessel, $"{Programm.Name} {Programm.Version}\n{text}"), w.Melde, abbruch);
            }
            finally
            {
                lock (_sperre) w.Abschnitt = Abschnitt.Abschluss;
                _wecker.Release();
            }
            if (lauf.Ausgang == Laufausgang.Gescheitert) throw new SyncFehler(lauf.Fehler);
            if (lauf.Ausgang == Laufausgang.ZuGross) return await VerwirfAsync(w, beginn, wahl, lauf);

            await PruefeUndMarkiereAsync(w, wahl, geholt ?? quelle, ausgabe);
            // Das Ergebnis tritt an die Stelle des Originals, auch in der Sortierung nach Datum. Wann konvertiert wurde, steht in CV_DATUM.
            File.SetLastWriteTimeUtc(ausgabe, f.LastWriteTimeUtc);
            fertig = lokal ? fertigLokal : fertigNetz;
            File.Move(ausgabe, fertig, overwrite: true);
        }
        finally
        {
            if (geholt is not null) Dateikopie.LoescheEigene(geholt);
            if (ausgabe is not null) Dateikopie.LoescheEigene(ausgabe);
        }
        return await SetzeEinAsync(w, beginn, fertig, fertig == fertigNetz);
    }

    /// <summary>Das Original bleibt und erhält einen Vermerk mit Einstellungen und Ergebnis. Damit gilt es als bearbeitet.
    /// Gelingt der Vermerk nicht, holt ihn der nächste Abgleich nach, die Angaben stehen auch unter Jobs\verworfen.</summary>
    private async Task<Erledigt> VerwirfAsync(Arbeit w, DateTime beginn, EncoderWahl wahl, Laufergebnis lauf)
    {
        var (a, q) = (w.Auftrag, w.Auftrag.Quelle);
        var mindestens = a.Mindestersparnis(_regeln);
        var versuch = new Versuch
        {
            Name = q.Name, Ordner = q.Ordner, Groesse = q.Vergleichsgroesse, Stufe = a.Stufe, Mindestersparnis = mindestens,
            Encoder = wahl.Id, Preset = wahl.Preset, Wert = wahl.Wert, HandBrake = CvMarkierung.Versionsnummer(_handbrake.Version),
            Ergebnisgroesse = lauf.Groesse, Abgebrochen = lauf.Vorzeitig, Zeit = DateTime.UtcNow, Rechner = _ablage.Rechner,
            App = CvMarkierung.App,
        };
        w.Sage(L("noting the result in the original", "vermerkt das Ergebnis im Original"));
        var fehler = await _sync.VermerkeAsync(versuch, [a.D1, a.NurD1 ? null : a.D2]);
        var hinweis = mindestens > 0 ? L($"Less than {mindestens:0} % savings, the original stays.", $"Weniger als {mindestens:0} % Ersparnis, das Original bleibt.") : L("Not smaller than the original, the original stays.", "Nicht kleiner als das Original, das Original bleibt.");
        if (fehler.Length > 0) hinweis += L($" Note not written: {fehler}", $" Vermerk nicht geschrieben: {fehler}");
        return Erledige(w, beginn, Ausgang.Verworfen, lauf.Groesse, wahl.Id, hinweis) with { Mindestersparnis = mindestens, Versuch = versuch };
    }

    /// <summary>Wartet, bis weniger Encodes dieser Art laufen, als es Plätze gibt. Gibt es keinen Platz dieser Art mehr,
    /// geht der Auftrag zurück in die Liste.</summary>
    private async Task NimmPlatzAsync(Arbeit w, CancellationToken abbruch)
    {
        while (true)
        {
            lock (_sperre)
            {
                var plaetze = w.Einheit == Recheneinheit.Gpu ? _rechner.GpuPlaetze : _rechner.CpuPlaetze;
                if (plaetze == 0) throw new OperationCanceledException(L("No slot of this kind left.", "Kein Platz dieser Art mehr."));
                if (_aktiv.Count(x => x.Einheit == w.Einheit && x.Abschnitt == Abschnitt.Encode) < plaetze)
                {
                    w.Platz = Enumerable.Range(1, 99).First(i => !_aktiv.Any(x => x.Einheit == w.Einheit && x.Abschnitt == Abschnitt.Encode && x.Platz == i));
                    w.Abschnitt = Abschnitt.Encode;
                    return;
                }
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500), abbruch);
        }
    }

    private long Erwartet(Auftrag a) =>
        a.Quelle.Groesse - (Ersparnis.Vorsichtig(a.Quelle.Info, a.Quelle.Groesse, _regeln.StufeMitNamen(a.Stufe).ErwarteteBpp) ?? 0);

    /// <summary>Die ersetzten Originale liegen weiter auf demselben Laufwerk. Es füllt sich also, bis der Benutzer die
    /// Sicherungen löscht. Dann lieber gar nicht erst anfangen, als stundenlang für nichts zu rechnen.</summary>
    private async Task WarteAufPlatzAsync(Arbeit w, CancellationToken abbruch)
    {
        while (true)
            try
            {
                Dateikopie.PruefePlatz(_ablage.Teildatei(w.Auftrag.Schluessel), Erwartet(w.Auftrag));
                w.Platzmangel = "";
                return;
            }
            catch (PlatzFehler e)
            {
                await WarteAufPlatzAsync(w, e, abbruch);
            }
    }

    private static Task WarteAufPlatzAsync(Arbeit w, PlatzFehler e, CancellationToken abbruch)
    {
        w.Platzmangel = e.Message + L(" As soon as you free up space, for example under Backups, it continues by itself.", " Sobald du Platz schaffst, zum Beispiel unter Sicherungen, geht es von selbst weiter.");
        w.Sage(L("waiting for free space", "wartet auf freien Platz"));
        return Task.Delay(TimeSpan.FromSeconds(10), abbruch);
    }

    /// <summary>Holt die Quelle in den Zwischenspeicher. null = kein Platz oder gescheitert, dann liest HandBrake direkt
    /// über das Netz. So wird eine gescheiterte Vorabholung auch nicht endlos wiederholt.</summary>
    private async Task<string?> HoleAsync(Arbeit w, string quelle, string ziel, CancellationToken abbruch)
    {
        var q = w.Auftrag.Quelle;
        w.Sage(L("waiting for the connection", "wartet auf die Leitung"));
        using var _ = await _leitung.NimmAsync(false, abbruch);
        if (Dateikopie.Frei(Path.GetDirectoryName(ziel)!) is { } frei && frei < _plan.Zwischenspeicherbedarf(q.Groesse, Erwartet(w.Auftrag))) return null;
        try
        {
            await Dateikopie.KopiereAsync(quelle, ziel, w.Melde, L("fetching the source", "holt die Quelle"), abbruch);
            return ziel;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SyncFehler) { return null; }
    }

    private async Task PruefeUndMarkiereAsync(Arbeit w, EncoderWahl wahl, string quelle, string ausgabe)
    {
        var (a, q, abbruch) = (w.Auftrag, w.Auftrag.Quelle, w.Abbruch.Token);
        w.Sage(L("checking the result", "prüft das Ergebnis"));
        var info = await _leser.LiesAsync(ausgabe, abbruch);
        if (!info.Lesbar || info.Video is null) throw new SyncFehler(L($"The result is not readable: {info.Fehler}", $"Das Ergebnis ist nicht lesbar: {info.Fehler}"));

        var hinweise = new List<string>();
        if (Ergebnisregeln.LaufzeitWeichtAb(q.Info!.DauerSek, info.DauerSek, _regeln))
            // CV_HINWEIS steht immer englisch in der Datei.
            hinweise.Add(string.Create(CultureInfo.InvariantCulture, $"Duration {info.DauerSek:0} s instead of {q.Info.DauerSek:0} s"));
        IReadOnlyList<Messpunkt>? bild = null;
        if (_ffmpeg is not null)
        {
            if (_regeln.DekodierprobeSek > 0)
                hinweise.AddRange((await Dekodierprobe.PruefeAsync(_ffmpeg, ausgabe, info.DauerSek, _regeln.DekodierprobeSek, abbruch, (quelle, q.Info.DauerSek)))
                    .Select(h => $"Decode test {h}"));
            if (_regeln.BildqualitaetPruefen)
            {
                bild = await Bildmessung.VmafAsync(_ffmpeg, quelle, ausgabe, q.Info, info, p => w.Melde(new(L("measuring the picture quality", "misst die Bildqualität"), p)), abbruch);
                w.NichtMessbar = bild is null;
            }
        }

        w.Sage(L("writing the marking", "schreibt die Markierung"));
        var tags = CvMarkierung.Tags(q, wahl, w.Einheit, a.Stufe, _handbrake.Version, _ablage.Rechner, DateTime.UtcNow).ToList();
        if (bild is not null) tags.AddRange(Bildqualitaet.Aus(bild).Tags());
        if (hinweise.Count > 0) tags.Add(new("CV_HINWEIS", string.Join("; ", hinweise)));
        tags.AddRange(CvMarkierung.Aufnahmeangaben(q.Info));
        if (_schreiber is null) return;
        // HandBrake setzt "forced" bei jeder Default-Spur und verliert die übrigen Kennzeichen. Bei anderer Anzahl ist die Zuordnung unklar.
        IReadOnlyList<UntertitelSpur>? untertitel = null;
        if (info.Untertitel.Count > 0 && info.Untertitel.Count == q.Info.Untertitel.Count)
            untertitel = await _leser.LiesNeuAsync(quelle, abbruch) is { Lesbar: true } frisch && frisch.Untertitel.Count == info.Untertitel.Count ? frisch.Untertitel : q.Info.Untertitel;
        // Scheitert das, erkennt das Einsetzen es am fehlenden Tag und hängt [ungetaggt] an den Namen.
        await _schreiber.SchreibeAsync(ausgabe, tags, abbruch, q.Info.AufgenommenUtc, untertitel);
    }

    /// <summary>Ersetzt die Originale, oder legt das Ergebnis zur Entscheidung bereit, wenn es einen Befund gibt.</summary>
    private async Task<Erledigt> SetzeEinAsync(Arbeit w, DateTime beginn, string fertig, bool aufNetz)
    {
        var (a, q, abbruch) = (w.Auftrag, w.Auftrag.Quelle, w.Abbruch.Token);
        lock (_sperre) w.Abschnitt = Abschnitt.Abschluss;
        var info = await _leser.LiesAsync(fertig, abbruch);
        if (!info.Lesbar)
        {
            Dateikopie.LoescheEigene(fertig);
            throw new SyncFehler(L($"The finished encode is not readable: {info.Fehler}", $"Das fertige Encode ist nicht lesbar: {info.Fehler}"));
        }
        var auffaellig = info.Cv("CV_HINWEIS").Length > 0 || Ergebnisregeln.LaufzeitWeichtAb(q.Info!.DauerSek, info.DauerSek, _regeln);
        var name = Path.GetFileNameWithoutExtension(q.Name) + Ergebnisregeln.Zusatz(auffaellig, info.Cv("CV_VERSION").Length > 0) + ".mkv";
        var neu = Bestand.Aus(new(fertig), Seite.D1, Path.Combine(Pfade.Ergebnisordner, a.Ordner)) with { Name = name, Info = info };
        var befunde = Paarvergleich.Vergleiche(q, neu, true, _regeln).Befunde;
        var plan = Aktionsregeln.Bestimme(new() { Einordnung = Einordnung.Ergebnis, D1 = a.D1, D2 = a.D2, Ergebnis = neu, Befunde = befunde }, _regeln);
        var hinweis = plan.Grund == Entscheidungsgrund.DynamischesHdrVerloren ? L("Dolby Vision or HDR10+ was dropped.", "Dolby Vision oder HDR10+ ist entfallen.")
            : plan.Grund != Entscheidungsgrund.Keiner ? befunde[0].Text
            : neu.IstUngetaggt ? L("The marking could not be written.", "Die Markierung ließ sich nicht schreiben.") : "";
        var ersetzen = _regeln.GleichErsetzen && hinweis.Length == 0;
        var bild = Bildqualitaet.Aus(info);

        while (true)
            try
            {
                w.Sage(L("waiting for the connection", "wartet auf die Leitung"));
                using var _ = await _leitung.NimmAsync(true, abbruch);
                w.Platzmangel = "";
                if (!_ablage.Gehoert(w.Bei)) throw new SyncFehler(L("Another computer has taken over the job.", "Ein anderer Rechner hat den Auftrag übernommen."));
                if (ersetzen)
                    try
                    {
                        await _sync.UebernehmeAsync(fertig, neu, a.Ordner, a.D1, a.D2, a.NurD1, aufNetz, w.Melde, abbruch);
                        if (a.AltesErgebnis is { } ueberholt && File.Exists(_pfade.Voll(ueberholt))) _sync.Sichere(ueberholt);
                        Dateikopie.LoescheEigene(fertig);
                        return Erledige(w, beginn, Ausgang.Ersetzt, neu.Groesse, info.Cv("CV_ENCODER"), "", bild);
                    }
                    catch (SyncFehler e) { (ersetzen, hinweis) = (false, e.Message); }
                if (a.AltesErgebnis is { } alt && File.Exists(_pfade.Voll(alt))) _sync.Sichere(alt);
                await _sync.LegeBereitAsync(fertig, neu, aufNetz, w.Melde, abbruch);
                Dateikopie.LoescheEigene(fertig);
                return Erledige(w, beginn, Ausgang.Bereitgelegt, neu.Groesse, info.Cv("CV_ENCODER"), hinweis, bild);
            }
            catch (PlatzFehler e) { await WarteAufPlatzAsync(w, e, abbruch); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Das Encode ist fertig und bleibt liegen, bis das Netz wieder da ist.
                w.Sage(L($"waiting for the network ({e.Message})", $"wartet auf das Netz ({e.Message})"));
                await Task.Delay(TimeSpan.FromSeconds(30), abbruch);
            }
    }
}
