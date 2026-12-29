using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Tests;

public class UntertitelTests
{
    /// <summary>Spuren als "Sprache", dahinter f = forced, d = default, danach nach einem Doppelpunkt der Titel.</summary>
    [Theory]
    [InlineData("ger eng", "ger", "", false, "Englisch")]
    [InlineData("ger eng", "", "ger", false, "Englisch")]
    [InlineData("ger eng", "", "", false, "Deutsch, Englisch")]
    [InlineData("ger eng", "", "ger eng", false, "")]
    [InlineData("ger eng fra", "", "ger eng", false, "Französisch")]
    [InlineData("deu eng", "ger eng", "", false, "")]
    [InlineData("eng eng", "ger", "", false, "Englisch")]
    // Erzwungene übersetzen nur einzelne Stellen.
    [InlineData("eng", "eng/f", "", false, "Englisch")]
    [InlineData("eng", "eng/d:English_forced", "", false, "Englisch")]
    [InlineData("eng", "eng/f eng", "", false, "")]
    // In älteren Ergebnissen ist jede Default-Spur als "forced" markiert.
    [InlineData("eng", "eng/fd", "", true, "")]
    [InlineData("eng", "eng/f", "", true, "Englisch")]
    [InlineData("eng", "eng/fd:forced", "", true, "Englisch")]
    // Kommentare brauchen keinen und ersetzen keinen.
    [InlineData("ger eng:Director's_Commentary", "ger", "", false, "")]
    [InlineData("eng", "eng:Kommentar", "", false, "Englisch")]
    // Ohne Sprachangabe lässt es sich nicht sagen.
    [InlineData("und", "", "", false, "")]
    [InlineData("? zxx", "", "", false, "")]
    [InlineData("eng", "?", "", false, "")]
    public void FehlendeUntertitelJeTonspur(string ton, string untertitel, string ausnahmen, bool konvertiert, string erwartet)
    {
        static IEnumerable<(string Sprache, string Zusatz, string Titel)> Spuren(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x =>
        {
            var (vorn, titel) = x.Split(':') is [var v, var t] ? (v, t) : (x, "");
            var teile = vorn.Split('/');
            return (teile[0] == "?" ? "" : teile[0], teile.ElementAtOrDefault(1) ?? "", titel);
        });
        var info = new MedienInfo
        {
            Audio = [.. Spuren(ton).Select(s => new AudioSpur("ac3", "stereo", s.Sprache, s.Titel, 2))],
            Untertitel = [.. Spuren(untertitel).Select(s => new UntertitelSpur("subrip", s.Sprache, s.Zusatz.Contains('f')) { Titel = s.Titel, Default = s.Zusatz.Contains('d') })],
            CvTags = konvertiert ? new Dictionary<string, string> { ["CV_VERSION"] = "1" } : [],
        };
        var regeln = new GemeinsameEinstellungen { UntertitelAusnahmen = ausnahmen };
        Assert.Equal(erwartet, string.Join(", ", Untertitelpruefung.Fehlende(info, regeln)));
        // Eigene Aufnahmen tragen oft eine Sprache, haben aber nie Untertitel.
        Assert.Empty(Untertitelpruefung.Fehlende(info with { Aufnahme = new Dictionary<string, string> { ["location"] = "+48+011/" } }, regeln));
        Assert.Empty(Untertitelpruefung.Fehlende(null, regeln));
    }

    /// <summary>HandBrake allein setzt "forced" bei der ersten Spur und verliert alles bei den übrigen.</summary>
    [FactMitWerkzeugen]
    public async Task KennzeichenSindNachDemKonvertierenWieImOriginal()
    {
        using var t = KonverterTests.Bibliothek();
        var roh = await t.VideoAsync(Seite.D1, "roh.mkv", 1, sek: 6, groesse: "640x360");
        var srt = Path.Combine(t.Ordner, "u.srt");
        await File.WriteAllTextAsync(srt, "1\n00:00:00,500 --> 00:00:03,000\nHallo\n");
        string[] kennzeichen = ["default", "forced", "hearing_impaired", "comment+original", "default+forced", "0"];
        var ziel = Path.Combine(t.Pfade.D1, "Film.mkv");
        var r = await Prozess.StarteAsync(Testbibliothek.FFmpeg!, ["-v", "error", "-i", roh, .. kennzeichen.SelectMany(_ => new[] { "-i", srt }), "-map", "0", .. kennzeichen.SelectMany((_, i) => new[] { "-map", $"{i + 1}" }),
            "-c", "copy", .. kennzeichen.SelectMany((k, i) => new[] { $"-disposition:s:{i}", k, $"-metadata:s:s:{i}", "language=ger", $"-metadata:s:s:{i}", $"title=Spur {i}" }), ziel]);
        Assert.True(r.Exitcode == 0, r.Fehler);
        File.Delete(roh);
        t.Kopiere(ziel, Seite.D2, "Film.mkv");
        static (bool, bool, string, string)[] Spuren(MedienInfo i) => [.. i.Untertitel.Select(u => (u.Default, u.Forced, u.Zusaetze, u.Titel))];
        var vorher = Spuren(await t.Leser.LiesAsync(ziel));
        Assert.Equal([(true, false, ""), (false, true, ""), (false, false, "hearing_impaired"), (false, false, "comment original"), (true, true, ""), (false, false, "")], vorher.Select(s => (s.Item1, s.Item2, s.Item3)));

        var b = t.Lies();
        var u = new KonverterTests.Umgebung(t, "R1", b);
        var a = Auftrag.Aus((await t.GleicheAbAsync(b)).Single(), t.Einstellungen.Gemeinsam);
        // Wie aus einem älteren Zwischenspeicher: Die übrigen Kennzeichen sind dort unbekannt.
        u.Ablage.StelleEin(a with { Quelle = a.Quelle with { Info = a.Quelle.Info! with { Untertitel = [.. a.Quelle.Info.Untertitel.Select(s => s with { Zusaetze = "" })] } } });
        await KonverterTests.LaufeBisLeerAsync(await u.KonverterAsync(), u.Ablage);

        var erledigt = Assert.Single(u.Ablage.Erledigte());
        Assert.True(erledigt.Ausgang == Ausgang.Ersetzt, $"{erledigt.Ausgang} {erledigt.Hinweis}");
        foreach (var wurzel in new[] { t.Pfade.D1, t.Pfade.D2 })
        {
            var neu = await t.Leser.LiesAsync(Path.Combine(wurzel, "Film.mkv"));
            Assert.NotEqual("", neu.Cv("CV_VERSION"));
            Assert.Equal(vorher, Spuren(neu));
        }
    }
}
