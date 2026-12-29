using System.Globalization;
using System.Text.RegularExpressions;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Kern.Bildvergleich;

public sealed record Messpunkt(double Sek, double Vmaf);

public enum Bildguete { SehrGut, Gut, Ansehen }

/// <summary>Bewertung der Messung. Die Zahl allein sagt kaum jemandem etwas.</summary>
/// <param name="Mittel">Mittlerer VMAF-Wert aller Stellen, 100 = nicht zu unterscheiden</param>
/// <param name="Tief">Wert der schwächsten Stelle</param>
public sealed record Bildqualitaet(double Mittel, double Tief)
{
    /// <summary>Darunter fällt schon eine einzelne Stelle auf.</summary>
    public const double StelleMindestens = 70;

    public Bildguete Guete => Mittel < 85 || Tief < StelleMindestens ? Bildguete.Ansehen : Mittel < 93 ? Bildguete.Gut : Bildguete.SehrGut;

    public static Bildqualitaet Aus(IReadOnlyList<Messpunkt> punkte) => new(punkte.Average(p => p.Vmaf), punkte.Min(p => p.Vmaf));

    /// <summary>Aus der Markierung in der Datei. null = nicht gemessen, oder eine ältere Messung ohne das Mittel: Sie verglich
    /// oft Nachbarbilder und taugt nicht zur Bewertung.</summary>
    public static Bildqualitaet? Aus(MedienInfo? info) =>
        double.TryParse(info?.Cv("CV_VMAF_MITTEL"), CultureInfo.InvariantCulture, out var mittel) && double.TryParse(info?.Cv("CV_VMAF"), CultureInfo.InvariantCulture, out var tief)
            ? new(mittel, tief) : null;

    /// <summary>CV_VMAF ist seit jeher die schwächste Stelle.</summary>
    internal IEnumerable<KeyValuePair<string, string>> Tags() =>
    [
        new("CV_VMAF", Tief.ToString("0.0", CultureInfo.InvariantCulture)), new("CV_VMAF_MITTEL", Mittel.ToString("0.0", CultureInfo.InvariantCulture)),
    ];
}

/// <summary>Misst die Bildqualität gegen das Original und sucht Stellen, an denen sich das Hinsehen lohnt.</summary>
public static partial class Bildmessung
{
    /// <summary>VMAF an gleichmäßig verteilten Stellen. 100 = nicht zu unterscheiden. Für HDR ist das Modell nicht gemacht,
    /// dort liefert die Methode null. Ebenso, wenn sich an keiner Stelle dieselben Bilder finden.</summary>
    public static async Task<IReadOnlyList<Messpunkt>?> VmafAsync(string ffmpeg, string original, string neu, MedienInfo info, MedienInfo infoNeu,
        Action<double>? prozent = null, CancellationToken abbruch = default, int stellen = 5, double sek = 3)
    {
        if (info.Video is not { IstHdr: false, Fps: > 0 } v || infoNeu.Video is not { } n || info.DauerSek <= 0) return null;
        var punkte = new List<Messpunkt>();
        for (var i = 0; i < stellen; i++)
        {
            prozent?.Invoke(100.0 * i / stellen);
            var start = Math.Max(0, info.DauerSek * (i + 1) / (stellen + 1) - sek / 2);
            if (await Bildzuordnung.FindeAsync(ffmpeg, original, neu, v, n, start, abbruch) is not { } paar) continue;
            // Ab dem gemeinsamen Bild zählen beide Seiten ihre Bilder durch. Zeitstempel spielen dann keine Rolle mehr, auch
            // nicht bei schwankender Bildrate. Beide auf dieselbe Größe und Bittiefe bringen, sonst verweigert libvmaf den Vergleich.
            string Seite(int nr, int abBild, VideoSpur eine, VideoSpur andere) =>
                $"[{nr}:{Medien.MedienLeser.Filmspur}]trim=start_frame={abBild}:end_frame={abBild + Math.Max(1, (int)(sek * v.Fps))},{Farbangaben(eine, andere)}scale={v.Breite}:{v.Hoehe}:flags=bicubic,format=yuv420p10le,settb=1/1000,setpts=N";
            var r = await Prozess.StarteAsync(ffmpeg, ["-hide_banner", "-nostdin", "-nostats", "-ss", Zahl(paar.SprungNeu), "-i", neu, "-ss", Zahl(start), "-i", original,
                "-filter_complex", $"{Seite(0, paar.BildNeu, n, v)}[a];{Seite(1, 0, v, n)}[b];[a][b]libvmaf=n_threads={Math.Clamp(Environment.ProcessorCount / 2, 1, 16)}:shortest=1",
                "-an", "-sn", "-f", "null", "-"], abbruch);
            if (Wert().Match(r.Fehler) is not { Success: true } m) continue;
            var wert = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            // Fehlt unterwegs in einer Datei ein Bild, stimmt das Abzählen nicht mehr. Dann sagt der Wert nichts aus.
            if (wert < Bildqualitaet.StelleMindestens && await Bildzuordnung.FindeAsync(ffmpeg, original, neu, v, n, paar.Original + sek, abbruch) is var ende
                && (ende is null || Math.Abs(ende.Versatz - paar.Versatz) > 0.6 / v.Fps)) continue;
            punkte.Add(new(paar.Original, wert));
        }
        return punkte.Count == 0 ? null : punkte;
    }

    /// <summary>Schlägt dunkle und bewegte Stellen vor: Dort zeigen sich Streifen und Klötzchen zuerst.</summary>
    public static async Task<IReadOnlyList<(double Sek, string Grund)>> StellenAsync(string ffmpeg, string datei, MedienInfo info, CancellationToken abbruch = default)
    {
        const int proben = 24;
        if (info.DauerSek <= 4 || info.Video is not { Fps: > 0 } v) return [];
        var werte = new (double Sek, double Hell, double Bewegung)[proben];
        await Parallel.ForAsync(0, proben, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = abbruch }, async (i, ct) =>
        {
            // Vor- und Abspann auslassen
            var sek = ZwischenBildern(info.DauerSek * (0.05 + 0.88 * i / (proben - 1)), v.Fps);
            var r = await Prozess.StarteAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-ss", Zahl(sek), "-i", datei, "-frames:v", "3",
                "-vf", "scale=320:-2,format=yuv420p,signalstats,metadata=print:file=-", "-an", "-sn", "-f", "null", "-"], ct);
            double Letzter(string name) => Regex.Matches(r.Ausgabe, $@"signalstats\.{name}=([\d.]+)") is { Count: > 0 } m
                ? double.Parse(m[^1].Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            werte[i] = (sek, Letzter("YAVG"), Letzter("YDIF"));
        });
        // Fast schwarze Bilder (Y um 16) zeigen nichts.
        var dunkel = werte.Where(w => w.Hell is > 20 and < 70).OrderBy(w => w.Hell).Take(3).Select(w => (w.Sek, "dunkel"));
        var bewegt = werte.Where(w => w.Hell > 20).OrderByDescending(w => w.Bewegung).Take(3).Select(w => (w.Sek, "viel Bewegung"));
        return [.. dunkel.Concat(bewegt).DistinctBy(w => w.Sek).OrderBy(w => w.Sek)];
    }

    /// <summary>Ein Zeitpunkt genau zwischen zwei Bildern. Auf dem Bild selbst entscheidet sonst die Rundung der
    /// Zeitstempel, und eine der beiden Dateien liefe um ein Bild versetzt.</summary>
    /// <param name="phase">Um so viel liegen die Bilder neben den Vielfachen der Bilddauer.</param>
    public static double ZwischenBildern(double sek, double fps, double phase = 0) => (Math.Max(1, Math.Round((sek - phase) * fps)) - 0.5) / fps + phase;

    /// <summary>Filter, der beide Dateien auf dieselben Zeitpunkte legt. MKV rundet auf Millisekunden, MP4 nicht. Ohne
    /// das gemeinsame Raster stünde jedes dritte Bild neben seinem Nachbarn. Der Sprung landet ein halbes Bild vor dem
    /// ersten Bild. Kommt das erste später, steht es so lange, statt dass eine Seite vorläuft.</summary>
    internal static string Bildraster(double fps) => $"setpts=PTS-{Zahl(0.5 / fps)}/TB,fps={Zahl(fps)}:start_time=0:round=near";

    /// <summary>Filter, der fehlende Farbangaben ergänzt. Ohne sie rechnet ffmpeg eine ungekennzeichnete Datei um, sobald die
    /// andere gekennzeichnet ist. HandBrake übernimmt die Bildpunkte aber unverändert und trägt nur ein, was es annimmt.</summary>
    internal static string Farbangaben(VideoSpur v, VideoSpur andere)
    {
        var ueblich = v.Hoehe >= 720 || v.Breite >= 1280 ? "bt709" : "smpte170m";
        List<string> neu = [];
        foreach (var (name, eigene, fremde) in new[] { ("color_primaries", v.Farbraum, andere.Farbraum), ("color_trc", v.Transfer, andere.Transfer), ("colorspace", v.Matrix, andere.Matrix) })
            if (!Bekannt(eigene)) neu.Add($"{name}={(Bekannt(fremde) ? fremde : ueblich)}");
        return neu.Count == 0 ? "" : $"setparams={string.Join(':', neu)},";

        static bool Bekannt(string t) => t is not ("" or "unknown" or "reserved" or "unspecified");
    }

    internal static string Zahl(double d) => d.ToString("0.######", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"VMAF score: ([\d.]+)")] private static partial Regex Wert();
}
