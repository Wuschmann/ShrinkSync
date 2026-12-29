using System.Text.Json;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Tests;

/// <summary>Überspringen von Dolby Vision und HDR10+ samt Vermerk in der Datei.</summary>
public class PruefvermerkTests
{
    private static readonly VideoSpur Hdr10 = new() { Codec = "hevc", Breite = 3840, Hoehe = 2160, Fps = 24, Transfer = "smpte2084" };
    private static readonly VideoSpur Dv8 = Hdr10 with { HatDolbyVision = true, DolbyVisionProfil = 8 };
    private static readonly VideoSpur Dv5 = Dv8 with { DolbyVisionProfil = 5 };
    private static readonly VideoSpur Plus = Hdr10 with { Hdr10Plus = true };
    private static readonly DateTime Zeit = new(2026, 12, 20, 10, 30, 0, DateTimeKind.Utc);

    private static Rechenplan Plan(GemeinsameEinstellungen g) =>
        new(g, new(), new("x265_10bit", true), new("nvenc_h265_10bit", true), 16);

    private static Videodatei Datei(VideoSpur v, Seite seite = Seite.D1, string name = "Film.mkv", string ordner = "Filme",
        IEnumerable<KeyValuePair<string, string>>? tags = null) => new()
    {
        Seite = seite, Ordner = ordner, Name = name, Groesse = 50_000_000_000,
        Info = new() { DauerSek = 6000, Video = v, CvTags = new Dictionary<string, string>(tags ?? [], StringComparer.OrdinalIgnoreCase) },
    };

    [Fact]
    public void UeberspringenIstDieVorgabe()
    {
        var plan = Plan(new());
        Assert.Equal("Dolby Vision Profil 8, laut Einstellung übersprungen", plan.Ausschlussgrund(Datei(Dv8)));
        Assert.Equal("Dolby Vision Profil 5, laut Einstellung übersprungen", plan.Ausschlussgrund(Datei(Dv5)));
        Assert.Equal("HDR10+, laut Einstellung übersprungen", plan.Ausschlussgrund(Datei(Plus)));
        Assert.Null(plan.Ausschlussgrund(Datei(Hdr10)));
        Assert.True(plan.Passt(Hdr10, Recheneinheit.Gpu));
    }

    [Fact]
    public void CpuUndGpuLassenSichWaehlen()
    {
        var cpu = Plan(new() { DynamischesHdr = DynamischesHdr.UeberCpu });
        Assert.All([Dv8, Dv5, Plus], v => Assert.True(cpu.Passt(v, Recheneinheit.Cpu) && !cpu.Passt(v, Recheneinheit.Gpu)));
        Assert.True(cpu.Passt(Hdr10, Recheneinheit.Gpu));
        var gpu = Plan(new() { DynamischesHdr = DynamischesHdr.UeberGpu });
        Assert.True(gpu.Passt(Dv8, Recheneinheit.Gpu) && gpu.Passt(Plus, Recheneinheit.Gpu) && !gpu.Passt(Dv5, Recheneinheit.Gpu));
        Assert.Null(gpu.Ausschlussgrund(Datei(Dv8)));
    }

    /// <summary>Verworfenes Ergebnis: alle Angaben stehen im Vermerk und lassen sich zurücklesen.</summary>
    [Fact]
    public void VersuchStehtImVermerk()
    {
        var v = new Versuch
        {
            Name = "Film.mkv", Ordner = "Filme", Groesse = 50_000_000_000, Stufe = "Transparent", Mindestersparnis = 10, Encoder = "nvenc_h265_10bit",
            Preset = "slowest", Wert = 28, HandBrake = "1.11.2", Ergebnisgroesse = 46_500_000_000, Zeit = Zeit, Rechner = "RECHNER-1", App = "ShrinkSync 0.14.0",
        };
        var tags = v.Tags();
        Assert.Equal(("saves too little", "7.0", "0"), (Wert("CV_GEPRUEFT_ERGEBNIS"), Wert("CV_GEPRUEFT_ERSPARNIS"), Wert("CV_GEPRUEFT_ABGEBROCHEN")));
        Assert.DoesNotContain(tags, t => t.Key == "CV_VERSION");
        var d = Datei(Hdr10 with { Transfer = "bt709" }, tags: tags) with { Groesse = 50_000_000_600 };
        Assert.True(d.IstGeprueft && !d.IstKonvertiert);
        Assert.Equal(50_000_000_000, d.Vergleichsgroesse);
        Assert.Equal(v, Versuch.Aus(d));
        // In älteren Dateien steht das Ergebnis deutsch.
        var deutsch = tags.Select(t => t.Key == "CV_GEPRUEFT_ERGEBNIS" ? new KeyValuePair<string, string>(t.Key, "spart zu wenig") : t).ToList();
        Assert.Equal(v, Versuch.Aus(Datei(Hdr10 with { Transfer = "bt709" }, tags: deutsch) with { Groesse = 50_000_000_600 }));
        Assert.Null(Versuch.Aus(Datei(Dv8, tags: CvMarkierung.Pruefvermerk(Datei(Dv8), "RECHNER-1", Zeit))));

        Assert.Equal("spart nur 7 % (verlangt 10 %)", v.Kurztext);
        var abgebrochen = v with { Abgebrochen = true, Ergebnisgroesse = 30_000_000_000 };
        Assert.Equal("spart weniger als 10 %", abgebrochen.Kurztext);
        Assert.Equal("below 10", abgebrochen.Tags().Single(t => t.Key == "CV_GEPRUEFT_ERSPARNIS").Value);

        // Gilt, solange Stufe gleich und die erreichten 7 % auch heute nicht reichen. Bei 8 % würde sie wieder verworfen, bei 5 % nicht.
        Assert.True(v.Gilt(new() { MindestersparnisProzent = 10 }) && v.Gilt(new() { MindestersparnisProzent = 15 }) && v.Gilt(new() { MindestersparnisProzent = 8 }));
        Assert.False(v.Gilt(new() { MindestersparnisProzent = 5 }));
        Assert.False(v.Gilt(new() { Stufe = "Sparsam", MindestersparnisProzent = 10 }));
        Assert.Equal("Schon einmal versucht: spart nur 7 % (verlangt 10 %). Jetzt reichen 5 %, deshalb wieder Kandidat.", v.Wiedertext(new() { MindestersparnisProzent = 5 }));
        Assert.Equal("Schon einmal versucht: spart nur 7 % (verlangt 10 %). Jetzt gilt Stufe Sparsam, deshalb wieder Kandidat.", v.Wiedertext(new() { Stufe = "Sparsam" }));
        // Vorzeitig abgebrochen: Das Ergebnis ist unbekannt, es zählt die verlangte Ersparnis von damals.
        Assert.True(abgebrochen.Gilt(new() { MindestersparnisProzent = 10 }));
        Assert.False(abgebrochen.Gilt(new() { MindestersparnisProzent = 8 }));
        Assert.EndsWith("Ob es diesmal reicht, zeigt erst der Lauf.", abgebrochen.Wiedertext(new() { MindestersparnisProzent = 8 }));
        // Ein Ergebnis, das größer wäre als das Original, lohnt auch bei 0 % nicht.
        Assert.True((v with { Ergebnisgroesse = 51_000_000_000 }).Gilt(new() { MindestersparnisProzent = 0 }));

        // Mit einer sparsameren Stufe versucht, gilt der Vermerk auch für alle hochwertigeren: Dort würde die Datei noch größer.
        var sparsam = v with { Stufe = "Sparsam" };
        Assert.All(["Transparent", "Konservativ", "Sparsam"], s => Assert.True(sparsam.Gilt(new() { Stufe = s }), s));
        Assert.False(sparsam.Gilt(new() { Stufe = "Aggressiv" }));
        Assert.EndsWith("Jetzt gilt Stufe Aggressiv, deshalb wieder Kandidat.", sparsam.Wiedertext(new() { Stufe = "Aggressiv" }));
        Assert.EndsWith("Jetzt reichen 5 %, deshalb wieder Kandidat.", sparsam.Wiedertext(new() { Stufe = "Transparent", MindestersparnisProzent = 5 }));
        // Eine Stufe, die es nicht mehr gibt, sagt nichts.
        Assert.False((v with { Stufe = "Extrem" }).Gilt(new()));

        string Wert(string name) => tags.Single(t => t.Key == name).Value;
    }

    [Fact]
    public void VermerkGiltNichtAlsKonvertierung()
    {
        var tags = CvMarkierung.Pruefvermerk(Datei(Dv8), "RECHNER-1", Zeit);
        Assert.Equal("Dolby Vision profile 8, not converted", tags.Single(t => t.Key == "CV_GEPRUEFT_ERGEBNIS").Value);
        var d = Datei(Dv8, tags: tags) with { Groesse = 50_000_000_400 };
        Assert.False(d.IstKonvertiert);
        Assert.True(d.IstGeprueft);
        Assert.Equal(50_000_000_000, d.Vergleichsgroesse);
        // Ein zweiter Vermerk behält die ursprüngliche Größe.
        Assert.Equal("50000000000", CvMarkierung.Pruefvermerk(d, "R", Zeit).Single(t => t.Key == "CV_GEPRUEFT_GROESSE").Value);
    }

    [Fact]
    public void AktionFuehrtVomVermerkenZumUeberspringen()
    {
        var g = new GemeinsameEinstellungen();
        var tags = CvMarkierung.Pruefvermerk(Datei(Dv8), "R", Zeit);
        Assert.Equal(SyncAktion.Konvertieren, Aktion(Datei(Hdr10), Datei(Hdr10, Seite.D2)).Aktion);
        Assert.Equal(SyncAktion.Vermerken, Aktion(Datei(Dv8), Datei(Dv8, Seite.D2) with { Info = null }).Aktion);
        Assert.Equal(SyncAktion.Vermerken, Aktion(Datei(Dv8, tags: tags), Datei(Dv8, Seite.D2)).Aktion);
        Assert.Equal(SyncAktion.Auslassen, Aktion(Datei(Dv8, tags: tags), Datei(Dv8, Seite.D2, tags: tags)).Aktion);
        Assert.Equal(SyncAktion.Auslassen, Aktion(Datei(Dv8, tags: tags), Datei(Dv8, Seite.D2) with { Info = null }).Aktion);
        // MP4 nimmt keine MKV-Tags auf.
        Assert.Equal(SyncAktion.Auslassen, Aktion(Datei(Dv8, name: "Film.mp4"), Datei(Dv8, Seite.D2, "Film.mp4")).Aktion);
        // Der falsche Ordner auf D2 wird trotzdem berichtigt.
        Assert.Equal(new(SyncAktion.AufD2Verschieben), Aktion(Datei(Dv8, tags: tags), Datei(Dv8, Seite.D2, ordner: "Neu", tags: tags)));
        Assert.True(Aktion(Datei(Dv8), Datei(Dv8, Seite.D2, ordner: "Neu")) is { Aktion: SyncAktion.Vermerken, MitVerschieben: true });
        g.DynamischesHdr = DynamischesHdr.UeberCpu;
        Assert.Equal(SyncAktion.Konvertieren, Aktion(Datei(Dv8, tags: tags), Datei(Dv8, Seite.D2, tags: tags)).Aktion);

        AktionsPlan Aktion(Videodatei a, Videodatei b) =>
            Aktionsregeln.Bestimme(new() { Einordnung = Einordnung.Identisch, D1 = a, D2 = b }, g);
    }

    [FactMitWerkzeugen]
    public async Task TagsWerdenInEchteDateiGeschrieben()
    {
        var ordner = Directory.CreateTempSubdirectory("videoabgleich_test_");
        try
        {
            var d1 = Path.Combine(ordner.FullName, "Größe & mehr.mkv");
            var d2 = Path.Combine(ordner.FullName, "Kopie.mkv");
            var ffmpeg = Path.Combine(Path.GetDirectoryName(Werkzeug.FFprobe.Suche())!, "ffmpeg.exe");
            var r = await Prozess.StarteAsync(ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=320x240:d=1", "-f", "lavfi", "-i", "sine=d=1",
                "-c:v", "libx264", "-c:a", "ac3", "-metadata", "title=Schöner Titel", "-metadata", "DATE=2020",
                "-metadata:s:a:0", "title=Überton", "-metadata:s:a:0", "language=ger", d1]);
            Assert.True(r.Exitcode == 0, r.Fehler);
            File.Copy(d1, d2);
            var vorher = await InhaltAsync(d1);
            var quelle = Datei(Dv8) with { Groesse = new FileInfo(d1).Length };
            var schreiber = CvSchreiber.Suche()!;

            // 1. Vermerk auf beiden Seiten: Die Dateien bleiben gleich, der Inhalt ist unverändert.
            var vermerk = CvMarkierung.Pruefvermerk(quelle, "RECHNER-1", Zeit);
            Assert.Null(await schreiber.SchreibeAsync(d1, vermerk));
            Assert.Null(await schreiber.SchreibeAsync(d2, vermerk));
            Assert.Equal(await File.ReadAllBytesAsync(d1), await File.ReadAllBytesAsync(d2));
            Assert.Equal(vorher, await InhaltAsync(d1));
            var tags = await TagsAsync(d1);
            Assert.Equal("Dolby Vision profile 8, not converted", tags["CV_GEPRUEFT_ERGEBNIS"]);
            Assert.Equal("Schöner Titel", tags["title"]);
            Assert.Equal("2020", tags["DATE"]);
            Assert.False(tags.ContainsKey("CV_VERSION"));

            // 2. Spätere Konvertierung: Deren Tags ersetzen den Vermerk, Fremdes bleibt.
            var plan = Plan(new());
            var konvertiert = CvMarkierung.Tags(quelle with { Name = "Größe & <mehr>.mkv" }, plan.Waehle(Dv8, Recheneinheit.Cpu),
                Recheneinheit.Cpu, "Transparent", "HandBrake 1.11.2", "RECHNER-1", Zeit);
            Assert.Null(await schreiber.SchreibeAsync(d1, konvertiert));
            tags = await TagsAsync(d1);
            Assert.All(konvertiert, t => Assert.Equal(t.Value, tags[t.Key]));
            Assert.DoesNotContain(tags.Keys, k => k.StartsWith("CV_GEPRUEFT", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Schöner Titel", tags["title"]);
            Assert.Equal(vorher, await InhaltAsync(d1));

            // 3. Keine MKV-Datei: Fehlertext, Datei bleibt unangetastet.
            var falsch = Path.Combine(ordner.FullName, "falsch.mkv");
            await File.WriteAllTextAsync(falsch, "kein Video");
            Assert.NotNull(await schreiber.SchreibeAsync(falsch, vermerk));
            Assert.Equal("kein Video", await File.ReadAllTextAsync(falsch));

            // Prüfsumme aller Spuren samt Zeitstempeln, dazu Spurnamen
            async Task<string> InhaltAsync(string datei)
            {
                var a = await Prozess.StarteAsync(ffmpeg, ["-v", "error", "-i", datei, "-map", "0", "-c", "copy", "-f", "framemd5", "-"]);
                var b = await Prozess.StarteAsync(Werkzeug.FFprobe.Suche()!, ["-v", "error", "-show_entries", "stream_tags=title,language", "-of", "compact", datei]);
                Assert.True(a.Ausgabe.Length > 500 && b.Ausgabe.Contains("Überton"), a.Fehler + b.Ausgabe);
                return a.Ausgabe + b.Ausgabe;
            }
        }
        finally
        {
            ordner.Delete(recursive: true);
        }
    }

    private static async Task<Dictionary<string, string>> TagsAsync(string datei)
    {
        var r = await Prozess.StarteAsync(Werkzeug.FFprobe.Suche()!, ["-v", "error", "-print_format", "json", "-show_format", datei]);
        return new(JsonDocument.Parse(r.Ausgabe).RootElement.GetProperty("format").GetProperty("tags").EnumerateObject()
            .Select(t => KeyValuePair.Create(t.Name, t.Value.GetString()!)), StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Wird als übersprungen gemeldet, wenn FFmpeg oder MKVToolNix fehlt.</summary>
public sealed class FactMitWerkzeugenAttribute : FactAttribute
{
    public FactMitWerkzeugenAttribute()
    {
        if (Werkzeug.FFprobe.Suche() is null) Skip = "FFmpeg fehlt";
        else if (CvSchreiber.Suche() is null) Skip = "MKVToolNix fehlt";
    }
}

public sealed class TheoryMitWerkzeugenAttribute : TheoryAttribute
{
    public TheoryMitWerkzeugenAttribute() => Skip = new FactMitWerkzeugenAttribute().Skip;
}
