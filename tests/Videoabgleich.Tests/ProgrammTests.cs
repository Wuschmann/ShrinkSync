using System.Text.RegularExpressions;
using Videoabgleich.Kern;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Tests;

/// <summary>Die lernende Schätzung, die Angaben zur App und die Vorgaben der Einrichtung.</summary>
public class ProgrammTests
{
    private static readonly GemeinsameEinstellungen Regeln = new();

    /// <summary>Ein Bildpunkt je Sekunde, 8 Millionen Sekunden: errechnet ist dann eine Million mal die erwarteten bpp in Bytes.</summary>
    private static MedienInfo Info(int breite, string stufe = "") => new()
    {
        DauerSek = 8_000_000,
        Video = new() { Breite = breite, Hoehe = 1, Fps = 1.0 / breite },
        CvTags = stufe.Length == 0 ? new Dictionary<string, string>() : new() { ["CV_VERSION"] = "1", ["CV_QUALITAET"] = stufe },
    };

    private static Eintrag Konvertiert(long groesse, int breite = 1920, string? stufe = null, bool aufD2 = false)
    {
        var d = new Videodatei { Seite = Seite.D1, Ordner = "", Name = $"{Guid.NewGuid()}.mkv", Groesse = groesse, Info = Info(breite, stufe ?? Regeln.AktiveStufe.Name) };
        return new() { Einordnung = aufD2 ? Einordnung.Gleich : Einordnung.Einzeln, D1 = d, D2 = aufD2 ? d with { Seite = Seite.D2 } : null };
    }

    [Fact]
    public void ErsparnisLerntAusFertigenDateien()
    {
        var bpp = Regeln.AktiveStufe.ErwarteteBpp;
        var errechnet = bpp * 1_000_000;
        long quelle = 1_000_000;
        long Schaetze(IEnumerable<Eintrag> e, int breite = 1920) => new Erfahrung(e, Regeln).Schaetze(Info(breite), quelle)!.Value;

        // Ohne Erfahrung: 30 % weniger als errechnet.
        var vorsichtig = (long)((quelle - errechnet) * 0.7);
        Assert.Equal(vorsichtig, Schaetze([]));
        Assert.Contains("Vorsichtig", new Erfahrung([], Regeln).Herkunft);
        // Neun reichen nicht. Unkonvertierte, nachträglich markierte und andere Stufen zählen nicht mit.
        var andere = Regeln.Qualitaetsstufen.First(s => s.Name != Regeln.AktiveStufe.Name).Name;
        Eintrag[] neun = [.. Enumerable.Range(0, 9).Select(_ => Konvertiert((long)(errechnet * 2))), .. Enumerable.Range(0, 10).Select(_ => Konvertiert(1, stufe: andere)),
            .. Enumerable.Range(0, 5).Select(_ => Konvertiert(1, stufe: "unbekannt"))];
        Assert.Equal(vorsichtig, Schaetze(neun));
        // Mit dem zehnten gilt das eigene Ergebnis: doppelt so groß wie errechnet.
        var zehn = neun.Append(Konvertiert((long)(errechnet * 2))).ToList();
        Assert.Equal(quelle - (long)(errechnet * 2), Schaetze(zehn));
        Assert.Contains("10 Dateien", new Erfahrung(zehn, Regeln).Herkunft);
        // Dieselbe Datei auf D1 und D2 zählt einmal.
        Assert.Equal(vorsichtig, Schaetze([.. Enumerable.Range(0, 9).Select(_ => Konvertiert((long)(errechnet * 2), aufD2: true))]));
        // Ist das Ergebnis größer als das Original, spart es nichts.
        Assert.Equal(0, Schaetze([.. Enumerable.Range(0, 10).Select(_ => Konvertiert(quelle * 2))]));

        // 4K für sich, sobald es genug sind. Bis dahin gilt alles zusammen.
        var uhd = Enumerable.Range(0, 3).Select(_ => Konvertiert((long)(errechnet * 4), breite: 3840)).ToList();
        var beide = zehn.Concat(uhd).ToList();
        Assert.InRange(Schaetze(beide, 3840), quelle - (long)(errechnet * (2.0 * 10 + 4 * 3) / 13) - 1, quelle - (long)(errechnet * (2.0 * 10 + 4 * 3) / 13) + 1);
        Assert.Equal(quelle - (long)(errechnet * 2), Schaetze(beide));
        var vieleUhd = beide.Concat(Enumerable.Range(0, 7).Select(_ => Konvertiert((long)(errechnet * 4), breite: 3840))).ToList();
        Assert.InRange(Schaetze(vieleUhd, 3840), quelle - (long)(errechnet * 4) - 1, quelle - (long)(errechnet * 4) + 1);
    }

    [Fact]
    public void AngabenZurVersionPassen()
    {
        Assert.Equal(Programm.Version, Programm.Neu.Nummer);
        Assert.InRange(Programm.Neu.Punkte.Length, 1, 6);
    }

    [Fact]
    public void AbsturzStehtInEinerDatei()
    {
        var ordner = Path.Combine(Directory.CreateTempSubdirectory("videoabgleich_test_").FullName, "protokolle");
        try
        {
            var pfad = Protokoll.SchreibeAbsturz(ordner, new InvalidOperationException("Testfehler"));
            Assert.NotNull(pfad);
            Assert.Contains("Testfehler", File.ReadAllText(pfad));
            Assert.StartsWith($"{Programm.Name} {Programm.Version}", File.ReadAllText(pfad));
        }
        finally { Directory.Delete(Path.GetDirectoryName(ordner)!, true); }
    }

    [FactMitWerkzeugen]
    public async Task VersionenDerWerkzeuge()
    {
        foreach (var (paket, fundort) in Werkzeugkasten.Suche().Pakete)
            if (fundort is not null) Assert.Matches(new Regex(@"^\d+(\.\d+)+$"), await paket.VersionAsync(fundort));
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4070", "Nvidia")]
    [InlineData("Quadro P2000", "Nvidia")]
    [InlineData("AMD Radeon RX 7800 XT", "Amd")]
    [InlineData("Radeon(TM) Graphics", "Amd")]
    [InlineData("Intel(R) UHD Graphics 770", null)]
    [InlineData("Microsoft Basic Display Adapter", null)]
    public void HerstellerDerGrafikkarte(string name, string? hersteller) => Assert.Equal(hersteller, Grafikkarten.Hersteller(name));

    [Fact]
    public void SucheNenntDenEncoderDesHerstellers()
    {
        Assert.Contains("NVENC", Uri.UnescapeDataString(Grafikkarten.Suche("NVIDIA GeForce RTX 3060")));
        Assert.Contains("VCN", Uri.UnescapeDataString(Grafikkarten.Suche("AMD Radeon RX 6600")));
    }

    /// <summary>Ohne Einstellungsdatei: die Stufe, die für den Alltag meist passt, und keine CPU-Plätze, weil x265 sehr lange braucht.</summary>
    [Fact]
    public void NeueNutzerBekommenDieVorgaben()
    {
        var ordner = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var e = new Einstellungsspeicher(Path.Combine(ordner, "einstellungen.json")).Lade();
            Assert.Equal(("Konservativ", 0, true), (e.Gemeinsam.Stufe, e.DieserRechner.CpuPlaetze, e.DieserRechner.WachBleiben));
            Assert.True(e.DieserRechner.GpuPlaetze > 0);
            Assert.False(e.DieserRechner.IstEingerichtet);
        }
        finally { Directory.Delete(ordner, true); }
    }
}
