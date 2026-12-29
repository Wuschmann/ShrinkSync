using System.Globalization;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Tests;

/// <summary>Eigene Aufnahmen: Hochkant ist nur vermerkt, und Zeitpunkt, Ort und Gerät stehen nur in der Datei.</summary>
public class HandyvideoTests
{
    private static readonly DateTime Aufgenommen = new(2023, 5, 14, 10, 20, 30, DateTimeKind.Utc);
    private const string Ort = "+48.1000+011.5000/";

    [Theory]
    [InlineData(0, 1920, 1080), InlineData(90, 1080, 1920), InlineData(-90, 1080, 1920), InlineData(270, 1080, 1920), InlineData(180, 1920, 1080), InlineData(-180, 1920, 1080)]
    public void DrehungZaehltBeiDerAufloesung(int grad, int breite, int hoehe)
    {
        var v = FfprobeAuswertung.Werte($$"""{"streams":[{"codec_type":"video","width":1920,"height":1080,"sample_aspect_ratio":"4:3","side_data_list":[{"side_data_type":"Display Matrix","rotation":{{grad}}}]}]}""").Video!;
        Assert.Equal((breite, hoehe), (v.Breite, v.Hoehe));
        Assert.Equal(breite < hoehe ? 0.75 : 4 / 3.0, v.Sar, 6);
    }

    [Fact]
    public void HochkantIn4KBleibt4K() => Assert.True(new Rechenplan(new(), new(), null, null, 8).IstUhd(new() { Breite = 2160, Hoehe = 3840 }));

    [Fact]
    public void AlteFassungOhneOrtWirdVorgelegt()
    {
        Videodatei Datei(string name, params (string, string)[] angaben) => new()
        {
            Seite = Seite.D1, Ordner = "", Name = name, Groesse = 1000,
            Info = new() { DauerSek = 10, Video = new() { Codec = "hevc", Breite = 1280, Hoehe = 720, Fps = 30, Bit = 10 }, Aufnahme = angaben.ToDictionary(a => a.Item1, a => a.Item2) },
        };
        IEnumerable<string> Warnungen(Videodatei q, Videodatei z) => Paarvergleich.Vergleiche(q, z, true, new()).Befunde.Where(b => b.Bereich == "Aufnahme").Select(b => b.Text);
        var zeit = ("creation_time", "2023-05-14T10:20:30.000000Z");
        Assert.Single(Warnungen(Datei("a.mp4", zeit, ("location", Ort)), Datei("a.mkv", zeit)));
        Assert.Empty(Warnungen(Datei("a.mp4", zeit, ("location", Ort)), Datei("a.mkv", zeit, ("location", Ort))));
        // Einen Zeitpunkt trägt auch jeder gekaufte Film, das ist kein Befund.
        Assert.Empty(Warnungen(Datei("a.mp4", zeit), Datei("a.mkv")));
        Assert.Null(Datei("a.mp4", ("creation_time", "1970-01-01T00:00:00Z")).Info!.AufgenommenUtc);
    }

    [Fact]
    public void ReservierteCpuNimmtNurWasDieGrafikkarteNichtKann()
    {
        VideoSpur normal = new() { Breite = 3840, Hoehe = 2160 }, hdr10 = normal with { Transfer = "smpte2084" }, dv = hdr10 with { HatDolbyVision = true, DolbyVisionProfil = 8 }, plus = hdr10 with { Hdr10Plus = true };
        EncoderFund cpu = new("x265_10bit", true), gpu = new("nvenc_h265_10bit", true);
        var g = new GemeinsameEinstellungen { DynamischesHdr = DynamischesHdr.UeberCpu };
        Rechenplan Plan(bool nur, int gpuPlaetze = 1) => new(g, new() { CpuPlaetze = 1, GpuPlaetze = gpuPlaetze, CpuNurDynamischesHdr = nur }, cpu, gpuPlaetze > 0 ? gpu : null, 24);

        VideoSpur[] vorrat = [normal, hdr10, normal, dv, plus];
        Assert.Equal(3, Plan(true).Naechster(vorrat, Recheneinheit.Cpu, 1));
        Assert.Equal(-1, Plan(true).Naechster([normal, hdr10, normal], Recheneinheit.Cpu, 1));
        Assert.Equal(0, Plan(false).Naechster([normal, hdr10, normal], Recheneinheit.Cpu, 1));
        Assert.Equal(-1, Plan(true).Naechster([dv, plus], Recheneinheit.Gpu, 0));
        // Fällt die Grafikkarte weg, darf nichts liegen bleiben.
        Assert.Equal(1, Plan(true, 0).Naechster([normal, hdr10], Recheneinheit.Cpu, 0));
        Assert.Equal(0, Plan(true, 0).Naechster([normal], Recheneinheit.Cpu, 0));
    }

    /// <summary>x265 schreibt die HDR10+-Angaben aus hdr10plus.json in die Quelle. Dolby Vision lässt sich so nicht erzeugen.</summary>
    [FactMitWerkzeugen]
    public async Task Hdr10PlusUeberstehtDieCpu()
    {
        using var t = KonverterTests.Bibliothek(e => (e.Gemeinsam.DynamischesHdr, e.DieserRechner.CpuNurDynamischesHdr) = (DynamischesHdr.UeberCpu, true));
        var quelle = Path.Combine(t.Pfade.D1, "Plus.mkv");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Referenz", "hdr10plus.json"), Path.Combine(t.Ordner, "plus.json"));
        var ffmpeg = new System.Diagnostics.ProcessStartInfo(Testbibliothek.FFmpeg!) { WorkingDirectory = t.Ordner, RedirectStandardError = true };
        foreach (var a in new[] { "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=24:d=4,noise=alls=4:allf=t,format=yuv420p10le,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc", "-pix_fmt", "yuv420p10le", "-c:v", "libx265", "-b:v", "30M", "-preset", "ultrafast",
            "-x265-params",
            "log-level=error:hdr10=1:repeat-headers=1:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,50):max-cll=1000,400:dhdr10-info=plus.json", quelle }) ffmpeg.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(ffmpeg)!)
        {
            var fehler = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            Assert.True(p.ExitCode == 0, fehler);
        }
        File.Delete(Path.Combine(t.Ordner, "plus.json"));
        t.Kopiere(quelle, Seite.D2, "Plus.mkv");
        var b = t.Lies();
        var u = new KonverterTests.Umgebung(t, "R1", b);
        var e = (await t.GleicheAbAsync(b)).Single();
        Assert.True(e.D1!.Info!.Video!.Hdr10Plus);
        Assert.Equal(SyncAktion.Konvertieren, t.Plan(e).Aktion);
        u.Ablage.StelleEin(Auftrag.Aus(e, t.Einstellungen.Gemeinsam));
        await KonverterTests.LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);

        var erledigt = Assert.Single(u.Ablage.Erledigte());
        Assert.True(erledigt.Ausgang == Ausgang.Ersetzt, $"{erledigt.Ausgang} {erledigt.Hinweis}");
        var v = (await t.Leser.LiesAsync(Path.Combine(t.Pfade.D2, "Plus.mkv"))).Video!;
        Assert.Equal(("hevc", 10, true, true, true, "smpte2084"), (v.Codec, v.Bit, v.Hdr10Plus, v.HatMastering, v.HatMaxCll, v.Transfer));
    }

    [FactMitWerkzeugen]
    public async Task HochkantUndAufnahmeangabenBleibenErhalten()
    {
        using var t = KonverterTests.Bibliothek();
        var roh = await t.VideoAsync(Seite.D1, "roh.mp4", 1, sek: 6, groesse: "640x360");
        foreach (var (name, grad) in new[] { ("Quer.mp4", 0), ("Hochkant.mp4", 90), ("Kopfüber.mov", 180) })
        {
            var ziel = Path.Combine(t.Pfade.D1, name);
            var r = await Prozess.StarteAsync(Testbibliothek.FFmpeg!, ["-v", "error", "-display_rotation", $"{grad}", "-i", roh, "-c", "copy", "-metadata", $"creation_time={Aufgenommen:yyyy-MM-ddTHH:mm:ssZ}", "-metadata", $"location={Ort}", ziel]);
            Assert.True(r.Exitcode == 0, r.Fehler);
            File.SetLastWriteTimeUtc(ziel, Aufgenommen);
            t.Kopiere(ziel, Seite.D2, name);
        }
        File.Delete(roh);
        var b = t.Lies();
        var u = new KonverterTests.Umgebung(t, "R1", b);
        foreach (var e in await t.GleicheAbAsync(b))
        {
            var a = Auftrag.Aus(e, t.Einstellungen.Gemeinsam);
            // Wie aus einer älteren Fassung: Drehung und Aufnahmeangaben fehlen im Auftrag.
            u.Ablage.StelleEin(a with { Lesefassung = 0, Quelle = a.Quelle with { Info = a.Quelle.Info! with { Aufnahme = new Dictionary<string, string>(), Video = a.Quelle.Info.Video! with { Breite = 640, Hoehe = 360 } } } });
        }
        await KonverterTests.LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);

        Assert.All(u.Ablage.Erledigte(), x => Assert.True(x.Ausgang == Ausgang.Ersetzt && x.Bildqualitaet?.Tief > 90, $"{x.Name}: {x.Ausgang} {x.Hinweis} {x.Bildqualitaet}"));
        foreach (var wurzel in new[] { t.Pfade.D1, t.Pfade.D2 })
            foreach (var (name, breite, hoehe) in new[] { ("Quer.mkv", 640, 360), ("Hochkant.mkv", 360, 640), ("Kopfüber.mkv", 640, 360) })
            {
                var pfad = Path.Combine(wurzel, name);
                var i = await t.Leser.LiesAsync(pfad);
                Assert.Equal((breite, hoehe, 1.0), (i.Video!.Breite, i.Video.Hoehe, i.Video.Sar));
                Assert.Equal((Aufgenommen, Ort), (i.AufgenommenUtc!.Value, i.Aufnahme["location"]));
                Assert.Equal(Aufgenommen, File.GetLastWriteTimeUtc(pfad));
                Assert.True(DateTime.Parse(i.Cv("CV_DATUM"), CultureInfo.InvariantCulture) > DateTime.Now.AddHours(-1));
            }
        Assert.All(await t.GleicheAbAsync(t.Lies()), e => Assert.Equal(Einordnung.Gleich, e.Einordnung));
    }
}
