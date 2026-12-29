using System.Globalization;
using System.Text.RegularExpressions;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Kern.Medien;

/// <summary>Dekodiert Anfang, Mitte und Ende einer Datei probeweise. Findet Schäden, die in den Metadaten nicht
/// stehen.</summary>
public static partial class Dekodierprobe
{
    private static readonly TimeSpan Zeitlimit = TimeSpan.FromMinutes(5);

    private sealed record Abschnitt(string Name, IReadOnlyList<string> Meldungen);

    /// <param name="original">Wird ebenso geprüft, wenn im Ergebnis etwas auffällt. Was schon dort vorkommt, ist nicht beim Konvertieren
    /// entstanden und zählt nicht. Häufigster Fall: Das letzte Tonpaket ist abgeschnitten ("incomplete frame"), und HandBrake reicht den Ton
    /// unverändert durch.</param>
    /// <returns>Fehlermeldungen, leer = in Ordnung.</returns>
    public static async Task<IReadOnlyList<string>> PruefeAsync(string ffmpeg, string pfad, double dauerSek, int sek, CancellationToken abbruch = default,
        (string Pfad, double DauerSek)? original = null)
    {
        var ergebnis = await AbschnitteAsync(ffmpeg, pfad, dauerSek, sek, abbruch);
        if (ergebnis.All(a => a.Meldungen.Count == 0)) return [];
        if (original is { } o)
        {
            var schon = (await AbschnitteAsync(ffmpeg, o.Pfad, o.DauerSek, sek, abbruch)).SelectMany(a => a.Meldungen).ToHashSet();
            ergebnis = [.. ergebnis.Select(a => a with { Meldungen = [.. a.Meldungen.Where(m => !schon.Contains(m))] })];
        }
        return [.. ergebnis.Where(a => a.Meldungen.Count > 0).Select(a => $"{a.Name}: {string.Join(" / ", a.Meldungen.Take(3))}")];
    }

    private static async Task<List<Abschnitt>> AbschnitteAsync(string ffmpeg, string pfad, double dauerSek, int sek, CancellationToken abbruch)
    {
        var laenge = new[] { "-t", sek.ToString(CultureInfo.InvariantCulture) };
        // -ss vor -i springt zum vorherigen Keyframe und dekodiert ab dort, fehlende Referenzbilder entstehen so nicht.
        // -sseof findet auch abgeschnittene Dateien.
        (string Name, string[] Vorher, string[] Danach)[] abschnitte = dauerSek < 3 * sek + 5 ? [("Whole", [], [])] :
        [
            ("Start", [], laenge),
            ("Middle", ["-ss", (dauerSek / 2).ToString("0.###", CultureInfo.InvariantCulture)], laenge),
            ("End", ["-sseof", $"-{laenge[1]}"], laenge),
        ];
        var liste = new List<Abschnitt>();
        foreach (var (name, vorher, danach) in abschnitte)
        {
            using var frist = CancellationTokenSource.CreateLinkedTokenSource(abbruch);
            frist.CancelAfter(Zeitlimit);
            try
            {
                var r = await Prozess.StarteAsync(ffmpeg, ["-hide_banner", "-nostdin", "-nostats", "-v", "error", "-progress", "pipe:1",
                    .. vorher, "-i", pfad, .. danach, "-map", $"0:{MedienLeser.Filmspur}", "-map", "0:a?", "-f", "null", "-"], frist.Token);
                var meldungen = r.Fehler.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(z => !Harmlos().IsMatch(z)).Select(MedienLeser.OhneHerkunft).Distinct().ToList();
                if (r.Exitcode != 0 && meldungen.Count == 0) meldungen.Add($"ffmpeg Exit {r.Exitcode}");
                if (meldungen.Count == 0 && !Bilder().Matches(r.Ausgabe).Any(m => m.Groups[1].Value != "0")) meldungen.Add("no frames decoded");
                liste.Add(new(name, meldungen));
            }
            catch (OperationCanceledException) when (!abbruch.IsCancellationRequested)
            {
                liste.Add(new(name, ["time limit exceeded"]));
            }
        }
        return liste;
    }

    /// <summary>Entstehen beim Einsprung mitten in einen HEVC-Strom mit offener GOP, ohne dass die Datei defekt ist.</summary>
    [GeneratedRegex("Could not find ref with POC|^Last message repeated|non monotonically increasing dts to muxer")]
    private static partial Regex Harmlos();
    [GeneratedRegex(@"^frame=(\d+)", RegexOptions.Multiline)]
    private static partial Regex Bilder();
}
