using System.Globalization;
using System.Text.RegularExpressions;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Kern.Bildvergleich;

/// <summary>Dasselbe Bild in beiden Dateien.</summary>
/// <param name="Original">Zeitpunkt im Original in Sekunden, gezählt wie bei "-ss"</param>
/// <param name="Neu">Zeitpunkt in der anderen Datei</param>
/// <param name="SprungNeu">Ab hier wurde die andere Datei gelesen ...</param>
/// <param name="BildNeu">... und das ist das wievielte Bild seitdem.</param>
/// <param name="Deutlichkeit">Abstand zu den Nachbarbildern. Um 0 = Standbild, dann ist der Versatz geraten.</param>
internal sealed record Bildpaar(double Original, double Neu, double SprungNeu, int BildNeu, double Deutlichkeit)
{
    public double Versatz => Neu - Original;
}

/// <summary>Sucht zu einem Bild des Originals dasselbe Bild in der konvertierten Datei. Die Zeitstempel allein reichen
/// nicht: HandBrake lässt das Bild oft um Millisekunden später beginnen, und in TS-Dateien landet ein Sprung woanders.
/// Ein Bild daneben sieht im Vergleich aus wie ein schlechtes Ergebnis.</summary>
internal static partial class Bildzuordnung
{
    private const int Breite = 64, Hoehe = 36, Punkte = Breite * Hoehe, Bilder = 12;
    /// <summary>Soweit darf die andere Datei vor- oder nachgehen.</summary>
    private const double Umkreis = 1;
    /// <summary>Darunter zeigen beide Dateien nicht dasselbe.</summary>
    private const double Mindestens = 0.97;

    /// <returns>null, wenn dort kein gemeinsames Bild zu finden ist, auch bei einfarbigem Bild.</returns>
    public static async Task<Bildpaar?> FindeAsync(string ffmpeg, string original, string neu, VideoSpur v, VideoSpur n, double sek, CancellationToken abbruch)
    {
        var (bilderA, zeitenA) = await LiesAsync(ffmpeg, original, Bildmessung.Farbangaben(v, n), sek, Bilder / v.Fps + 0.5, Bilder, abbruch);
        if (zeitenA.Length == 0) return null;
        var sprung = Math.Max(0, zeitenA[0] - Umkreis);
        var (bilderB, zeitenB) = await LiesAsync(ffmpeg, neu, Bildmessung.Farbangaben(n, v), sprung, zeitenA[0] - sprung + Umkreis + Bilder / v.Fps, int.MaxValue, abbruch);

        var anzahl = zeitenA.Length;
        var gleich = new double[Math.Max(0, zeitenB.Length - anzahl + 1)];
        for (var i = 0; i < gleich.Length; i++) gleich[i] = Aehnlichkeit(bilderA, bilderB.AsSpan(i * Punkte, anzahl * Punkte));
        if (gleich.Length == 0 || gleich.Max() is var best && best < Mindestens) return null;
        // Bei einem Standbild passen viele Stellen gleich gut, dann gilt die mit dem nächsten Zeitstempel.
        var treffer = Enumerable.Range(0, gleich.Length).Where(i => gleich[i] >= best - 1e-5).MinBy(i => Math.Abs(zeitenB[i] - zeitenA[0]));
        var nachbarn = new[] { treffer - 1, treffer + 1 }.Where(i => i >= 0 && i < gleich.Length).Select(i => gleich[i]).DefaultIfEmpty(best);
        return new(zeitenA[0], zeitenB[treffer], sprung, treffer, best - nachbarn.Max());
    }

    /// <summary>Kleine Graubilder und ihre Zeitpunkte. Die Zeitpunkte zählen vom Anfang der Datei, nicht vom Sprung.</summary>
    private static async Task<(byte[] Bilder, double[] Zeiten)> LiesAsync(string ffmpeg, string datei, string farben, double ab, double sek, int hoechstens, CancellationToken abbruch)
    {
        var ablage = Path.GetTempFileName();
        try
        {
            // Nicht mit -t begrenzen: Landet der Sprung zu spät, käme sonst gar nichts.
            List<string> a = ["-hide_banner", "-nostdin", "-nostats", "-ss", Bildmessung.Zahl(ab), "-i", datei, "-map", $"0:{Medien.MedienLeser.Filmspur}", "-vf",
                (hoechstens == int.MaxValue ? $"trim=end={Bildmessung.Zahl(sek)}," : "") + $"{farben}scale={Breite}:{Hoehe}:flags=area,format=gray,showinfo=checksum=0"];
            if (hoechstens != int.MaxValue) a.AddRange(["-frames:v", $"{hoechstens}"]);
            a.AddRange(["-an", "-sn", "-fps_mode", "passthrough", "-f", "rawvideo", "-y", ablage]);
            var r = await Prozess.StarteAsync(ffmpeg, a, abbruch);
            var bilder = await File.ReadAllBytesAsync(ablage, abbruch);
            // showinfo sieht manchmal ein Bild mehr, als am Ende geschrieben wird.
            var zeiten = Zeitpunkt().Matches(r.Fehler).Select(m => ab + double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Take(bilder.Length / Punkte).ToArray();
            return (bilder, zeiten);
        }
        finally { File.Delete(ablage); }
    }

    /// <summary>1 = gleich bis auf Helligkeit und Kontrast, 0 = kein Zusammenhang.</summary>
    private static double Aehnlichkeit(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
        for (var i = 0; i < a.Length; i++)
        {
            double x = a[i], y = b[i];
            (sa, sb, saa, sbb, sab) = (sa + x, sb + y, saa + x * x, sbb + y * y, sab + x * y);
        }
        double n = a.Length, va = saa - sa * sa / n, vb = sbb - sb * sb / n;
        // Einfarbig, meist schwarz: Da gibt es nichts zu vergleichen.
        return va < n || vb < n ? 0 : (sab - sa * sb / n) / Math.Sqrt(va * vb);
    }

    [GeneratedRegex(@" pts_time:\s*(-?[\d.]+)")] private static partial Regex Zeitpunkt();
}
