using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Tests;

/// <summary>Vergleicht die Konvertierungsregeln mit den Sollwerten in Referenz\referenz.json. Die Sollwerte schicken
/// Dolby Vision über die GPU, deshalb gilt hier überall UeberGpu. Wo die App bewusst anders entscheidet, steht der Grund dabei. Die Vorgabe der App ist Ueberspringen, siehe PruefvermerkTests.</summary>
public class KonvertierungsregelnTests
{
    private static readonly JsonElement R = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Referenz", "referenz.json"))).RootElement;

    private static readonly Videodatei[] Quellen = [.. R.GetProperty("Quellen").EnumerateArray().Select(Quelle)];

    public KonvertierungsregelnTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

    [Fact]
    public void VorgabenStimmenMitDenSollwertenUeberein()
    {
        var k = R.GetProperty("Konfiguration");
        var g = new GemeinsameEinstellungen();
        Assert.Equal(Text(k, "AudioCopyMask"), g.AudioUnveraendert);
        Assert.Equal(Text(k, "AudioFallback"), g.AudioErsatz);
        // Bewusste Abweichung: Einen Vorfilter mit BitrateMargin gibt es in der App nicht.
        Assert.Equal(Zahl(k, "MinErsparnisProzent"), g.MindestersparnisProzent);
        Assert.Equal(Zahl(k, "ReservePerGpuLane"), g.ReservekerneJeGpuPlatz);
        Assert.Equal(Zahl(k, "UhdWidth"), g.UhdAbBreite);
        Assert.Equal(Zahl(k, "LaufzeitToleranzSek"), g.LaufzeitToleranzSek);
        Assert.Equal(Zahl(k, "LaufzeitToleranzProzent"), g.LaufzeitToleranzProzent);
        Assert.Equal(Namenszusatz.Ungetaggt, Text(k, "ZusatzUngetaggt"));
        Assert.Equal(Namenszusatz.Pruefen, Text(k, "ZusatzPruefen"));
        Assert.Equal(Texte(k, "Extensions"), g.Dateiendungen);
        // Bewusste Abweichung: Die Optionen für NVENC gelten in der App für jede Stufe, in den Sollwerten nur für Transparent.
        Assert.Equal(Texte(k, "EncOpts"), g.EncoderZusatz.Select(z => $"{z.Key}|Transparent={z.Value}"));
        Assert.Equal(k.GetProperty("Stufen").EnumerateArray().Select(s => new Qualitaetsstufe(
                Text(s, "Name"), Ganz(s, "Crf"), Ganz(s, "Nvidia"), Ganz(s, "Amd"), Zahl(s, "Bpp"))),
            g.Qualitaetsstufen);
    }

    [Fact]
    public void QuellenWerdenGleichBewertet()
    {
        var faelle = 0;
        foreach (var (q, d) in R.GetProperty("Quellen").EnumerateArray().Zip(Quellen))
        {
            var v = d.Info!.Video!;
            Assert.Equal(q.GetProperty("IstHdr").GetBoolean(), v.IstHdr);
            Assert.Equal(q.GetProperty("IstUhd").GetBoolean(), Plan().IstUhd(v));
            Assert.Equal(Zahl(q, "Bpp"), Ersparnis.BitsProPixel(d.Info, d.Groesse), 9);
            Assert.Equal(Texte(q, "Spurnamen").Select(Englisch), d.Info.Audio.Select(HandBrakeAufruf.Spurname));
            foreach (var a in q.GetProperty("Auswahl").EnumerateArray())
            {
                // Bewusste Abweichung: Die App kennt keinen Vorfilter, sie entspricht den Sollwerten mit "Keiner".
                if (Text(a, "Filter") != "Keiner") continue;
                var g = new GemeinsameEinstellungen { Stufe = Text(a, "Stufe"), DynamischesHdr = DynamischesHdr.UeberGpu };
                Assert.Equal(a.GetProperty("Grund").GetString(), Plan(g).Ausschlussgrund(d));
                Assert.Equal(Zahl(a, "Schaetzung"), Ersparnis.ErwarteteGroesse(d.Info, d.Groesse, g.AktiveStufe.ErwarteteBpp) ?? 0, 3);
                faelle++;
            }
        }
        Assert.Equal(44, faelle);
    }

    [Fact]
    public void EncoderWerdenGleichGefunden()
    {
        foreach (var e in R.GetProperty("Encoder").EnumerateArray())
        {
            var vorgabe = Text(e, "Encoder") == "x265" ? EncoderVorgabe.X265 : EncoderVorgabe.FuerGrafikkarte(Text(e, "Encoder"));
            var fund = vorgabe.Suche(Text(e, "Hilfe"));
            Assert.Equal(e.GetProperty("Id").GetString(), fund?.Id);
            Assert.Equal(e.GetProperty("ZehnBit").GetBoolean(), fund?.ZehnBit ?? false);
        }
    }

    [Fact]
    public void HandBrakeAufrufeSindIdentisch()
    {
        var aufrufe = 0;
        foreach (var p in R.GetProperty("Plaene").EnumerateArray())
        {
            var (plan, g) = PlanAus(p);
            Assert.Equal(Texte(p, "Passt"), Quellen.Select(d =>
                $"{(plan.Passt(d.Info!.Video!, Recheneinheit.Cpu) ? 1 : 0)}{(plan.Passt(d.Info!.Video!, Recheneinheit.Gpu) ? 1 : 0)}"));
            foreach (var a in p.GetProperty("Aufrufe").EnumerateArray())
            {
                var d = Quellen[Ganz(a, "Quelle")];
                var wahl = plan.Waehle(d.Info!.Video!, Einheit(a));
                var (mit, ohne) = (Texte(a, "Argumente").Select(Englisch).ToArray(), Texte(a, "OhneZusatz").Select(Englisch).ToArray());
                // Bewusste Abweichung: NVENC bekommt die adaptive Quantisierung in jeder Stufe, die Sollwerte nur bei Transparent.
                // Ohne Zusatz in den Sollwerten ist "OhneZusatz" leer, die Argumente sind dann die ohne Zusatz.
                if (wahl.Zusatz.Length > 0 && ohne is [""])
                {
                    Assert.StartsWith("nvenc", wahl.Id);
                    ohne = mit;
                    var nach = Array.IndexOf(ohne, "--encoder-preset") + 2;
                    mit = [.. ohne.Take(nach), "--encopts", wahl.Zusatz, .. ohne.Skip(nach)];
                }
                Assert.Equal(mit, Baue(true));
                if (wahl.Zusatz.Length > 0) Assert.Equal(ohne, Baue(false));
                Assert.Equal(Zahl(a, "Grenze"), Ergebnisregeln.Groessengrenze(d.Groesse, g), 3);
                aufrufe++;

                List<string> Baue(bool mitZusatz) =>
                    HandBrakeAufruf.Argumente(@"C:\ein\" + d.Name, @"C:\aus\x.mkv.part", wahl, d.Info, g, mitZusatz);
            }
        }
        Assert.Equal(756, aufrufe);
    }

    [Fact]
    public void AuftraegeWerdenGleichVerteilt()
    {
        var plaene = R.GetProperty("Plaene").EnumerateArray().ToArray();
        var ergebnisse = new HashSet<int>();
        foreach (var w in R.GetProperty("Wahl").EnumerateArray())
        {
            var (plan, _) = PlanAus(plaene[Ganz(w, "Plan")]);
            var vorrat = w.GetProperty("Vorrat").EnumerateArray().Select(i => Quellen[i.GetInt32()].Info!.Video!).ToArray();
            Assert.Equal(Ganz(w, "Cpu"), plan.Naechster(vorrat, Recheneinheit.Cpu, Ganz(w, "Belegt")));
            Assert.Equal(Ganz(w, "Gpu"), plan.Naechster(vorrat, Recheneinheit.Gpu, Ganz(w, "Belegt")));
            ergebnisse.Add(Ganz(w, "Cpu"));
        }
        Assert.True(ergebnisse.Count >= 3 && ergebnisse.Contains(-1), "Die Referenz deckt zu wenige Fälle ab.");
    }

    [Fact]
    public void TagsUndNamenszusatzSindIdentisch()
    {
        var g = new GemeinsameEinstellungen { Stufe = "Transparent" };
        var plan = Plan(g);
        var endnamen = new HashSet<string>();
        foreach (var a in R.GetProperty("Abschluss").EnumerateArray())
        {
            var d = Quellen[Ganz(a, "Quelle")];
            var tags = CvMarkierung.Tags(d, plan.Waehle(d.Info!.Video!, Einheit(a)), Einheit(a), "Transparent",
                "HandBrake 1.11.2", "RECHNER-1", new DateTime(2026, 12, 20, 10, 30, 0, DateTimeKind.Utc));
            // Bewusste Abweichung: Die App vermerkt dazu ihren Namen und ihre Version.
            Assert.Equal(Texte(a, "Tags").Select(Englisch), tags.Where(t => t.Key != "CV_APP").Select(t => $"{t.Key}={t.Value}"));
            Assert.Equal(CvMarkierung.App, tags.Single(t => t.Key == "CV_APP").Value);

            var zusatz = Ergebnisregeln.Zusatz(
                Ergebnisregeln.LaufzeitWeichtAb(d.Info.DauerSek, Zahl(a, "Dauer"), g), a.GetProperty("Markiert").GetBoolean());
            Assert.Equal(Text(a, "Endname"), $"fertig{zusatz}.mkv");
            endnamen.Add(zusatz);
        }
        Assert.Equal(3, endnamen.Count);
    }

    [Fact]
    public void VorhandeneTagsBleibenErhalten()
    {
        KeyValuePair<string, string>[] tags = [new("CV_VERSION", "1"), new("CV_QUELLE", "Schön & gut <1>.mkv")];
        foreach (var x in R.GetProperty("Xml").EnumerateArray())
        {
            var soll = XDocument.Parse(OhneDoctype(Text(x, "Nachher")));
            var ist = CvMarkierung.Dokument(Text(x, "Vorher"), tags);
            Assert.True(XNode.DeepEquals(soll.Root, ist.Root), $"Soll:\n{soll.Root}\nIst:\n{ist.Root}");
        }
        static string OhneDoctype(string s) => System.Text.RegularExpressions.Regex.Replace(s, "<!DOCTYPE[^>]*>", "");
    }

    // Die folgenden Regeln haben keine Sollwerte in referenz.json.

    /// <summary>Ältere gespeicherte Einstellungen: Vorfilter und Encoder-Zusatz bleiben unbeachtet, der Rest gilt.</summary>
    [Fact]
    public void AlteEinstellungenLassenSichLesen()
    {
        var g = JsonDatei.AusZeile<GemeinsameEinstellungen>(
            """{"Stufe":"Sparsam","Vorfilter":"Codec","BitratenSpielraum":1.5,"EncoderZusatz":{"Nvidia|Transparent":"x=1"},"MindestersparnisProzent":5}""")!;
        Assert.Equal(("Sparsam", 5.0), (g.Stufe, g.MindestersparnisProzent));
        Assert.Equal(["Nvidia"], g.EncoderZusatz.Keys);
        Assert.DoesNotContain("EncoderZusatz", JsonDatei.Zeile(g));
    }

    /// <summary>Bewusste Abweichung: Ohne Vorfilter sind auch schon sparsame und HEVC-Dateien Kandidaten. Was zu wenig spart, verwirft
    /// der Größenwächter und vermerkt es. Konvertiertes wird nie ein zweites Mal kodiert.</summary>
    [Fact]
    public void NurKonvertiertesUndUnlesbaresBleibtAussen()
    {
        var g = new GemeinsameEinstellungen();
        Assert.Null(Plan(g).Ausschlussgrund(Hol("sparsam.mkv")));
        Assert.Equal("bereits konvertiert", Plan(g).Ausschlussgrund(Hol("markiert.mkv")));
        Assert.Equal("bereits konvertiert", Plan(g).Ausschlussgrund(Hol("HD.mkv") with { Name = "HD [pruefen].mkv" }));
        Assert.Equal("keine lesbare Videospur", Plan(g).Ausschlussgrund(Hol("HD.mkv") with { Info = null }));
    }

    [Fact]
    public void HdrOhneZehnBitWirdNichtKonvertiert()
    {
        var g = new GemeinsameEinstellungen { DynamischesHdr = DynamischesHdr.UeberGpu };
        var nurGpu = new Rechenplan(g, new() { CpuPlaetze = 0 }, null, new("nvenc_h265_10bit", true), 16);
        Assert.Null(nurGpu.Ausschlussgrund(Hol("DV8.mkv")));
        Assert.Equal("Dolby Vision Profil 5, kein 10-Bit-CPU-Platz", nurGpu.Ausschlussgrund(Hol("DV5.mkv")));
        var achtBit = new Rechenplan(g, new(), new("x265", false), new("nvenc_h265", false), 16);
        Assert.Equal("HDR, kein 10-Bit-Platz verfügbar", achtBit.Ausschlussgrund(Hol("HDR10.mkv")));
        Assert.Null(achtBit.Ausschlussgrund(Hol("HD.mkv")));
        g.HdrModus = HdrModus.Auslassen;
        Assert.Equal("HDR, laut Einstellung übersprungen", Plan(g).Ausschlussgrund(Hol("HDR10.mkv")));
    }

    [Fact]
    public void ErgebnisWirdRichtigBewertet()
    {
        var g = new GemeinsameEinstellungen();
        EncoderWahl mit = new("e", "p", 1, 0, "x=1"), ohne = mit with { Zusatz = "" };
        Assert.False(Ergebnisregeln.Gelungen(0, 65536));
        Assert.True(Ergebnisregeln.Gelungen(0, 65537));
        Assert.False(Ergebnisregeln.Gelungen(1, 1_000_000));
        Assert.True(Ergebnisregeln.OhneZusatzWiederholen(3, 0, mit, TimeSpan.FromSeconds(119)));
        Assert.False(Ergebnisregeln.OhneZusatzWiederholen(3, 0, mit, TimeSpan.FromSeconds(120)));
        Assert.False(Ergebnisregeln.OhneZusatzWiederholen(3, 0, ohne, TimeSpan.Zero));
        Assert.False(Ergebnisregeln.ZuWenigErsparnis(1000, 900, g));
        Assert.True(Ergebnisregeln.ZuWenigErsparnis(1000, 901, g));
        // Bei 0 % verwirft die App, was größer wird als das Original.
        g.MindestersparnisProzent = 0;
        Assert.False(Ergebnisregeln.ZuWenigErsparnis(1000, 1000, g));
        Assert.True(Ergebnisregeln.ZuWenigErsparnis(1000, 1001, g));
        const double gb = 1024.0 * 1024 * 1024;
        Assert.Equal(160 * gb + 20 * gb, Plan().Zwischenspeicherbedarf((long)(100 * gb), 10 * gb), 0);
    }

    private static Videodatei Hol(string name) => Quellen.Single(q => q.Name == name);

    private static Rechenplan Plan(GemeinsameEinstellungen? g = null) =>
        new(g ?? new(), new(), new("x265_10bit", true), new("nvenc_h265_10bit", true), 16);

    private static (Rechenplan, GemeinsameEinstellungen) PlanAus(JsonElement p)
    {
        var g = new GemeinsameEinstellungen
        {
            Stufe = Text(p, "Stufe"), DynamischesHdr = DynamischesHdr.UeberGpu,
            HdrModus = Text(p, "Hdr") switch { "Skip" => HdrModus.Auslassen, var m => Enum.Parse<HdrModus>(m) },
        };
        var r = new RechnerEinstellungen { CpuPlaetze = Ganz(p, "Cpu"), GpuPlaetze = Ganz(p, "Gpu"), Grafikkarte = Text(p, "Karte") };
        return (new(g, r, Fund(EncoderVorgabe.X265, "CpuZehn"), Fund(EncoderVorgabe.FuerGrafikkarte(r.Grafikkarte), "GpuZehn"), Ganz(p, "Kerne")), g);

        EncoderFund Fund(EncoderVorgabe v, string feld) =>
            p.GetProperty(feld).GetBoolean() ? new(v.Bevorzugt, true) : new(v.Rueckfall, false);
    }

    private static Videodatei Quelle(JsonElement q)
    {
        var rate = Text(q, "Rate").Split('/').Select(double.Parse).ToArray();
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (q.GetProperty("Markiert").GetBoolean()) tags["CV_VERSION"] = "1";
        return new()
        {
            Seite = Seite.D1, Ordner = "", Name = Text(q, "Name"), Groesse = q.GetProperty("Groesse").GetInt64(),
            Info = new()
            {
                DauerSek = Zahl(q, "Dauer"), Bitrate = Zahl(q, "GesamtBitrate"), CvTags = tags,
                Video = new()
                {
                    Codec = Text(q, "Codec"), Breite = Ganz(q, "Breite"), Hoehe = Ganz(q, "Hoehe"), Fps = rate[1] > 0 ? rate[0] / rate[1] : 0,
                    Transfer = Text(q, "Transfer"), DolbyVisionProfil = Ganz(q, "Dv"), HatDolbyVision = Ganz(q, "Dv") > 0, Bitrate = Zahl(q, "VideoBitrate"),
                },
                Audio = [.. q.GetProperty("Audio").EnumerateArray().Select(a =>
                    new AudioSpur(Text(a, "Codec"), Text(a, "Layout"), Text(a, "Sprache"), Text(a, "Titel"), Ganz(a, "Kanaele")))],
            },
        };
    }

    private static Recheneinheit Einheit(JsonElement e) => Text(e, "Einheit") == "CPU" ? Recheneinheit.Cpu : Recheneinheit.Gpu;
    private static string Text(JsonElement e, string n) => e.GetProperty(n).GetString() ?? "";
    private static double Zahl(JsonElement e, string n) => e.GetProperty(n).GetDouble();
    private static int Ganz(JsonElement e, string n) => e.GetProperty(n).GetInt32();
    /// <summary>Bewusste Abweichung: Was in der Datei steht (Spurnamen, CV_HDR), schreibt die App englisch, die Sollwerte sind deutsch.</summary>
    private static string Englisch(string t) => t.Replace(" Kanaele", " channels").Replace("Spur ", "Track ")
        .Replace("HDR10 im Container, HDR10+/Dolby Vision entfallen", "HDR10 in the container, HDR10+/Dolby Vision dropped")
        .Replace("HDR, Metadaten ueber x265 erhalten", "HDR, metadata kept via x265").Replace(", Quelle Dolby Vision Profil ", ", source Dolby Vision profile ");

    private static string[] Texte(JsonElement e, string n) => [.. e.GetProperty(n).EnumerateArray().Select(x => x.GetString() ?? "")];
}
