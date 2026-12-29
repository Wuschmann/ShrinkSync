using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;
using Videoabgleich.Kern.Werkzeuge;
using static Videoabgleich.Tests.KonverterTests;

namespace Videoabgleich.Tests;

/// <summary>Betriebsart "Nur konvertieren": Es gibt kein D2. Dazu die Protokolle auf D1.</summary>
public class EineBibliothekTests
{
    [FactMitWerkzeugen]
    public async Task KonvertiertPrueftUndSichertOhneD2()
    {
        using var t = Bibliothek(nurD1: true);
        var quelle = await t.VideoAsync(Seite.D1, @"Filme\Größe.mp4", 1, sek: 10, groesse: "640x360");
        await t.KonvertierteAsync(await t.VideoAsync(Seite.D1, @"weg.mkv", 2), Seite.D1, @"Filme\Schon fertig.mkv");
        File.Delete(Path.Combine(t.Pfade.D1, "weg.mkv"));
        var original = Testbibliothek.Summe(quelle);
        var b = t.Lies();
        var eintraege = await t.GleicheAbAsync(b);
        Assert.All(eintraege, x => Assert.Equal((Einordnung.Einzeln, true, true), (x.Einordnung, x.EineBibliothek, x.Merkmale.Count > 0)));
        Assert.Equal(SyncAktion.Keine, t.Plan(eintraege.Single(x => x.Name == "Schon fertig.mkv")).Aktion);
        var e = eintraege.Single(x => x.Name == "Größe.mp4");
        Assert.Equal(SyncAktion.Konvertieren, t.Plan(e).Aktion);

        var u = new Umgebung(t, "R1", b);
        Assert.True(u.Ablage.StelleEin(Kern.Konvertierung.Auftrag.Aus(e, t.Einstellungen.Gemeinsam)));
        await LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);
        var erledigt = Assert.Single(u.Ablage.Erledigte());
        Assert.True(erledigt.Ausgang == Ausgang.Ersetzt, erledigt.Hinweis);
        t.Enthaelt([@"D1\Filme\Größe.mkv", @"D1\Filme\Schon fertig.mkv", @"D1\ShrinkSync\Backup\Filme\Größe.mp4"]);
        Assert.Equal(original, Testbibliothek.Summe(Path.Combine(t.Pfade.D1, @"ShrinkSync\Backup\Filme\Größe.mp4")));

        // Fortgeschriebener und neu eingelesener Stand sind gleich, und nichts ist mehr zu tun.
        foreach (var stand in new[] { b, t.Lies() })
            Assert.All(await t.GleicheAbAsync(stand), x => Assert.Equal((Einordnung.Einzeln, SyncAktion.Keine), (x.Einordnung, t.Plan(x).Aktion)));
        // Protokoll und Ausgabe von HandBrake liegen auf D1.
        Assert.Contains("Größe.mp4", File.ReadAllText(Assert.Single(Directory.GetFiles(t.Pfade.Protokolle, "Log_*_R1.csv"))));
        Assert.Single(Directory.GetFiles(Path.Combine(t.Pfade.Protokolle, "handbrake"), "*_R1.log"));
        Assert.False(Directory.Exists(t.LokaleProtokolle));

        var s = new Sicherung(t.Pfade, "R1");
        s.StelleWiederHer(Assert.Single(s.Liste()));
        Assert.Equal(original, Testbibliothek.Summe(quelle));
    }

    [Fact]
    public void EigeneOrdnerEntstehenBeimEinrichten()
    {
        foreach (var nurD1 in new[] { true, false })
        {
            using var t = new Testbibliothek(nurD1: nurD1);
            t.Pfade.LegeOrdnerAn();
            string[] soll = [@"D1\ShrinkSync", @"D1\ShrinkSync\Backup", @"D1\ShrinkSync\Jobs", @"D1\ShrinkSync\Logs", @"D1\ShrinkSync\Review"];
            Assert.Equal([.. soll, .. nurD1 ? [] : new[] { @"D2\ShrinkSync", @"D2\ShrinkSync\Backup" }],
                Directory.EnumerateDirectories(t.Ordner, "*", SearchOption.AllDirectories).Select(o => Path.GetRelativePath(t.Ordner, o)).Where(o => o.Contains('\\')).Order(StringComparer.Ordinal));
            Assert.Empty(t.Lies().Abbild().D1);
        }
        // Bei einem Tippfehler im Pfad entsteht nirgends etwas.
        using var f = new Testbibliothek();
        Directory.Delete(f.Pfade.D2);
        Assert.Throws<DirectoryNotFoundException>(f.Pfade.LegeOrdnerAn);
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Pfade.D1));
        // Ein Hindernis: "ShrinkSync" ist eine Datei.
        Directory.CreateDirectory(f.Pfade.D2);
        File.WriteAllText(Path.Combine(f.Pfade.D1, "ShrinkSync"), "");
        Assert.Contains("Auf D1", Assert.Throws<IOException>(f.Pfade.LegeOrdnerAn).Message);
    }

    /// <summary>Ein nachgestelltes winget, das nur seinen Aufruf festhält.</summary>
    [Fact]
    public async Task InstalliertMitWinget()
    {
        using var t = new Testbibliothek();
        string winget = Path.Combine(t.Ordner, "winget.cmd"), aufruf = Path.Combine(t.Ordner, "aufruf.txt");
        File.WriteAllText(winget, $"@echo %*> \"{aufruf}\"\r\n@exit /b 7\r\n");
        foreach (var (p, id) in new[] { (Werkzeugpaket.FFmpeg, "Gyan.FFmpeg"), (Werkzeugpaket.HandBrake, "HandBrake.HandBrake.CLI"), (Werkzeugpaket.MkvToolNix, "MoritzBunkus.MKVToolNix") })
        {
            Assert.Equal(7, (await p.InstalliereAsync(winget)).Exitcode);
            Assert.Equal($"install --id {id} --exact --source winget --accept-package-agreements --accept-source-agreements", File.ReadAllText(aufruf).Trim());
        }
        Assert.Equal([null, "h", null], new Werkzeugkasten("h", null, "f", null).Pakete.Select(p => p.Fundort));
    }

    [FactMitWerkzeugen]
    public async Task ErgebnisseUndVermerke()
    {
        using var t = new Testbibliothek(nurD1: true);
        foreach (var n in new[] { "Gut", "Weg" }) await t.KonvertierteAsync(await t.VideoAsync(Seite.D1, $@"Filme\{n}.mkv", n.Length + n[0]), Seite.D1, $@"ShrinkSync\Review\Filme\{n}.mkv");
        // Das Ergebnis ist nur halb so lang.
        await t.KonvertierteAsync(await t.VideoAsync(Seite.D1, @"Filme\Kurz.mkv", 3, sek: 40), Seite.D1, @"ShrinkSync\Review\Filme\Kurz.mkv", extra: ["-t", "20"]);
        var dv = await t.VideoAsync(Seite.D1, "DV.mkv", 4);
        await t.VideoAsync(Seite.D1, "Probiert.mkv", 5);
        var b = t.Lies();
        var d = b.Abbild().D1.Single(x => x.Name == "DV.mkv");
        var info = await t.Leser.LiesAsync(dv);
        b.Setze(d with { Info = info with { Video = info.Video! with { HatDolbyVision = true, DolbyVisionProfil = 8 } } });
        // Ein älterer Vermerk kennt die Einstellungen nicht: Die Datei bleibt ausgelassen, in sie wird aber nichts geschrieben.
        var verworfen = new Verwurfliste([(Auftragsschluessel.Von(b.Abbild().D1.Single(x => x.Name == "Probiert.mkv")),
            new Versuch { Stufe = t.Einstellungen.Gemeinsam.AktiveStufe.Name, Mindestersparnis = 10 })]);
        var alle = (await t.GleicheAbAsync(b, verworfen: verworfen)).ToDictionary(e => e.Name);
        Assert.Equal(SyncAktion.Auslassen, t.Plan(alle["Probiert.mkv"]).Aktion);
        Assert.Equal((SyncAktion.Entscheiden, Entscheidungsgrund.Fehler), (t.Plan(alle["Kurz.mkv"]).Aktion, t.Plan(alle["Kurz.mkv"]).Grund));
        Assert.Equal([Entscheidung.ErgebnisUebernehmen, Entscheidung.ErgebnisVerwerfen, Entscheidung.NeuKonvertieren, Entscheidung.Zurueckgestellt],
            Aktionsregeln.Moeglich(alle["Kurz.mkv"], t.Einstellungen.Gemeinsam));
        Assert.Equal(("Ergebnis", "Original"), (alle["Gut.mkv"].SpalteLinks, alle["Gut.mkv"].SpalteRechts));

        Assert.Equal(SyncAktion.ErgebnisUebernehmen, t.Plan(alle["Gut.mkv"]).Aktion);
        Assert.Equal(SyncAktion.Vermerken, t.Plan(alle["DV.mkv"]).Aktion);
        alle["Kurz.mkv"].Entscheidung = Entscheidung.ErgebnisVerwerfen;
        foreach (var n in new[] { "Gut.mkv", "DV.mkv", "Kurz.mkv" }) await t.Sync(b).FuehreAusAsync(alle[n], t.Plan(alle[n]));
        t.Enthaelt([@"D1\DV.mkv", @"D1\Filme\Gut.mkv", @"D1\Filme\Kurz.mkv", @"D1\Filme\Weg.mkv", @"D1\ShrinkSync\Review\Filme\Weg.mkv",
            @"D1\ShrinkSync\Backup\Filme\Gut.mkv", @"D1\ShrinkSync\Backup\ShrinkSync\Review\Filme\Kurz.mkv", @"D1\Probiert.mkv"]);
        Assert.True((await t.Leser.LiesAsync(dv)).CvTags.ContainsKey("CV_GEPRUEFT"));

        var csv = Path.Combine(t.Ordner, "liste.csv");
        CsvAusgabe.Schreibe(csv, [.. alle.Values], t.Einstellungen.Gemeinsam, a => $"{a}");
        var zeilen = File.ReadAllLines(csv).Select(z => z.Split("\";\"")).ToList();
        Assert.DoesNotContain(zeilen[0], f => f.Contains("D1") || f.Contains("D2"));
        Assert.All(zeilen, z => Assert.Equal(zeilen[0].Length, z.Length));
    }

    [FactMitWerkzeugen]
    public async Task WechselUndRechnerOhneD2VerlierenNichts()
    {
        using var t = Bibliothek(e => e.Gemeinsam.BildqualitaetPruefen = false);
        t.Kopiere(await t.VideoAsync(Seite.D1, "F.mkv", 1, sek: 5), Seite.D2, "F.mkv");
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        var beide = Kern.Konvertierung.Auftrag.Aus((await t.GleicheAbAsync(b)).Single(), t.Einstellungen.Gemeinsam);
        Assert.False(beide.NurD1);
        u.Ablage.StelleEin(beide);

        // Derselbe Ordner, aber ohne D2: Der Auftrag für beide Seiten bleibt liegen.
        var d2 = t.Pfade.D2;
        t.Einstellungen.DieserRechner.PfadD2 = "";
        Pfade eine = new(t.Einstellungen);
        Assert.Throws<DirectoryNotFoundException>(() => eine.Wurzel(Seite.D2));
        var bEine = Bestand.Lies(eine, t.Einstellungen.Gemeinsam);
        var vorher = t.Dateien();
        var u2 = new Umgebung(t, "R2", bEine);
        var k = await u2.KonverterAsync();
        k.Starte();
        // Für ihn ist nichts dabei, deshalb hört er von selbst auf.
        await k.WarteAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Empty(u2.Ablage.Erledigte());
        Assert.Equal(vorher, t.Dateien());

        // Neu eingestellt gilt er nur für D1. D2 wird nicht angerührt.
        var e = Assert.Single(await t.GleicheAbAsync(bEine));
        var nurD1 = Kern.Konvertierung.Auftrag.Aus(e, t.Einstellungen.Gemeinsam);
        Assert.True(u2.Ablage.StelleEin(nurD1));
        Assert.False(u2.Ablage.StelleEin(nurD1));
        Assert.False(k.Wecke());
        await LaufeBisLeerAsync(await u2.KonverterAsync(), u2.Ablage);
        t.Enthaelt([@"D1\F.mkv", @"D1\ShrinkSync\Backup\F.mkv", @"D2\F.mkv"]);

        // Zurück bei zwei Bibliotheken ist es ein gewöhnlicher Fall.
        t.Einstellungen.DieserRechner.PfadD2 = d2;
        var zurueck = Assert.Single(await t.GleicheAbAsync(t.Lies()));
        Assert.Equal(SyncAktion.D2Ersetzen, t.Plan(zurueck).Aktion);
    }

    [FactMitWerkzeugen]
    public async Task VollesLaufwerkHaeltAnStattZuScheitern()
    {
        using var t = Bibliothek(nurD1: true);
        var datei = await t.VideoAsync(Seite.D1, "F.mkv", 1);
        var b = t.Lies();
        var u = new Umgebung(t, "R1", b);
        var a = Kern.Konvertierung.Auftrag.Aus((await t.GleicheAbAsync(b)).Single(), t.Einstellungen.Gemeinsam);
        // Dünn besetzt belegt die Datei fast nichts, gibt sich aber größer als jedes Laufwerk hier.
        await Kern.Werkzeuge.Prozess.StarteAsync("fsutil", ["sparse", "setflag", datei]);
        Assert.True(File.GetAttributes(datei).HasFlag(FileAttributes.SparseFile));
        const long riesig = 15L << 40;
        using (var f = File.OpenWrite(datei)) f.SetLength(riesig);
        u.Ablage.StelleEin(a with { Quelle = a.Quelle with { Groesse = riesig, Info = a.Quelle.Info! with { DauerSek = 3e10 } } });
        var k = await u.KonverterAsync();
        k.Starte();
        for (var i = 0; i < 100 && k.Stoerung.Length == 0; i++) await Task.Delay(100);
        Assert.Contains("Zu wenig Platz", k.Stoerung);
        k.HalteAn();
        await k.WarteAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var (auftrag, bei) = Assert.Single(u.Ablage.Liste());
        Assert.Equal((0, null), (auftrag.Versuche, bei));
    }

    [Fact]
    public void ProtokollWeichtAusUndTraegtNach()
    {
        using var t = new Testbibliothek();
        var p = t.Protokoll("R1");
        // Liegt schon etwas auf diesem Rechner, weil D1 nicht erreichbar war, auch ohne den Rechner im Namen.
        Directory.CreateDirectory(t.LokaleProtokolle);
        File.WriteAllLines(Path.Combine(t.LokaleProtokolle, "Log_2026-12-20.csv"), ["\"Time\"", "\"alt\""]);
        p.Schreibe("Fertig", "A", "eins", 1, default);
        var datei = Assert.Single(Directory.GetFiles(t.Pfade.Protokolle, $"Log_{DateTime.Now:yyyy-MM-dd}_R1.csv"));
        Assert.Contains("alt", File.ReadAllText(Path.Combine(t.Pfade.Protokolle, "Log_2026-12-20_R1.csv")));
        Assert.Empty(Directory.GetFiles(t.LokaleProtokolle));

        // Excel hält die Datei offen.
        using (new FileStream(datei, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            p.Schreibe("Fertig", "A", "zwei", 1, default, "mit\nUmbruch");
            p.SchreibeLog("abc", "HandBrake");
        }
        Assert.Single(Directory.GetFiles(t.LokaleProtokolle));

        // Die Bibliothek ist weg. An ihrer Stelle darf nichts entstehen.
        Directory.Move(t.Pfade.D1, t.Pfade.D1 + "_weg");
        p.Schreibe("Fertig", "A", "drei", 1, default);
        p.SchreibeLog("def", "HandBrake");
        Assert.False(Directory.Exists(t.Pfade.D1));
        Assert.Equal(t.LokaleProtokolle, p.Ordner);
        Directory.Move(t.Pfade.D1 + "_weg", t.Pfade.D1);

        p.Schreibe("Fertig", "A", "vier", 1, default);
        Assert.Equal(["File", "eins", "zwei", "drei", "vier"], File.ReadAllLines(datei).Select(z => z.Split(';')[3].Trim('"')));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(t.Pfade.Protokolle, "handbrake"), "*_R1.log").Length);
        Assert.Empty(Directory.EnumerateFiles(t.LokaleProtokolle, "*", SearchOption.AllDirectories));
        // Ein Abgleich allein legt nichts an.
        using var neu = new Testbibliothek();
        neu.Lies();
        Assert.Empty(Directory.EnumerateFileSystemEntries(neu.Pfade.D1));
    }
}
