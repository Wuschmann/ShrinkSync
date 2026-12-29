using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Tests;

public class BildvergleichTests
{
    /// <summary>Jedes Bild trägt seine Nummer als Helligkeit. So fällt ein Versatz um ein einziges Bild auf.</summary>
    [FactMitWerkzeugen]
    public async Task BeideSeitenZeigenDasselbeBild()
    {
        using var t = new Testbibliothek();
        var alt = Path.Combine(t.Pfade.D1, "a.mp4");
        var r = await Prozess.StarteAsync(Testbibliothek.FFmpeg, ["-v", "error", "-f", "lavfi", "-i", "color=c=black:s=320x180:r=24000/1001,format=gray,geq=lum='mod(N\\,20)*11+20',format=yuv420p",
            "-t", "20", "-c:v", "libx264", "-crf", "8", "-preset", "ultrafast", alt]);
        Assert.True(r.Exitcode == 0, r.Fehler);
        var neu = await t.KonvertierteAsync(alt, Seite.D1, "b.mkv", crf: 8);
        var paar = await Vergleichspaar.OeffneAsync(Testbibliothek.FFmpeg, t.Leser, alt, neu);
        Assert.Equal((320, 180), paar.Groesse(1080));
        Assert.Equal((176, 100), paar.Groesse(100) is var g ? (g.Breite / 16 * 16, g.Hoehe) : default);

        foreach (var ab in new[] { 0, 3.3, 11.71, 19.9 })
        {
            using var strom = await paar.SpieleAsync(ab, 1080);
            var bild = new byte[strom.Bildgroesse];
            var bilder = 0;
            while (bilder < 30 && await strom.LiesBildAsync(bild, default))
            {
                var mitte = strom.Zeilenlaenge * 90;
                int l = bild[mitte + 160 * 4], x = bild[mitte + (320 + 160) * 4];
                Assert.True(Math.Abs(l - x) <= 4, $"ab {ab} s, Bild {bilder}: {l} und {x}");
                bilder++;
            }
            Assert.True(bilder > 0, $"kein Bild ab {ab} s");
        }
        // Ein Bild weiterschalten zeigt auch wirklich das nächste.
        Assert.Equal(11, Math.Abs(await HelligkeitAsync(5) - await HelligkeitAsync(5 + 1 / paar.Fps)), 3.0);

        async Task<double> HelligkeitAsync(double sek)
        {
            using var s = await paar.SpieleAsync(sek, 1080, einzelbild: true);
            var bild = new byte[s.Bildgroesse];
            Assert.True(await s.LiesBildAsync(bild, default));
            return bild[s.Zeilenlaenge * 90 + 160 * 4];
        }
    }

    /// <summary>HandBrake lässt das Bild je nach Tonspur ein paar Millisekunden später beginnen und glättet eine schwankende
    /// Bildrate. Verglichen wurden dadurch Nachbarbilder, und ein gutes Ergebnis bekam VMAF 18.</summary>
    [TheoryMitWerkzeugen]
    [InlineData("versetzt", "a.mkv")]
    [InlineData("schwankend", "a.mp4")]
    [InlineData("ts", "a.ts")]
    public async Task VersatzVerfaelschtDenVergleichNicht(string fall, string name)
    {
        using var t = new Testbibliothek();
        string alt = Path.Combine(t.Pfade.D1, name), neu = Path.Combine(t.Pfade.D1, "neu.mkv");
        // Jedes dritte bis siebte Bild fehlt, wie bei einem Handy im Dunkeln.
        var vfr = fall == "schwankend" ? ",select='mod(n\\,7)*mod(n\\,3)'" : "";
        await FfmpegAsync("-f", "lavfi", "-i", $"testsrc2=s=640x360:r=24000/1001{vfr}", "-f", "lavfi", "-i", "sine=r=44100", "-t", "16", "-fps_mode", "vfr",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "12", "-pix_fmt", "yuv420p", "-g", "24", "-c:a", "aac", alt);
        // Das Bild beginnt mehr als ein halbes Bild später als der Ton.
        var spaeter = fall == "schwankend" ? $"setpts=N/{(await t.Leser.LiesAsync(alt)).Video!.Fps.ToString(System.Globalization.CultureInfo.InvariantCulture)}/TB+0.023/TB" : "setpts=PTS+0.023/TB";
        await FfmpegAsync("-i", alt, "-vf", spaeter, "-fps_mode", "passthrough", "-c:v", "libx265", "-preset", "ultrafast", "-crf", "16", "-x265-params", "log-level=error", "-pix_fmt", "yuv420p10le", "-c:a", "copy", neu);

        var paar = await Vergleichspaar.OeffneAsync(Testbibliothek.FFmpeg, t.Leser, alt, neu);
        Assert.Equal(fall == "schwankend", Math.Abs(paar.InfoLinks.Video!.Fps / paar.InfoLinks.Video.FpsNominell - 1) > 0.01);
        var punkte = await paar.MissAsync(_ => { }, default);
        Assert.True(punkte is { Count: 5 } && punkte.All(p => p.Vmaf > 90), string.Join(" ", punkte ?? []));
        Assert.Equal(Bildguete.SehrGut, Bildqualitaet.Aus(punkte!).Guete);

        foreach (var ab in new[] { 1.2, 6.4, 13.1 })
        {
            using var strom = await paar.SpieleAsync(ab, 360);
            List<byte[]> bilder = [];
            for (var i = 0; i < 9; i++)
            {
                var b = new byte[strom.Bildgroesse];
                Assert.True(await strom.LiesBildAsync(b, default));
                bilder.Add(b);
            }
            for (var i = 1; i < 8; i++)
            {
                var (gleich, davor, danach) = (Abstand(i, i), Abstand(i, i - 1), Abstand(i, i + 1));
                Assert.True(gleich < davor / 3 && gleich < danach / 3, $"ab {ab} s, Bild {i}: {gleich:0.0}, Nachbarn {davor:0.0} und {danach:0.0}");
            }

            double Abstand(int links, int rechts)
            {
                double summe = 0;
                for (var y = 0; y < strom.Hoehe; y++)
                    for (var x = 1; x < strom.Breite * 4; x += 4)
                        summe += Math.Pow(bilder[links][y * strom.Zeilenlaenge + x] - bilder[rechts][y * strom.Zeilenlaenge + strom.Breite * 4 + x], 2);
                return summe / strom.Hoehe / strom.Breite;
            }
        }

        static async Task FfmpegAsync(params string[] a)
        {
            var r = await Prozess.StarteAsync(Testbibliothek.FFmpeg, ["-v", "error", "-y", .. a]);
            Assert.True(r.Exitcode == 0, r.Fehler);
        }
    }

    /// <summary>Aufbau mancher Kameras und Drohnen: zwei Vorschaubilder, erst danach der Film. Verglichen werden muss der Film,
    /// sonst gilt die Qualität als nicht messbar und der Bildvergleich bleibt leer.</summary>
    [FactMitWerkzeugen]
    public async Task VorschaubildVorDemFilmStoertNicht()
    {
        using var t = new Testbibliothek();
        string Datei(string name) => Path.Combine(t.Pfade.D1, name);
        var film = await t.VideoAsync(Seite.D1, "film.mp4", 1, sek: 8, groesse: "640x360");
        async Task FfmpegAsync(params string[] a)
        {
            var r = await Prozess.StarteAsync(Testbibliothek.FFmpeg, ["-v", "error", "-y", .. a]);
            Assert.True(r.Exitcode == 0, r.Fehler);
        }
        await FfmpegAsync("-i", film, "-frames:v", "1", Datei("bild.jpg"));
        await FfmpegAsync("-i", film, "-i", Datei("bild.jpg"), "-i", Datei("bild.jpg"), "-map", "0:v", "-map", "1:v", "-map", "2:v", "-c", "copy",
            "-disposition:v:1", "attached_pic", "-disposition:v:2", "attached_pic", Datei("hinten.mp4"));
        File.WriteAllBytes(Datei("drohne.mp4"), VorschauNachVorn(File.ReadAllBytes(Datei("hinten.mp4"))));
        var spuren = await Prozess.StarteAsync(Werkzeug.FFprobe.Suche()!, ["-v", "error", "-show_entries", "stream=codec_name", "-of", "csv=p=0", Datei("drohne.mp4")]);
        Assert.Equal(["mjpeg", "mjpeg", "h264"], spuren.Ausgabe.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(3));
        await FfmpegAsync("-i", film, "-map", "0:v", "-c:v", "libx265", "-preset", "ultrafast", "-crf", "16", "-x265-params", "log-level=error", "-pix_fmt", "yuv420p10le", Datei("neu.mkv"));

        var paar = await Vergleichspaar.OeffneAsync(Testbibliothek.FFmpeg, t.Leser, Datei("drohne.mp4"), Datei("neu.mkv"));
        Assert.Equal("h264", paar.InfoLinks.Video!.Codec);
        var punkte = await paar.MissAsync(_ => { }, default);
        Assert.True(punkte is { Count: 5 } && punkte.All(p => p.Vmaf > 90), string.Join(" ", punkte ?? []));
        using var strom = await paar.SpieleAsync(4, 360, einzelbild: true);
        Assert.True(await strom.LiesBildAsync(new byte[strom.Bildgroesse], default));

        // In MP4 stehen die Vorschaubilder in "udta". Liest ffmpeg es vor den Spuren, bekommen sie die ersten Nummern.
        static byte[] VorschauNachVorn(byte[] datei) => [.. Teile(datei).SelectMany(x => x.Art != "moov" ? x.Bytes :
            [.. x.Bytes[..8], .. Teile(x.Bytes[8..]).OrderBy(k => k.Art switch { "mvhd" => 0, "udta" => 1, _ => 2 }).SelectMany(k => k.Bytes)])];
        static List<(string Art, byte[] Bytes)> Teile(byte[] d)
        {
            var liste = new List<(string, byte[])>();
            for (var i = 0; i + 8 <= d.Length;)
            {
                var laenge = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(i));
                liste.Add((System.Text.Encoding.ASCII.GetString(d, i + 4, 4), d[i..(i + laenge)]));
                i += laenge;
            }
            return liste;
        }
    }

    /// <summary>Nur was falsch gelesen worden sein kann, wird neu gelesen. Sonst dauerte der nächste Abgleich wieder lange.</summary>
    [Fact]
    public void AelterePostenGeltenWeiterAusserHdrOhneMkv()
    {
        var datei = Path.GetTempFileName();
        try
        {
            var alt = new InfoSpeicher(datei);
            MedienInfo sdr = new() { DauerSek = 1, Video = new() { Codec = "h264", Transfer = "bt709" } }, hdr = new() { DauerSek = 1, Video = new() { Codec = "hevc", Transfer = "smpte2084" } };
            foreach (var (name, info) in new[] { ("sdr.mp4", sdr), ("hdr.mp4", hdr), ("hdr.mkv", hdr) }) alt.Merke(name, 1, default, info);
            alt.Speichere();
            var text = File.ReadAllText(datei);
            Assert.Contains("\"Version\": 3", text);
            File.WriteAllText(datei, text.Replace("\"Version\": 3", "\"Version\": 2"));
            var neu = new InfoSpeicher(datei);
            Assert.Equal([true, false, true], new[] { "sdr.mp4", "hdr.mp4", "hdr.mkv" }.Select(n => neu.Suche(n, 1, default) is not null));
        }
        finally { File.Delete(datei); }
    }

    [Theory]
    [InlineData(95, 90, Bildguete.SehrGut)]
    [InlineData(95, 69, Bildguete.Ansehen)]
    [InlineData(92.9, 80, Bildguete.Gut)]
    [InlineData(84.9, 80, Bildguete.Ansehen)]
    public void Bewertung(double mittel, double tief, Bildguete soll) => Assert.Equal(soll, new Bildqualitaet(mittel, tief).Guete);

    /// <summary>Ältere HD-Dateien nennen keinen Farbraum, HandBrake trägt BT.709 ein. ffmpeg rechnet dann beim Vergleichen
    /// eine Seite um: Das Bild sah verfärbt aus, und gute Ergebnisse bekamen VMAF 63.</summary>
    [FactMitWerkzeugen]
    public async Task FehlendeFarbangabeVerfaelschtDenVergleichNicht()
    {
        using var t = new Testbibliothek();
        var ohne = await t.VideoAsync(Seite.D1, "ohne.mkv", 1, groesse: "1280x720");
        var mit = Path.Combine(t.Pfade.D1, "mit.mkv");
        var r = await Prozess.StarteAsync(Testbibliothek.FFmpeg, ["-v", "error", "-i", ohne, "-c", "copy",
            "-bsf:v", "h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1", mit]);
        Assert.True(r.Exitcode == 0, r.Fehler);
        foreach (var (links, rechts) in new[] { (ohne, mit), (mit, ohne) })
        {
            var paar = await Vergleichspaar.OeffneAsync(Testbibliothek.FFmpeg, t.Leser, links, rechts);
            Assert.NotEqual(paar.InfoLinks.Video!.Matrix, paar.InfoRechts.Video!.Matrix);
            Assert.All((await paar.MissAsync(_ => { }, default))!, m => Assert.True(m.Vmaf > 97, $"VMAF {m.Vmaf}"));
            using var strom = await paar.SpieleAsync(1, 1080, einzelbild: true);
            var bild = new byte[strom.Bildgroesse];
            Assert.True(await strom.LiesBildAsync(bild, default));
            for (var y = 10; y < strom.Hoehe; y += 50)
                Assert.Equal(bild.AsSpan(y * strom.Zeilenlaenge, strom.Breite * 4), bild.AsSpan(y * strom.Zeilenlaenge + strom.Breite * 4, strom.Breite * 4));
        }
    }

    [FactMitWerkzeugen]
    public async Task HdrStellenUndMessung()
    {
        using var t = new Testbibliothek();
        var sdr = await t.VideoAsync(Seite.D1, "sdr.mkv", 1, sek: 12);
        var schlecht = await t.KonvertierteAsync(sdr, Seite.D1, "schlecht.mkv", crf: 48);
        var gut = await t.KonvertierteAsync(sdr, Seite.D1, "gut.mkv", crf: 12);
        var werte = new List<double>();
        foreach (var d in new[] { gut, schlecht })
            werte.Add((await (await Vergleichspaar.OeffneAsync(Testbibliothek.FFmpeg, t.Leser, sdr, d)).MissAsync(_ => { }, default))!.Average(m => m.Vmaf));
        Assert.True(werte[0] > 95 && werte[1] < 70, string.Join(" ", werte));
        Assert.NotEmpty(await (await Vergleichspaar.OeffneAsync(Testbibliothek.FFmpeg, t.Leser, sdr, gut)).StellenAsync(default));

        var hdr = Path.Combine(t.Pfade.D1, "hdr.mkv");
        var r = await Prozess.StarteAsync(Testbibliothek.FFmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=320x180:r=24", "-t", "2",
            "-vf", "format=yuv420p10le,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc:range=tv", "-c:v", "libx265", "-preset", "ultrafast",
            "-x265-params", "log-level=error:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc", hdr]);
        Assert.True(r.Exitcode == 0, r.Fehler);
        var paar = await Vergleichspaar.OeffneAsync(Testbibliothek.FFmpeg, t.Leser, hdr, hdr);
        using var strom = await paar.SpieleAsync(1, 1080);
        var bild = new byte[strom.Bildgroesse];
        Assert.True(await strom.LiesBildAsync(bild, default));
        Assert.Contains(bild, b => b is > 100 and < 255);
        // VMAF ist nicht für HDR gemacht.
        Assert.Null(await paar.MissAsync(_ => { }, default));

        File.WriteAllText(Path.Combine(t.Pfade.D1, "x.mkv"), "kein Video");
        await Assert.ThrowsAsync<IOException>(() => Vergleichspaar.OeffneAsync(Testbibliothek.FFmpeg, t.Leser, sdr, Path.Combine(t.Pfade.D1, "x.mkv")));
    }
}
