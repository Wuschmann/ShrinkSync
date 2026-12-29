using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Werkzeuge;

/// <summary>Schreibt CV_-Tags mit MKVToolNix in eine MKV-Datei. Ändert nur Angaben im Kopf der Datei,
/// Bild, Ton und Untertitel selbst bleiben unangetastet.</summary>
public sealed class CvSchreiber(string mkvpropedit)
{
    // mkvextract liegt immer neben mkvpropedit.
    private readonly string _mkvextract = Path.Combine(Path.GetDirectoryName(mkvpropedit)!, "mkvextract.exe");

    /// <summary>Kennzeichen einer Untertitelspur neben "default" und "forced": Name bei ffprobe und bei mkvpropedit.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Zusatzkennzeichen = new Dictionary<string, string>
    {
        ["hearing_impaired"] = "flag-hearing-impaired", ["visual_impaired"] = "flag-visual-impaired", ["comment"] = "flag-commentary",
        ["original"] = "flag-original", ["descriptions"] = "flag-text-descriptions",
    };

    public static CvSchreiber? Suche() =>
        Werkzeug.MkvPropEdit.Suche() is { } p && File.Exists(Path.Combine(Path.GetDirectoryName(p)!, "mkvextract.exe"))
            ? new(p) : null;

    /// <param name="aufgenommenUtc">Kommt als Datum in den Kopf der Datei, null = nicht ändern.</param>
    /// <param name="untertitel">So werden die Spuren gekennzeichnet, der Reihe nach. null = nicht ändern. Die Anzahl muss stimmen.</param>
    /// <returns>null = geschrieben und zurückgelesen, sonst der Fehlertext.</returns>
    public async Task<string?> SchreibeAsync(string datei, IReadOnlyList<KeyValuePair<string, string>> tags,
        CancellationToken abbruch = default, DateTime? aufgenommenUtc = null, IReadOnlyList<UntertitelSpur>? untertitel = null)
    {
        var xml = Path.Combine(Path.GetTempPath(), $"videoabgleich_tags_{Guid.NewGuid():N}.xml");
        try
        {
            // Lassen sich die vorhandenen Tags nicht lesen, wird nichts
            // geschrieben. mkvpropedit würde sie sonst ersatzlos überschreiben.
            var (vorhanden, fehler) = await LiesAsync(datei, abbruch);
            if (fehler is not null) return L($"Existing tags not readable: {fehler}", $"Vorhandene Tags nicht lesbar: {fehler}");

            CvMarkierung.Dokument(vorhanden, tags).Save(xml);
            // Ab hier nicht mehr abbrechen, die Datei wird an Ort und Stelle geändert.
            string[] datum = aufgenommenUtc is { } t ? ["--edit", "info", "--set", $"date={t:yyyy-MM-ddTHH:mm:ssZ}"] : [];
            var r = await Prozess.StarteAsync(mkvpropedit, ["--output-charset", "UTF-8", datei, .. datum, .. (untertitel ?? []).SelectMany(Kennzeichen), "--tags", "global:" + xml], CancellationToken.None);
            // 0 = in Ordnung, 1 = nur Warnungen, 2 = Fehler
            if (r.Exitcode > 1) return $"mkvpropedit: {(r.Fehler + r.Ausgabe).Trim()}";

            (vorhanden, fehler) = await LiesAsync(datei, CancellationToken.None);
            if (fehler is not null) return L($"Not readable after writing: {fehler}", $"Nach dem Schreiben nicht lesbar: {fehler}");
            var fehlt = tags.Where(t => CvMarkierung.Wert(vorhanden, t.Key) != t.Value).Select(t => t.Key).ToArray();
            return fehlt.Length == 0 ? null : L($"Did not arrive: {string.Join(", ", fehlt)}", $"Nicht angekommen: {string.Join(", ", fehlt)}");
        }
        finally
        {
            File.Delete(xml);
        }
    }

    private static IEnumerable<string> Kennzeichen(UntertitelSpur u, int nr) =>
    [
        "--edit", $"track:s{nr + 1}", "--set", $"flag-default={(u.Default ? 1 : 0)}", "--set", $"flag-forced={(u.Forced ? 1 : 0)}",
        .. u.Zusaetze.Split(' ', StringSplitOptions.RemoveEmptyEntries).SelectMany(z => new[] { "--set", $"{Zusatzkennzeichen[z]}=1" }),
    ];

    private async Task<(string Xml, string? Fehler)> LiesAsync(string datei, CancellationToken abbruch)
    {
        var xml = Path.Combine(Path.GetTempPath(), $"videoabgleich_lesen_{Guid.NewGuid():N}.xml");
        try
        {
            var r = await Prozess.StarteAsync(_mkvextract, ["--output-charset", "UTF-8", datei, "tags", xml], abbruch);
            if (r.Exitcode > 1) return ("", (r.Fehler + r.Ausgabe).Trim());
            return (File.Exists(xml) ? await File.ReadAllTextAsync(xml, abbruch) : "", null);
        }
        finally
        {
            File.Delete(xml);
        }
    }
}
