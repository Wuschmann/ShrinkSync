using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Konvertierung;

/// <summary>Dokumentiert die Konvertierung in der Datei selbst, als globale MKV-Tags CV_*.
/// Namen und Bedeutung bleiben fest, damit alte und neue Dateien gleich erkannt werden.</summary>
public static partial class CvMarkierung
{
    public static IReadOnlyList<KeyValuePair<string, string>> Tags(Videodatei quelle, EncoderWahl wahl,
        Recheneinheit einheit, string stufe, string handBrakeVersion, string rechner, DateTime utc)
    {
        var v = quelle.Info?.Video ?? throw new ArgumentException(L("Source has no video track", "Quelle ohne Videospur"), nameof(quelle));
        var hdr = "SDR";
        if (v.IstHdr)
        {
            hdr = einheit == Recheneinheit.Gpu
                ? "HDR10 in the container, HDR10+/Dolby Vision dropped"
                : "HDR, metadata kept via x265";
            if (v.DolbyVisionProfil > 0) hdr += $", source Dolby Vision profile {v.DolbyVisionProfil}";
        }
        return
        [
            new("CV_VERSION", "1"),
            new("CV_DATUM", utc.ToString("o", CultureInfo.InvariantCulture)),
            new("CV_QUALITAET", stufe),
            new("CV_ENCODER", wahl.Id),
            new("CV_PRESET", wahl.Preset),
            new("CV_WERT", wahl.Wert.ToString(CultureInfo.InvariantCulture)),
            new("CV_HANDBRAKE", Versionsnummer(handBrakeVersion)),
            new("CV_HDR", hdr),
            new("CV_QUELLE", quelle.Name),
            new("CV_QUELLE_GROESSE", quelle.Groesse.ToString(CultureInfo.InvariantCulture)),
            new("CV_QUELLE_VIDEO", $"{v.Codec}, {v.Breite}x{v.Hoehe}"),
            new("CV_RECHNER", rechner),
            // Ältere Dateien haben den Tag nicht.
            new("CV_APP", App),
        ];
    }

    /// <summary>Name und Version, so wie sie in Vermerken stehen.</summary>
    public static string App => $"{Programm.Name} {Programm.Version}";

    /// <summary>Ort, Gerät und Zeitpunkt einer eigenen Aufnahme. HandBrake übernimmt sie nicht, und mit dem Original
    /// wären sie verloren. DATE_RECORDED ist der Name, den Matroska dafür vorsieht.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Aufnahmeangaben(MedienInfo quelle)
    {
        if (!quelle.IstEigeneAufnahme) yield break;
        if (quelle.AufgenommenUtc is { } t) yield return new("DATE_RECORDED", t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        foreach (var a in quelle.Aufnahme.Where(a => !a.Key.Equals(MedienInfo.Zeitpunkt, StringComparison.OrdinalIgnoreCase))) yield return a;
    }

    /// <summary>Für konvertierte Dateien ohne Markierung: nur das Nötigste,
    /// denn die damaligen Einstellungen sind nicht bekannt.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Nachtraeglich(DateTime utc) =>
        [new("CV_VERSION", "1"), new("CV_NACHTRAEGLICH", "1"), new("CV_DATUM", utc.ToString("o", CultureInfo.InvariantCulture))];

    /// <summary>Vermerk in einer Datei, die geprüft und bewusst nicht konvertiert wurde. Ohne CV_VERSION,
    /// sonst gälte sie als konvertiert. Eine spätere Konvertierung ersetzt ihn.
    /// D1 und D2 müssen denselben Vermerk erhalten, damit die Dateien gleich bleiben.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Pruefvermerk(Videodatei d, string rechner, DateTime utc) =>
    [
        new("CV_GEPRUEFT", utc.ToString("o", CultureInfo.InvariantCulture)),
        new("CV_GEPRUEFT_ERGEBNIS", $"{d.Info!.Video!.DynamischesHdrEnglisch}, not converted"),
        new("CV_GEPRUEFT_GROESSE", d.Vergleichsgroesse.ToString(CultureInfo.InvariantCulture)),
        new("CV_GEPRUEFT_RECHNER", rechner),
    ];

    /// <summary>Liest einen globalen Tag aus der Ausgabe von "mkvextract tags".</summary>
    public static string? Wert(string xml, string name) => string.IsNullOrWhiteSpace(xml) ? null :
        Lies(xml).Root!.Elements("Tag").Elements("Simple")
            .FirstOrDefault(s => s.Element("Name")?.Value == name)?.Element("String")?.Value;

    /// <summary>Tag-Datei für "mkvpropedit --tags global:". mkvpropedit ersetzt globale Tags nur als
    /// Ganzes, deshalb bleiben die vorhandenen (Titel, Datum) erhalten. Tags einzelner Spuren sind
    /// nicht betroffen und fallen hier heraus.</summary>
    /// <param name="vorhanden">Ausgabe von "mkvextract tags", leer = keine</param>
    public static XDocument Dokument(string vorhanden, IEnumerable<KeyValuePair<string, string>> tags)
    {
        var neu = tags.ToList();
        var ersetzt = neu.Select(t => t.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var doc = string.IsNullOrWhiteSpace(vorhanden) ? new XDocument(new XElement("Tags")) : Lies(vorhanden);
        var wurzel = doc.Root!;
        foreach (var tag in wurzel.Elements("Tag").ToList())
        {
            if (tag.Elements("Targets").Elements().Any(e =>
                    e.Name.LocalName is "TrackUID" or "ChapterUID" or "EditionUID" or "AttachmentUID"))
            {
                tag.Remove();
                continue;
            }
            tag.Elements("Simple")
               .Where(s => s.Element("Name")?.Value is { } n && (n.StartsWith("CV_", StringComparison.OrdinalIgnoreCase) || ersetzt.Contains(n)))
               .Remove();
            if (!tag.Elements("Simple").Any()) tag.Remove();
        }
        wurzel.Add(new XElement("Tag",
            new XElement("Targets", new XElement("TargetTypeValue", "50")),
            neu.Select(t => new XElement("Simple", new XElement("Name", t.Key), new XElement("String", t.Value)))));
        return doc;
    }

    private static XDocument Lies(string xml)
    {
        // Die Ausgabe kann auf eine DTD verweisen, die es lokal nicht gibt.
        using var leser = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        return XDocument.Load(leser);
    }

    /// <summary>"1.11.2" aus der Versionszeile von HandBrake.</summary>
    public static string Versionsnummer(string handBrakeVersion) => Nummer().Match(handBrakeVersion) is { Success: true } n ? n.Value : handBrakeVersion;

    [GeneratedRegex(@"\d+\.\d+(\.\d+)?")]
    private static partial Regex Nummer();
}
