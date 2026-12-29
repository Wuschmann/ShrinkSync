using System.Collections.Concurrent;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Tests;

/// <summary>Auftragsliste und echte kleine HandBrake-Läufe über die CPU.</summary>
public class KonverterTests
{
    private static Auftrag Auftrag(int nr) => new()
    {
        Schluessel = $"{nr:x12}", Ordner = "", Stufe = "Transparent",
        Quelle = new() { Seite = Seite.D1, Ordner = "", Name = $"{nr}.mkv", Groesse = nr, Info = new() { Video = new() { Breite = 640, Hoehe = 360 } } },
    };

    [Fact]
    public async Task JederAuftragGehtNurAnEinenRechner()
    {
        var ordner = Directory.CreateTempSubdirectory("videoabgleich_test_").FullName;
        try
        {
            var erste = new Auftragsablage(ordner, "R0");
            foreach (var i in Enumerable.Range(1, 60)) Assert.True(erste.StelleEin(Auftrag(i)));
            Assert.False(erste.StelleEin(Auftrag(1)));
            var bekommen = new ConcurrentBag<string>();
            await Task.WhenAll(Enumerable.Range(1, 8).Select(r => Task.Run(() =>
            {
                var a = new Auftragsablage(ordner, $"R{r}");
                foreach (var (auftrag, _) in a.Liste()) if (a.Reserviere(auftrag.Schluessel) is not null) bekommen.Add(auftrag.Schluessel);
            })));
            Assert.Equal(60, bekommen.Count);
            Assert.Equal(60, bekommen.Distinct().Count());
            Assert.All(erste.Liste(), x => Assert.NotNull(x.Bei));
        }
        finally { Directory.Delete(ordner, true); }
    }

    [Fact]
    public async Task VerwaisteReservierungUebernimmtGenauEiner()
    {
        var ordner = Directory.CreateTempSubdirectory("videoabgleich_test_").FullName;
        try
        {
            Auftragsablage Ablage(string name) => new(ordner, name, TimeSpan.FromMilliseconds(400));
            var tot = Ablage("TOT");
            tot.StelleEin(Auftrag(1));
            var alte = tot.Reserviere(Auftrag(1).Schluessel)!;
            Assert.Null(Ablage("B").Reserviere(alte.Schluessel));
            await Task.Delay(500);
            var neue = new ConcurrentBag<Reservierung>();
            await Task.WhenAll(Enumerable.Range(1, 12).Select(i => Task.Run(() => { if (Ablage($"N{i}").Reserviere(alte.Schluessel) is { } r) neue.Add(r); })));
            var neu = Assert.Single(neue);
            // Der totgeglaubte Rechner meldet sich zurück und darf nichts mehr abschließen.
            Assert.False(tot.Gehoert(alte));
            tot.SchliesseAb(alte, new(DateTime.UtcNow, alte.Schluessel, "", "", "TOT", "Transparent", Ausgang.Ersetzt, 1, 1, 1, "", ""));
            Assert.NotNull(tot.Lade(alte.Schluessel));
            Assert.True(tot.Gehoert(neu));

            // Eine gerade nicht lesbare Reservierung gilt als belegt.
            File.WriteAllText(Path.Combine(ordner, "abc.claim"), "{ halb");
            Assert.Null(Ablage("C").Reserviere("abc"));
        }
        finally { Directory.Delete(ordner, true); }
    }

    /// <summary>Verschwindet die Reservierung beim Übernehmen auch nur kurz, kann ein dritter Rechner seine eigene anlegen, und
    /// zwei haben denselben Auftrag. Der Wettlauf selbst ist selten zu treffen, deshalb sieht ein Beobachter laufend nach.</summary>
    [Fact]
    public void UebernahmeBleibtAuchImWettlaufEindeutig()
    {
        var ordner = Directory.CreateTempSubdirectory("videoabgleich_test_").FullName;
        try
        {
            var falsch = new List<string>();
            for (var runde = 1; runde <= 300; runde++)
            {
                var schluessel = $"{runde:000000000000}";
                var alt = new Reservierung(schluessel, "TOT", "0-tot", DateTime.UtcNow.AddHours(-2));
                JsonDatei.Schreibe(Path.Combine(ordner, schluessel + ".claim"), alt);
                var gewinner = new ConcurrentBag<Reservierung>();
                using var start = new Barrier(12);
                var laeufer = Enumerable.Range(1, 12).Select(i => new Thread(() =>
                {
                    var a = new Auftragsablage(ordner, $"N{i}");
                    start.SignalAndWait();
                    for (var versuch = 0; versuch < 5; versuch++) if (a.Reserviere(schluessel) is { } r) gewinner.Add(r);
                })).ToList();
                var pfad = Path.Combine(ordner, schluessel + ".claim");
                var (fertig, fehlte) = (false, 0);
                var beobachter = new Thread(() => { while (!Volatile.Read(ref fertig)) if (!File.Exists(pfad)) fehlte++; });
                beobachter.Start();
                laeufer.ForEach(t => t.Start());
                laeufer.ForEach(t => t.Join());
                Volatile.Write(ref fertig, true);
                beobachter.Join();
                if (fehlte > 0) falsch.Add($"Runde {runde}: Reservierung {fehlte}-mal verschwunden");
                if (gewinner.Count != 1) falsch.Add($"Runde {runde}: {gewinner.Count}");
                else Assert.True(new Auftragsablage(ordner, "X").Gehoert(gewinner.Single()));
            }
            Assert.Empty(falsch);
            Assert.Equal(300, Directory.GetFiles(ordner).Length);
        }
        finally { Directory.Delete(ordner, true); }
    }

    [Fact]
    public void FortschrittVonHandBrake()
    {
        Assert.Equal(new Arbeitsstand("encodiert", 45.67, "110 fps", "0:12:34"), HandBrake.Fortschritt("Encoding: task 1 of 1, 45.67 % (120.34 fps, avg 110.00 fps, ETA 00h12m34s)"));
        Assert.Equal(new Arbeitsstand("encodiert", 1.2), HandBrake.Fortschritt("Encoding: task 1 of 1, 1.20 %"));
        Assert.Null(HandBrake.Fortschritt("Muxing: this may take awhile..."));
    }

    internal sealed class Umgebung(Testbibliothek t, string rechner, Bestand bestand)
    {
        public Auftragsablage Ablage { get; } = new(t.Pfade.Auftraege, rechner);
        public Synchronisierer Sync { get; } = t.Sync(bestand);
        public async Task<Konverter> KonverterAsync() => new(t.Einstellungen, await HandBrake.OeffneAsync(Werkzeug.HandBrake.Suche()!), Testbibliothek.FFmpeg, t.Leser,
            t.Schreiber, Sync, Ablage, new(), t.Protokoll(rechner));
    }

    internal static Testbibliothek Bibliothek(Action<AppEinstellungen>? aendere = null, bool nurD1 = false)
    {
        var e = new AppEinstellungen();
        (e.DieserRechner.CpuPlaetze, e.DieserRechner.GpuPlaetze, e.DieserRechner.ReserveGb) = (1, 0, 1);
        e.Gemeinsam.DekodierprobeSek = 2;
        aendere?.Invoke(e);
        return new(e, nurD1);
    }

    internal static async Task LaufeBisLeerAsync(Konverter k, Auftragsablage ablage)
    {
        k.Starte();
        var ende = DateTime.UtcNow.AddMinutes(4);
        while (ablage.Liste().Count > 0 && k.Laeuft && DateTime.UtcNow < ende) await Task.Delay(200);
        k.HalteAn();
        await k.WarteAsync().WaitAsync(TimeSpan.FromMinutes(1));
        Assert.True(k.Stoerung.Length == 0, k.Stoerung);
    }

    [FactMitWerkzeugen]
    public async Task KonvertierungErsetztBeideOriginale()
    {
        using var t = Bibliothek();
        var quelle = await t.VideoAsync(Seite.D1, @"Filme\Größe & mehr.mp4", 1, sek: 10, groesse: "640x360");
        t.Kopiere(quelle, Seite.D2, @"Alt\Größe & mehr.mp4");
        var (original, bytes) = (Testbibliothek.Summe(quelle), new FileInfo(quelle).Length);
        var b = t.Lies();
        var u = new Umgebung(t, "RECHNER-1", b);
        var e = (await t.GleicheAbAsync(b)).Single();
        Assert.Equal(SyncAktion.Konvertieren, t.Plan(e).Aktion);
        Assert.True(u.Ablage.StelleEin(Kern.Konvertierung.Auftrag.Aus(e, t.Einstellungen.Gemeinsam)));
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);

        var erledigt = Assert.Single(u.Ablage.Erledigte());
        Assert.True(erledigt.Ausgang == Ausgang.Ersetzt, erledigt.Hinweis);
        Assert.True(erledigt.Bildqualitaet is { Guete: Kern.Bildvergleich.Bildguete.SehrGut }, $"{erledigt.Bildqualitaet}");
        t.Enthaelt([@"D1\Filme\Größe & mehr.mkv", @"D1\ShrinkSync\Backup\Filme\Größe & mehr.mp4", @"D2\Filme\Größe & mehr.mkv", @"D2\ShrinkSync\Backup\Alt\Größe & mehr.mp4"]);
        Assert.Equal(original, Testbibliothek.Summe(Path.Combine(t.Ordner, @"D1\ShrinkSync\Backup\Filme\Größe & mehr.mp4")));
        Assert.Equal(original, Testbibliothek.Summe(Path.Combine(t.Ordner, @"D2\ShrinkSync\Backup\Alt\Größe & mehr.mp4")));
        Assert.Equal(Testbibliothek.Summe(Path.Combine(t.Pfade.D1, @"Filme\Größe & mehr.mkv")), Testbibliothek.Summe(Path.Combine(t.Pfade.D2, @"Filme\Größe & mehr.mkv")));

        e = (await t.GleicheAbAsync(b)).Single();
        Assert.Equal((Einordnung.Gleich, false), (e.Einordnung, e.AndererOrdner));
        Assert.Equal(("1", "Größe & mehr.mp4", $"{bytes}", "x265_10bit", "RECHNER-1"), (e.D1!.Info!.Cv("CV_VERSION"), e.D1.Info.Cv("CV_QUELLE"), e.D1.Info.Cv("CV_QUELLE_GROESSE"),
            e.D1.Info.Cv("CV_ENCODER"), e.D1.Info.Cv("CV_RECHNER")));
        Assert.Equal(("hevc", 10), (e.D1.Info.Video!.Codec, e.D1.Info.Video.Bit));
        // Nichts Unfertiges bleibt zurück.
        Assert.Empty(Directory.EnumerateFiles(t.Pfade.Zwischenspeicher));
        Assert.DoesNotContain(Directory.EnumerateFiles(t.Pfade.Auftraege), f => !f.EndsWith("einstellungen.json"));
    }

    /// <summary>Liegt das Original nur auf einer Seite, kommt das Ergebnis trotzdem auf beide. Kopiert der Benutzer das Original
    /// selbst hinüber, während der Auftrag wartet, blieb es dort neben dem Ergebnis liegen und wäre zurückkopiert worden.</summary>
    [TheoryMitWerkzeugen]
    [InlineData(Seite.D1, "F.mp4", false), InlineData(Seite.D2, "F.mp4", false), InlineData(Seite.D1, "F.mp4", true), InlineData(Seite.D2, "F.mkv", true)]
    public async Task EinseitigeDateiKommtAufBeideSeiten(Seite seite, string name, bool inzwischenKopiert)
    {
        using var t = Bibliothek(e => e.Gemeinsam.BildqualitaetPruefen = false);
        var quelle = await t.VideoAsync(seite, $@"Filme\{name}", 1, sek: 5, groesse: "640x360");
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        var e = (await t.GleicheAbAsync(b)).Single();
        Assert.True(Aktionsregeln.KannKonvertieren(e, t.Einstellungen.Gemeinsam));
        u.Ablage.StelleEin(Kern.Konvertierung.Auftrag.Aus(e, t.Einstellungen.Gemeinsam));
        if (inzwischenKopiert) t.Kopiere(quelle, seite == Seite.D1 ? Seite.D2 : Seite.D1, $@"Filme\{name}");
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);

        var erledigt = Assert.Single(u.Ablage.Erledigte());
        Assert.True(erledigt.Ausgang == Ausgang.Ersetzt, erledigt.Hinweis);
        var gesichert = inzwischenKopiert ? new[] { Seite.D1, Seite.D2 } : [seite];
        t.Enthaelt([@"D1\Filme\F.mkv", @"D2\Filme\F.mkv", .. gesichert.Select(s => $@"{s}\ShrinkSync\Backup\Filme\{name}")]);
        Assert.Equal(Einordnung.Gleich, Assert.Single(await t.GleicheAbAsync(t.Lies())).Einordnung);
    }

    [FactMitWerkzeugen]
    public async Task HoertVonSelbstAufUndBrichtAllesAb()
    {
        using var t = Bibliothek(e => e.Gemeinsam.BildqualitaetPruefen = false);
        foreach (var i in Enumerable.Range(1, 3)) t.Kopiere(await t.VideoAsync(Seite.D1, $"F{i}.mkv", i, sek: i == 1 ? 5 : 60), Seite.D2, $"F{i}.mkv");
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        var auftraege = (await t.GleicheAbAsync(b)).OrderBy(e => e.Name).Select(e => Kern.Konvertierung.Auftrag.Aus(e, t.Einstellungen.Gemeinsam)).ToList();
        async Task WarteAufAsync(Func<bool> bedingung)
        {
            for (var ende = DateTime.UtcNow.AddMinutes(2); !bedingung(); await Task.Delay(50)) Assert.True(DateTime.UtcNow < ende, "Zeit abgelaufen");
        }

        u.Ablage.StelleEin(auftraege[0]);
        var k = await u.KonverterAsync();
        k.Starte();
        Assert.True(k.Wecke());
        await WarteAufAsync(() => !k.Laeuft);
        Assert.False(k.Wecke());
        Assert.Equal("", k.Stoerung);
        Assert.Equal(Ausgang.Ersetzt, Assert.Single(u.Ablage.Erledigte()).Ausgang);

        u.Ablage.StelleEin(auftraege[1]);
        u.Ablage.StelleEin(auftraege[2]);
        var vorher = t.Dateien();
        k = await u.KonverterAsync();
        k.Starte();
        await WarteAufAsync(() => k.Plaetze.Any(p => p.Phase == "encodiert"));
        var laeuft = k.Plaetze.Single().Schluessel;
        await k.EntferneAlleAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(k.Laeuft);
        // Das Laufende ist aus der Liste, das Wartende räumt die Sitzung weg.
        var rest = Assert.Single(u.Ablage.Liste());
        Assert.True(rest.Bei is null && rest.Auftrag.Schluessel != laeuft);
        Assert.Single(u.Ablage.Erledigte());
        Assert.Equal(vorher, t.Dateien());
        Assert.Empty(Directory.EnumerateFiles(t.Pfade.Auftraege, "*.unfertig"));
        Assert.Empty(Directory.EnumerateFiles(t.Pfade.Zwischenspeicher));
    }

    /// <summary>Die Zahl der Plätze gilt sofort, nicht erst beim nächsten Start.</summary>
    [FactMitWerkzeugen]
    public async Task PlaetzeGeltenSofort()
    {
        using var t = Bibliothek(e => e.Gemeinsam.BildqualitaetPruefen = false);
        foreach (var i in Enumerable.Range(1, 4)) await t.VideoAsync(Seite.D1, $"F{i}.mkv", i, sek: 20, groesse: "640x360");
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        foreach (var e in await t.GleicheAbAsync(b)) u.Ablage.StelleEin(Kern.Konvertierung.Auftrag.Aus(e, t.Einstellungen.Gemeinsam));
        var spur = new List<string>();
        var k = await u.KonverterAsync();
        int Encodes()
        {
            var p = k.Plaetze;
            spur.Add(string.Join(",", p.Select(x => $"{x.Bezeichnung}:{x.Phase}")));
            return p.Count(x => x.Bezeichnung is "CPU 1" or "CPU 2");
        }
        async Task WarteAufAsync(Func<bool> bedingung, string was)
        {
            for (var ende = DateTime.UtcNow.AddMinutes(4); !bedingung(); await Task.Delay(50))
                Assert.True(DateTime.UtcNow < ende, $"Zeit abgelaufen: {was} | {string.Join("; ", spur.Distinct())}");
        }

        try
        {
            k.Starte();
            await WarteAufAsync(() => Encodes() == 1, "erster Encode");
            await Task.Delay(1500);
            Assert.Equal(1, Encodes());

            k.Uebernimm(new() { CpuPlaetze = 2, GpuPlaetze = 0 });
            await WarteAufAsync(() => Encodes() == 2, "zweiter Platz");
            Assert.Equal(2, k.CpuPlaetze);

            // Ohne jeden Platz läuft das Begonnene fertig, und was noch nicht begonnen hat, bleibt in der Liste.
            k.Uebernimm(new() { CpuPlaetze = 0, GpuPlaetze = 0 });
            await WarteAufAsync(() => !k.Laeuft, "Ende");
            var erledigt = u.Ablage.Erledigte();
            Assert.True(erledigt.Count >= 2 && erledigt.All(x => x.Ausgang == Ausgang.Ersetzt), string.Join(", ", erledigt.Select(x => $"{x.Name}: {x.Ausgang}")));
            var rest = u.Ablage.Liste();
            Assert.True(rest.Count >= 1 && rest.All(x => x.Bei is null));
            Assert.Equal(4, erledigt.Count + rest.Count);
            Assert.Equal("", k.Stoerung);
        }
        finally { await k.BrichAbAsync(); }
    }

    [FactMitWerkzeugen]
    public async Task ZweiRechnerTeilenSichDieListe()
    {
        using var t = Bibliothek(e => e.Gemeinsam.BildqualitaetPruefen = false);
        foreach (var i in Enumerable.Range(1, 6)) t.Kopiere(await t.VideoAsync(Seite.D1, $"F{i}.mkv", i, sek: 5), Seite.D2, $"F{i}.mkv");
        var b = t.Lies();
        Umgebung u1 = new(t, "R1", b), u2 = new(t, "R2", b);
        foreach (var e in await t.GleicheAbAsync(b)) u1.Ablage.StelleEin(Kern.Konvertierung.Auftrag.Aus(e, t.Einstellungen.Gemeinsam));
        await Task.WhenAll(LaufeBisLeerAsync(await u1.KonverterAsync(), u1.Ablage), LaufeBisLeerAsync(await u2.KonverterAsync(), u2.Ablage));

        var erledigt = u1.Ablage.Erledigte();
        Assert.All(erledigt, x => Assert.True(x.Ausgang == Ausgang.Ersetzt, $"{x.Name}: {x.Hinweis}"));
        Assert.Equal(["F1.mkv", "F2.mkv", "F3.mkv", "F4.mkv", "F5.mkv", "F6.mkv"], erledigt.Select(x => x.Name).Order());
        Assert.Equal(["R1", "R2"], erledigt.Select(x => x.Rechner).Distinct().Order());
        Assert.All(await t.GleicheAbAsync(t.Lies()), e => Assert.Equal(Einordnung.Gleich, e.Einordnung));
        Assert.Equal(12, new Sicherung(t.Pfade, "").Liste().Count);
    }

    [FactMitWerkzeugen]
    public async Task BefundWirdVorgelegtUndLohntNichtWirdVerworfen()
    {
        // Eine unmögliche Toleranz erzwingt den Befund.
        using var t = Bibliothek(e => (e.Gemeinsam.LaufzeitToleranzSek, e.Gemeinsam.LaufzeitToleranzProzent, e.Gemeinsam.MindestersparnisProzent, e.Gemeinsam.BildqualitaetPruefen) = (-1, -1, 10, false));
        t.Kopiere(await t.VideoAsync(Seite.D1, "Befund.mkv", 1, sek: 6), Seite.D2, "Befund.mkv");
        // Schon stark komprimiert: Das Ergebnis würde größer.
        var klein = await t.VideoAsync(Seite.D1, "Klein.mkv", 2, sek: 20, groesse: "640x360", extra: ["-preset", "medium", "-crf", "45"]);
        t.Kopiere(klein, Seite.D2, "Klein.mkv");
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        foreach (var e in await t.GleicheAbAsync(b))
        {
            Assert.True(Aktionsregeln.KannKonvertieren(e, t.Einstellungen.Gemeinsam));
            u.Ablage.StelleEin(Kern.Konvertierung.Auftrag.Aus(e, t.Einstellungen.Gemeinsam));
        }
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);
        Assert.Equal([("Befund.mkv", Ausgang.Bereitgelegt), ("Klein.mkv", Ausgang.Verworfen)], u.Ablage.Erledigte().Select(x => (x.Name, x.Ausgang)).OrderBy(x => x.Name));
        t.Enthaelt([@"D1\Befund.mkv", @"D1\Klein.mkv", @"D1\ShrinkSync\Review\Befund [pruefen].mkv", @"D2\Befund.mkv", @"D2\Klein.mkv"]);

        var neu = await t.GleicheAbAsync(b, verworfen: u.Ablage.Verworfene());
        var befund = neu.Single(e => e.Name == "Befund.mkv");
        Assert.Equal((Einordnung.Ergebnis, Entscheidungsgrund.Fehler), (befund.Einordnung, t.Plan(befund).Grund));
        Assert.Equal(SyncAktion.Auslassen, t.Plan(neu.Single(e => e.Name == "Klein.mkv")).Aktion);
        Assert.Equal(["Transparent"], u.Ablage.Verworfene().Suche(b.Abbild().D1.Single(x => x.Name == "Klein.mkv")).Select(v => v.Stufe));

        befund.Entscheidung = Entscheidung.ErgebnisUebernehmen;
        await u.Sync.FuehreAusAsync(befund, t.Plan(befund));
        Assert.Equal(Einordnung.Gleich, (await t.GleicheAbAsync(b)).Single(e => e.Name == "Befund.mkv").Einordnung);
        Assert.Empty(Directory.EnumerateFiles(t.Pfade.Ergebnisse));
    }

    /// <summary>Was zu wenig sparte, lässt sich später doch ersetzen: einzeln mit "Trotzdem konvertieren", für viele über eine
    /// kleinere Mindestersparnis. Was es gebracht hat, steht danach an der Datei.</summary>
    [FactMitWerkzeugen]
    public async Task NachtraeglichDochErsetzen()
    {
        // Mit 99 % spart kein Ergebnis genug.
        using var t = Bibliothek(e => (e.Gemeinsam.MindestersparnisProzent, e.Gemeinsam.BildqualitaetPruefen) = (99, false), nurD1: true);
        foreach (var n in new[] { "A.mkv", "B.mkv" }) await t.VideoAsync(Seite.D1, n, n == "A.mkv" ? 1 : 2, sek: 6, groesse: "640x360");
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        var g = t.Einstellungen.Gemeinsam;
        foreach (var e in await t.GleicheAbAsync(b)) u.Ablage.StelleEin(Kern.Konvertierung.Auftrag.Aus(e, g));
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);
        Assert.All(u.Ablage.Erledigte(), x => Assert.True(x is { Ausgang: Ausgang.Verworfen, Mindestersparnis: 99, Gespart: 0 } && x.Hinweis.Contains("99 %"), x.Hinweis));
        // Das Original trägt jetzt den Vermerk, das Ergebnis entsteht aus dieser Fassung.
        var original = new FileInfo(Path.Combine(t.Pfade.D1, "A.mkv")).Length;

        var stufe = g.AktiveStufe.Name;
        Assert.All(await t.GleicheAbAsync(b, verworfen: u.Ablage.Verworfene()), e => Assert.Equal(SyncAktion.Auslassen, t.Plan(e).Aktion));
        // Mit weniger Mindestersparnis sind beide wieder Kandidaten.
        g.MindestersparnisProzent = 50;
        var wieder = await t.GleicheAbAsync(b, verworfen: u.Ablage.Verworfene());
        Assert.All(wieder, e => Assert.Equal(SyncAktion.Konvertieren, t.Plan(e).Aktion));

        // Ausdrücklich gewählt, gilt nur: nicht größer als das Original.
        var a = Kern.Konvertierung.Auftrag.Aus(wieder.Single(e => e.Name == "A.mkv"), g, ausdruecklich: true);
        Assert.Equal(0, a.Mindestersparnis(g));
        u.Ablage.StelleEin(a);
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);
        var ersetzt = u.Ablage.Erledigte().Single(x => x.Ausgang == Ausgang.Ersetzt);
        Assert.True(ersetzt.Gespart > 0 && ersetzt.Gespart == ersetzt.VorherBytes - ersetzt.NachherBytes);

        var jetzt = (await t.GleicheAbAsync(t.Lies(), verworfen: u.Ablage.Verworfene())).Single(e => e.Name == "A.mkv");
        var neu = jetzt.KonvertiertInBibliothek!;
        Assert.Equal((original, original - neu.Groesse), (neu.Originalgroesse, jetzt.Gespart));
        var csv = Path.Combine(t.Ordner, "liste.csv");
        CsvAusgabe.Schreibe(csv, [jetzt], g, x => $"{x}");
        var zeilen = File.ReadAllLines(csv).Select(z => z.Trim('"').Split("\";\"")).ToList();
        var spalte = Array.IndexOf(zeilen[0], "Gespart MB");
        Assert.True(spalte > 0 && zeilen[1][spalte].Length > 0, string.Join(" | ", zeilen[0]));

        // Ältere Vermerke sind leer, dann gilt die Vorgabe, oder enthalten nur die Mindestersparnis.
        var mp4 = new Videodatei { Seite = Seite.D1, Ordner = "Alt", Name = "Alt.mp4", Groesse = 1234 };
        File.WriteAllText(Path.Combine(u.Ablage.Ordner, "verworfen", $"{Auftragsschluessel.Von(mp4)}_{stufe}"), "");
        var alt = Assert.Single(u.Ablage.Verworfene().Suche(mp4));
        Assert.True(alt is { Mindestersparnis: 10, Vollstaendig: false }, $"{alt}");
        Assert.True(alt.Gilt(new() { Stufe = stufe, MindestersparnisProzent = 10 }) && !alt.Gilt(new() { Stufe = stufe, MindestersparnisProzent = 5 }));
        File.WriteAllText(Path.Combine(u.Ablage.Ordner, "verworfen", $"{Auftragsschluessel.Von(mp4)}_{stufe}"), "25");
        Assert.Equal(25, Assert.Single(u.Ablage.Verworfene().Suche(mp4)).Mindestersparnis);
        // Ein Vermerk mit einer sparsameren Stufe kommt dazu, beide gelten nebeneinander.
        File.WriteAllText(Path.Combine(u.Ablage.Ordner, "verworfen", $"{Auftragsschluessel.Von(mp4)}_Sparsam"), "");
        Assert.Equal(new[] { stufe, "Sparsam" }.Order(), u.Ablage.Verworfene().Suche(mp4).Select(v => v.Stufe).Order());
    }

    /// <summary>Ein verworfenes Ergebnis hinterlässt einen Vermerk mit allen Angaben: in MKV auf D1 und D2, für jedes Format unter
    /// Jobs\verworfen. Die Datei gilt damit als erledigt, bis Stufe oder Mindestersparnis sich ändern.</summary>
    [FactMitWerkzeugen]
    public async Task VerworfenWirdVermerkt()
    {
        using var t = Bibliothek(e => (e.Gemeinsam.MindestersparnisProzent, e.Gemeinsam.BildqualitaetPruefen) = (99, false));
        var film = await t.VideoAsync(Seite.D1, "Film.mkv", 1, sek: 6, groesse: "640x360");
        var clip = await t.VideoAsync(Seite.D1, "Clip.mp4", 2, sek: 6, groesse: "640x360");
        t.Kopiere(film, Seite.D2, "Film.mkv");
        t.Kopiere(clip, Seite.D2, "Clip.mp4");
        var unmarkiert = Path.Combine(t.Ordner, "Film unmarkiert.mkv");
        File.Copy(film, unmarkiert);
        var (groesse, datum, clipVorher) = (new FileInfo(film).Length, File.GetLastWriteTimeUtc(film), new FileInfo(clip).Length);
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        var g = t.Einstellungen.Gemeinsam;
        foreach (var e in await t.GleicheAbAsync(b)) u.Ablage.StelleEin(Kern.Konvertierung.Auftrag.Aus(e, g));
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);
        var erledigt = u.Ablage.Erledigte();
        Assert.All(erledigt, x => Assert.True(x is { Ausgang: Ausgang.Verworfen, Versuch: { Vollstaendig: true, Mindestersparnis: 99, Rechner: "R1" } } && !x.Hinweis.Contains("nicht geschrieben"), x.Hinweis));
        Assert.Equal(groesse, erledigt.Single(x => x.Name == "Film.mkv").Versuch!.Groesse);

        // Gleicher Vermerk auf beiden Seiten, Datum wie vorher. Die MP4 bleibt unberührt.
        var seiten = new[] { Seite.D1, Seite.D2 }.Select(s => new FileInfo(Path.Combine(t.Pfade.Wurzel(s), "Film.mkv"))).ToList();
        Assert.True(seiten[0].Length > groesse && seiten[0].Length == seiten[1].Length, $"{groesse} {seiten[0].Length} {seiten[1].Length}");
        Assert.All(seiten, f => Assert.Equal(datum, f.LastWriteTimeUtc));
        Assert.All(new[] { Seite.D1, Seite.D2 }, s => Assert.Equal(clipVorher, new FileInfo(Path.Combine(t.Pfade.Wurzel(s), "Clip.mp4")).Length));

        var neu = await t.GleicheAbAsync(t.Lies());
        var f1 = neu.Single(e => e.Name == "Film.mkv");
        var tags = f1.D1!.Info!.CvTags;
        Assert.True(tags["CV_GEPRUEFT_ERGEBNIS"] == "saves too little" && tags["CV_GEPRUEFT_GROESSE"] == $"{groesse}" && tags["CV_GEPRUEFT_QUALITAET"] == g.AktiveStufe.Name
            && tags["CV_GEPRUEFT_ENCODER"].StartsWith("x265") && tags["CV_GEPRUEFT_HANDBRAKE"].Length > 0 && !tags.ContainsKey("CV_VERSION"), string.Join("; ", tags));
        Assert.True(f1 is { Einordnung: Einordnung.Identisch, Versuch: not null } && !f1.D1.IstKonvertiert, $"{f1.Einordnung}");
        Assert.True(t.Plan(f1) is { Aktion: SyncAktion.Auslassen, Begruendung: { } grund } && grund.Contains("spart"), $"{t.Plan(f1)}");
        // Ohne Jobs\verworfen bleibt die MP4 ein Kandidat, mit gilt sie als geprüft, auch nach dem Umbenennen des Ordners.
        Assert.Equal(SyncAktion.Konvertieren, t.Plan(neu.Single(e => e.Name == "Clip.mp4")).Aktion);
        foreach (var s in new[] { Seite.D1, Seite.D2 })
        {
            Directory.CreateDirectory(Path.Combine(t.Pfade.Wurzel(s), "Neu"));
            File.Move(Path.Combine(t.Pfade.Wurzel(s), "Clip.mp4"), Path.Combine(t.Pfade.Wurzel(s), "Neu", "Clip.mp4"));
        }
        var verworfen = u.Ablage.Verworfene();
        Assert.Equal(2, verworfen.Anzahl);
        var c = (await t.GleicheAbAsync(t.Lies(), verworfen: verworfen)).Single(e => e.Name == "Clip.mp4");
        Assert.True(c is { Ordner: "Neu", Versuch.Vollstaendig: true } && t.Plan(c).Aktion == SyncAktion.Auslassen, $"{t.Plan(c)}");

        // Fehlt der Vermerk auf einer Seite, holt ihn "Vermerken" mit demselben Inhalt nach.
        File.Copy(unmarkiert, seiten[1].FullName, overwrite: true);
        var b2 = t.Lies();
        var f2 = (await t.GleicheAbAsync(b2)).Single(e => e.Name == "Film.mkv");
        Assert.Equal((Einordnung.Identisch, SyncAktion.Vermerken), (f2.Einordnung, t.Plan(f2).Aktion));
        await t.Sync(b2).FuehreAusAsync(f2, t.Plan(f2));
        Assert.Equal(seiten[0].Length, new FileInfo(seiten[1].FullName).Length);
        Assert.Equal(SyncAktion.Auslassen, t.Plan((await t.GleicheAbAsync(t.Lies())).Single(e => e.Name == "Film.mkv")).Aktion);

        // Mit weniger Mindestersparnis ist sie wieder ein Kandidat.
        g.MindestersparnisProzent = 50;
        Assert.Equal(SyncAktion.Konvertieren, t.Plan((await t.GleicheAbAsync(t.Lies(), verworfen: verworfen)).Single(e => e.Name == "Film.mkv")).Aktion);
    }

    /// <summary>Ein niedriger Wert ist nur ein Hinweis: Das Original wird ersetzt, niemand muss entscheiden.</summary>
    [FactMitWerkzeugen]
    public async Task SchlechtesBildHaeltNichtsAuf()
    {
        using var t = Bibliothek(e => e.Gemeinsam.Qualitaetsstufen[0] = e.Gemeinsam.Qualitaetsstufen[0] with { Crf = 51 });
        await t.VideoAsync(Seite.D1, "Grob.mkv", 1, sek: 8, groesse: "640x360");
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        foreach (var e in await t.GleicheAbAsync(b)) u.Ablage.StelleEin(Kern.Konvertierung.Auftrag.Aus(e, t.Einstellungen.Gemeinsam));
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);
        var erledigt = Assert.Single(u.Ablage.Erledigte());
        Assert.True(erledigt is { Ausgang: Ausgang.Ersetzt, Bildqualitaet.Guete: Kern.Bildvergleich.Bildguete.Ansehen }, $"{erledigt}");
        var neu = Assert.Single(await t.GleicheAbAsync(t.Lies()));
        Assert.DoesNotContain(neu.Befunde, x => x.Stufe != Stufe.Info);
        // Die Bewertung steht auch in der Datei. Ohne das Mittel stammt der Wert aus der alten, unzuverlässigen Messung.
        var tags = neu.D1!.Info!.CvTags;
        Assert.Equal(erledigt.Bildqualitaet, Kern.Bildvergleich.Bildqualitaet.Aus(neu.D1.Info));
        Assert.Null(Kern.Bildvergleich.Bildqualitaet.Aus(neu.D1.Info with { CvTags = tags.Where(x => x.Key != "CV_VMAF_MITTEL").ToDictionary() }));
    }

    [FactMitWerkzeugen]
    public async Task AbbruchUndFehlschlagLassenDieOriginaleLiegen()
    {
        using var t = Bibliothek(e => e.Gemeinsam.BildqualitaetPruefen = false);
        t.Kopiere(await t.VideoAsync(Seite.D1, "Lang.mkv", 1, sek: 60, groesse: "1280x720"), Seite.D2, "Lang.mkv");
        var b = t.Lies();
        var vorher = t.Dateien();
        var u = new Umgebung(t, "R1", b);
        var lang = Kern.Konvertierung.Auftrag.Aus((await t.GleicheAbAsync(b)).Single(), t.Einstellungen.Gemeinsam);
        u.Ablage.StelleEin(lang);
        var k = await u.KonverterAsync();
        k.Starte();
        while (!k.Plaetze.Any(p => p.Prozent > 0)) await Task.Delay(50);
        Assert.Single(new Auftragsablage(t.Pfade.Auftraege, "R2").AndereRechner());
        await k.BrichAbAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(vorher, t.Dateien());
        // Der Auftrag steht wieder zur Verfügung, ohne als Fehlversuch zu zählen.
        Assert.Null(u.Ablage.Liste().Single().Bei);
        Assert.Equal(0, u.Ablage.Liste().Single().Auftrag.Versuche);
        Assert.False(File.Exists(u.Ablage.Teildatei(lang.Schluessel)));
        Assert.True(u.Ablage.Entferne(lang));

        // Eine Quelle, die kein Video ist, wird zweimal versucht und dann aufgegeben.
        File.WriteAllBytes(Path.Combine(t.Pfade.D1, "Kaputt.mkv"), new byte[300_000]);
        var kaputt = lang with { Schluessel = "00000000000b", D2 = null, Quelle = Bestand.Lies(t.Pfade, t.Einstellungen.Gemeinsam).Abbild().D1.Single(d => d.Name == "Kaputt.mkv") with { Info = lang.Quelle.Info } };
        u.Ablage.StelleEin(kaputt with { D1 = kaputt.Quelle });
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);
        var erledigt = Assert.Single(u.Ablage.Erledigte());
        Assert.Equal(Ausgang.Fehlgeschlagen, erledigt.Ausgang);
        Assert.Contains("HandBrake", erledigt.Hinweis);
        Assert.Equal([.. vorher.Append(@"D1\Kaputt.mkv").Order(StringComparer.Ordinal)], t.Dateien());
    }

    [FactMitWerkzeugen]
    public async Task FertigesEncodeWirdNachEinemAbsturzEingesetzt()
    {
        using var t = Bibliothek();
        var quelle = await t.VideoAsync(Seite.D1, "F.mkv", 1, sek: 6);
        t.Kopiere(quelle, Seite.D2, "F.mkv");
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        var a = Kern.Konvertierung.Auftrag.Aus((await t.GleicheAbAsync(b)).Single(), t.Einstellungen.Gemeinsam);
        u.Ablage.StelleEin(a);
        Directory.CreateDirectory(t.Pfade.Zwischenspeicher);
        var fertig = await t.KonvertierteAsync(quelle, Seite.D1, "fertig.mkv");
        var summe = Testbibliothek.Summe(fertig);
        File.Move(fertig, Path.Combine(t.Pfade.Zwischenspeicher, $"fertig_{a.Schluessel}_{a.Stufe}.mkv"));
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);
        Assert.Equal(Ausgang.Ersetzt, Assert.Single(u.Ablage.Erledigte()).Ausgang);
        Assert.Equal(summe, Testbibliothek.Summe(quelle));
        Assert.Equal(summe, Testbibliothek.Summe(Path.Combine(t.Pfade.D2, "F.mkv")));
        Assert.Empty(Directory.EnumerateFiles(t.Pfade.Zwischenspeicher));
    }
}
