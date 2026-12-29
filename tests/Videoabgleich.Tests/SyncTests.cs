using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;

namespace Videoabgleich.Tests;

/// <summary>Die Sync-Aktionen an echten kleinen Dateien. Wichtigste Zusicherung: Es geht nie etwas verloren.</summary>
public class SyncTests
{
    [FactMitWerkzeugen]
    public async Task AlleAktionenFuehrenZumAbgeglichenenStand()
    {
        using var t = new Testbibliothek();
        await t.VideoAsync(Seite.D1, @"Filme\Nur D1.mkv", 1);
        await t.VideoAsync(Seite.D2, @"Filme\Nur D2.mkv", 2);
        t.Kopiere(await t.VideoAsync(Seite.D1, @"Filme\Drama\Ort.mkv", 3), Seite.D2, @"Alt\Ort.mkv");
        // D2 trägt das Original mit anderer Endung und in einem anderen Ordner.
        await t.KonvertierteAsync(await t.VideoAsync(Seite.D2, @"Alt\Konvertiert.mp4", 4), Seite.D1, @"Filme\Konvertiert.mkv");
        // Konvertiert ist nur die Datei auf D2, der Ort auf D1 gilt trotzdem.
        await t.KonvertierteAsync(await t.VideoAsync(Seite.D1, @"Filme\Andersherum.mkv", 5), Seite.D2, @"Alt\Andersherum.mkv");
        // Fertiges Ergebnis im Ergebnisordner.
        var wartet = await t.VideoAsync(Seite.D1, @"Filme\Wartet.mkv", 6);
        t.Kopiere(wartet, Seite.D2, @"Filme\Wartet.mkv");
        await t.KonvertierteAsync(wartet, Seite.D1, @"ShrinkSync\Review\Filme\Wartet.mkv");
        var inhalt = t.Dateien().Select(d => Testbibliothek.Summe(Path.Combine(t.Ordner, d))).ToHashSet();

        var b = t.Lies();
        var eintraege = await t.GleicheAbAsync(b);
        Assert.Equal(
            [("Andersherum.mkv", SyncAktion.D1Ersetzen), ("Konvertiert.mkv", SyncAktion.D2Ersetzen), ("Nur D1.mkv", SyncAktion.NachD2Kopieren),
             ("Nur D2.mkv", SyncAktion.NachD1Kopieren), ("Ort.mkv", SyncAktion.Konvertieren), ("Wartet.mkv", SyncAktion.ErgebnisUebernehmen)],
            eintraege.Select(e => (e.Name, t.Plan(e).Aktion)).OrderBy(x => x.Name));

        var schlange = new Syncschlange(t.Sync(b), new(), t.Protokoll());
        // Ort.mkv ist Kandidat fürs Konvertieren, hier nur an den richtigen Platz bringen.
        Assert.Equal(6, schlange.StelleEin(eintraege.Select(e => (e, e.Name == "Ort.mkv" ? new(SyncAktion.AufD2Verschieben) : t.Plan(e)))));
        await schlange.WarteAsync();
        Assert.All(schlange.Vorgaenge, v => Assert.True(v.Stand == Vorgangsstand.Fertig, $"{v.Eintrag.Name}: {v.Meldung}"));

        t.Enthaelt([@"D1\Filme\Andersherum.mkv", @"D1\Filme\Drama\Ort.mkv", @"D1\Filme\Konvertiert.mkv", @"D1\Filme\Nur D1.mkv", @"D1\Filme\Nur D2.mkv", @"D1\Filme\Wartet.mkv",
             @"D1\ShrinkSync\Backup\Filme\Andersherum.mkv", @"D1\ShrinkSync\Backup\Filme\Wartet.mkv",
             @"D2\Filme\Andersherum.mkv", @"D2\Filme\Drama\Ort.mkv", @"D2\Filme\Konvertiert.mkv", @"D2\Filme\Nur D1.mkv", @"D2\Filme\Nur D2.mkv", @"D2\Filme\Wartet.mkv",
             @"D2\ShrinkSync\Backup\Alt\Konvertiert.mp4", @"D2\ShrinkSync\Backup\Filme\Wartet.mkv"]);
        // Nichts verloren, nichts Neues: Jeder Inhalt von vorher ist noch da.
        Assert.Equal(inhalt.Order(), t.Dateien().Select(d => Testbibliothek.Summe(Path.Combine(t.Ordner, d))).Distinct().Order());

        // Der fortgeschriebene Bestand entspricht dem, was wirklich daliegt.
        string[] Kurz(IEnumerable<Eintrag> l) => [.. l.Select(e => $"{e.Kennung} {e.Einordnung}").Order()];
        var neu = await t.GleicheAbAsync(t.Lies());
        Assert.Equal(Kurz(neu), Kurz(await t.GleicheAbAsync(b)));
        Assert.All(neu, e => Assert.Contains(e.Einordnung, new[] { Einordnung.Gleich, Einordnung.Identisch }));
        Assert.DoesNotContain(neu, e => e.AndererOrdner);
    }

    [FactMitWerkzeugen]
    public async Task GeaenderteUndBelegteDateienWerdenNichtAngetastet()
    {
        using var t = new Testbibliothek();
        var quelle = await t.VideoAsync(Seite.D2, @"Filme\A.mp4", 1);
        await t.KonvertierteAsync(quelle, Seite.D1, @"Filme\A.mkv");
        await t.VideoAsync(Seite.D1, @"Filme\B.mkv", 2);
        var b = t.Lies();
        var eintraege = await t.GleicheAbAsync(b);
        Eintrag a = eintraege.Single(e => e.Name == "A.mkv"), nurD1 = eintraege.Single(e => e.Name == "B.mkv");

        // Das Original wurde nach dem Abgleich verändert.
        await File.AppendAllTextAsync(quelle, "x");
        var vorher = t.Dateien();
        Assert.Contains("geändert", (await Assert.ThrowsAsync<SyncFehler>(() => t.Sync(b).FuehreAusAsync(a, t.Plan(a)))).Message);
        // Am Ziel liegt inzwischen etwas anderes.
        File.WriteAllText(Path.Combine(t.Pfade.D2, @"Filme\B.mkv"), "fremd");
        Assert.Contains("schon eine andere Datei", (await Assert.ThrowsAsync<SyncFehler>(() => t.Sync(b).FuehreAusAsync(nurD1, t.Plan(nurD1)))).Message);
        Assert.Equal("fremd", File.ReadAllText(Path.Combine(t.Pfade.D2, @"Filme\B.mkv")));
        Assert.Equal([.. vorher, @"D2\Filme\B.mkv"], t.Dateien());

        // Das Original ist gerade geöffnet: Es lässt sich nicht sichern, also wird auch nichts ersetzt.
        b = t.Lies();
        a = (await t.GleicheAbAsync(b)).Single(e => e.Name == "A.mkv");
        using (new FileStream(quelle, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAnyAsync<IOException>(() => t.Sync(b).FuehreAusAsync(a, new(SyncAktion.D2Ersetzen)));
        Assert.Equal([.. vorher, @"D2\Filme\B.mkv"], t.Dateien());
    }

    [FactMitWerkzeugen]
    public async Task AbbruchLaesstKeineHalbenDateienZurueck()
    {
        using var t = new Testbibliothek();
        Directory.CreateDirectory(Path.Combine(t.Pfade.D1, "Filme"));
        using (var f = File.Create(Path.Combine(t.Pfade.D1, @"Filme\Gross.mkv"))) f.SetLength(400L << 20);
        var b = t.Lies();
        var e = (await t.GleicheAbAsync(b)).Single();
        using var abbruch = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t.Sync(b).FuehreAusAsync(e, t.Plan(e), _ => abbruch.Cancel(), abbruch.Token));
        t.Enthaelt([@"D1\Filme\Gross.mkv"]);
    }

    [FactMitWerkzeugen]
    public async Task SicherungBehaeltBeideLaesstSichZurueckholenUndLoeschen()
    {
        using var t = new Testbibliothek();
        var ziel = Path.Combine(t.Pfade.D2, @"Filme\F.mkv");
        for (var i = 1; i <= 2; i++)
        {
            var original = await t.VideoAsync(Seite.D2, @"Filme\F.mkv", i);
            if (File.Exists(Path.Combine(t.Pfade.D1, @"Filme\F.mkv"))) File.Delete(Path.Combine(t.Pfade.D1, @"Filme\F.mkv"));
            await t.KonvertierteAsync(original, Seite.D1, @"Filme\F.mkv");
            var b = t.Lies();
            var e = (await t.GleicheAbAsync(b)).Single();
            await t.Sync(b).FuehreAusAsync(e, t.Plan(e));
        }
        var s = new Sicherung(t.Pfade, "TEST");
        var liste = s.Liste();
        Assert.Equal(2, liste.Count);
        Assert.All(liste, g => Assert.True(g is { Seite: Seite.D2, Urspruenglich: @"Filme\F.mkv", Zeit: not null, Rechner: "TEST" }));
        Assert.Contains("[gesichert ", liste[1].Pfad);

        // Zurückholen: Die konvertierte Fassung wandert dafür in die Sicherung.
        var konvertiert = Testbibliothek.Summe(ziel);
        var juenger = Testbibliothek.Summe(s.Voll(liste[1]));
        s.StelleWiederHer(liste[1]);
        Assert.Equal(juenger, Testbibliothek.Summe(ziel));
        Assert.Contains(s.Liste(), g => Testbibliothek.Summe(s.Voll(g)) == konvertiert);
        // Ein zweites Mal mit der alten Liste, etwa von einem anderen Rechner: Nichts darf sich bewegen.
        var stand = s.Liste();
        Assert.Throws<SyncFehler>(() => s.StelleWiederHer(liste[1]));
        Assert.Throws<SyncFehler>(() => s.Loesche(liste[1]));
        Assert.Equal(stand, s.Liste());
        Assert.Equal(juenger, Testbibliothek.Summe(ziel));
        // Der Abgleich zählt den Sicherungsordner nicht mit.
        Assert.Single(t.Lies().Abbild().D2);

        Assert.Throws<SyncFehler>(() => s.Loesche(liste[0] with { Pfad = @"..\Filme\F.mkv" }));
        foreach (var g in s.Liste()) s.Loesche(g);
        Assert.Empty(s.Liste());
        Assert.True(File.Exists(ziel));
    }

    [Fact]
    public void NichtErreichbareSeiteWirdGemeldet()
    {
        using var t = new Testbibliothek();
        var d = new Videodatei { Seite = Seite.D1, Ordner = "Filme", Name = "A.mkv", Groesse = 3 };
        Directory.CreateDirectory(Path.Combine(t.Pfade.D1, "Filme"));
        File.WriteAllText(t.Pfade.Voll(d), "abc");
        var s = new Sicherung(t.Pfade, "TEST");
        s.Lege(d, "");
        var fehlen = new List<Seite>();
        Assert.Single(s.Liste(fehlen));
        Assert.Empty(fehlen);
        // Wie ein NAS, das nicht antwortet: Nur die Sicherungen von D1 stehen in der Liste, und das wird gesagt.
        Directory.Delete(t.Pfade.D2, true);
        Assert.Single(s.Liste(fehlen));
        Assert.Equal([Seite.D2], fehlen);
    }

    /// <summary>Löschen betrifft alle Seiten und geht wie jede Änderung in die Sicherung, auch eine Kopie, die erst nach dem Abgleich
    /// dazukam. Sonst käme die Datei beim nächsten Sync zurück.</summary>
    [FactMitWerkzeugen]
    public async Task LoeschenGehtAufAllenSeitenInDieSicherung()
    {
        using var t = new Testbibliothek();
        var a = await t.VideoAsync(Seite.D1, @"Filme\A.mkv", 1);
        t.Kopiere(a, Seite.D2, @"Filme\A.mkv");
        var nur = await t.VideoAsync(Seite.D1, @"Filme\Nur.mkv", 2);
        var c = await t.VideoAsync(Seite.D1, @"Filme\C.mkv", 3);
        t.Kopiere(c, Seite.D2, @"Filme\C.mkv");
        var b = t.Lies();
        var alle = (await t.GleicheAbAsync(b)).ToDictionary(e => e.Name);
        t.Kopiere(nur, Seite.D2, @"Filme\Nur.mkv");
        File.AppendAllText(Path.Combine(t.Pfade.D2, @"Filme\C.mkv"), "x");

        var sync = t.Sync(b);
        Assert.Equal(2, sync.Loesche(alle["A.mkv"]).Count);
        Assert.Equal(2, sync.Loesche(alle["Nur.mkv"]).Count);
        // Geändert seit dem Abgleich: Auch die unveränderte Seite bleibt liegen.
        Assert.Throws<SyncFehler>(() => sync.Loesche(alle["C.mkv"]));
        t.Enthaelt([@"D1\Filme\C.mkv", @"D1\ShrinkSync\Backup\Filme\A.mkv", @"D1\ShrinkSync\Backup\Filme\Nur.mkv", @"D2\Filme\C.mkv",
            @"D2\ShrinkSync\Backup\Filme\A.mkv", @"D2\ShrinkSync\Backup\Filme\Nur.mkv"]);
        var gesichert = sync.Sicherung.Liste();
        Assert.All(gesichert, g => Assert.True(g is { ErsetztDurch: "", Zeit: not null }, $"{g}"));

        // Zurückholen geht wie bei jeder Sicherung.
        foreach (var g in gesichert.Where(g => g.Urspruenglich == @"Filme\A.mkv")) sync.Sicherung.StelleWiederHer(g);
        var neu = await t.GleicheAbAsync(t.Lies());
        Assert.Equal(Einordnung.Identisch, neu.Single(e => e.Name == "A.mkv").Einordnung);
        Assert.DoesNotContain(neu, e => e.Name == "Nur.mkv");
    }

    [FactMitWerkzeugen]
    public async Task VermerkUndNachmarkierung()
    {
        using var t = new Testbibliothek();
        var dv = await t.VideoAsync(Seite.D1, "DV.mkv", 1);
        t.Kopiere(dv, Seite.D2, @"Alt\DV.mkv");
        await t.KonvertierteAsync(await t.VideoAsync(Seite.D2, "U.mkv", 2), Seite.D1, "U [ungetaggt].mkv", tags: false);
        var b = t.Lies();
        // Dolby Vision lässt sich nicht erzeugen, deshalb die Angaben nachbilden.
        var d1 = b.Abbild().D1.Single(d => d.Name == "DV.mkv");
        var info = await t.Leser.LiesAsync(dv);
        b.Setze(d1 with { Info = info with { Video = info.Video! with { HatDolbyVision = true, DolbyVisionProfil = 8 } } });
        var eintraege = await t.GleicheAbAsync(b);

        var e = eintraege.Single(x => x.Name == "DV.mkv");
        Assert.True(t.Plan(e) is { Aktion: SyncAktion.Vermerken, MitVerschieben: true });
        await t.Sync(b).FuehreAusAsync(e, t.Plan(e));
        Assert.Equal(Testbibliothek.Summe(dv), Testbibliothek.Summe(Path.Combine(t.Pfade.D2, "DV.mkv")));
        Assert.True(b.Abbild().D1.Single(d => d.Name == "DV.mkv").IstGeprueft);

        var u = eintraege.Single(x => x.Name.StartsWith('U'));
        Assert.Equal(Entscheidungsgrund.Warnung, t.Plan(u).Grund);
        Assert.Contains(Entscheidung.MarkierungNachholen, Aktionsregeln.Moeglich(u, t.Einstellungen.Gemeinsam));
        Assert.DoesNotContain(Entscheidung.D1Behalten, Aktionsregeln.Moeglich(u, t.Einstellungen.Gemeinsam));
        u.Entscheidung = Entscheidung.MarkierungNachholen;
        await t.Sync(b).FuehreAusAsync(u, t.Plan(u));
        u = (await t.GleicheAbAsync(t.Lies())).Single(x => x.Name.StartsWith('U'));
        Assert.Equal("U.mkv", u.Name);
        Assert.Equal(SyncAktion.D2Ersetzen, t.Plan(u).Aktion);
    }

    [FactMitWerkzeugen]
    public async Task EntscheidungenUndPaarungenUeberdauernDenAbgleich()
    {
        using var t = new Testbibliothek();
        await t.VideoAsync(Seite.D1, @"A\Pilot.mkv", 1, sek: 8);
        await t.VideoAsync(Seite.D2, @"B\Pilot.mkv", 2, sek: 4);
        var datei = Path.Combine(t.Ordner, "merkliste.json");
        var m = new Merkliste(datei);
        var b = t.Lies();
        var e = (await t.GleicheAbAsync(b, m)).Single();
        Assert.Equal(Entscheidungsgrund.UnsichereZuordnung, t.Plan(e).Grund);

        e.Entscheidung = Entscheidung.VerschiedeneInhalte;
        m.Merke([e]);
        e = (await t.GleicheAbAsync(b, m = new(datei))).Single();
        Assert.Equal(SyncAktion.BeideKopieren, t.Plan(e).Aktion);

        m.Paare(e.D1!, e.D2!);
        e = (await t.GleicheAbAsync(b, new(datei))).Single();
        Assert.Equal((Zuordnungsweg.Benutzer, Entscheidungsgrund.AndereFassung), (e.Weg, t.Plan(e).Grund));
        m.Trenne(e);

        e = (await t.GleicheAbAsync(b, new(datei))).Single();
        e.Entscheidung = Entscheidung.VerschiedeneInhalte;
        await t.Sync(b).FuehreAusAsync(e, t.Plan(e));
        t.Enthaelt([@"D1\A\Pilot.mkv", @"D1\B\Pilot.mkv", @"D2\A\Pilot.mkv", @"D2\B\Pilot.mkv"]);
        Assert.All(await t.GleicheAbAsync(b), x => Assert.Equal(Einordnung.Identisch, x.Einordnung));
    }

    [Fact]
    public async Task LeitungLaesstFertigesVor()
    {
        var l = new Leitung();
        var folge = new List<string>();
        var erste = await l.NimmAsync(false, default);
        async Task Nimm(string name, bool vorrang, CancellationToken ct = default) { using (await l.NimmAsync(vorrang, ct)) lock (folge) folge.Add(name); }
        using var abbruch = new CancellationTokenSource();
        Task[] alle = [Nimm("holen 1", false), Nimm("holen 2", false), Nimm("abgeben", true)];
        var weg = Nimm("abgebrochen", true, abbruch.Token);
        abbruch.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => weg);
        erste.Dispose();
        erste.Dispose();
        await Task.WhenAll(alle).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["abgeben", "holen 1", "holen 2"], folge);
    }
}
