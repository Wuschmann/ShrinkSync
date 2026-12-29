using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Medien;

/// <summary>Wertet die JSON-Ausgabe von ffprobe aus.</summary>
public static partial class FfprobeAuswertung
{
    /// <summary>HDR-Metadaten stehen bei MP4 und TS nur in den Bilddaten. Nur dann muss zusätzlich
    /// das erste Bild gelesen werden.</summary>
    public static bool BrauchtErstesBild(string json) =>
        json.Contains("smpte2084") || json.Contains("arib-std-b67") || json.Contains("dv_profile");

    public static MedienInfo Werte(string json, string bildJson = "")
    {
        using var doc = JsonDocument.Parse(json);
        var format = Objekt(doc.RootElement, "format");
        var tags = Tags(format);
        VideoSpur? video = null;
        List<AudioSpur> audio = [];
        List<UntertitelSpur> untertitel = [];
        List<string> anhaenge = [];

        foreach (var s in Liste(doc.RootElement, "streams"))
        {
            var st = Tags(s);
            var sprache = st.GetValueOrDefault("language", "");
            if (sprache == "und") sprache = "";
            var titel = st.GetValueOrDefault("title", "");
            var disp = Objekt(s, "disposition");
            bool Merker(string name) => Zahl(disp, name) == 1;

            switch (Text(s, "codec_type"))
            {
                case "video" when video is null && !Merker("attached_pic"):
                    video = Video(s, st, bildJson);
                    break;
                case "audio":
                    audio.Add(new(Text(s, "codec_name"), Text(s, "channel_layout"), sprache, titel, (int)Zahl(s, "channels"))
                    {
                        Profil = Text(s, "profile"), Default = Merker("default"), Forced = Merker("forced"),
                        Start = Zahl(s, "start_time"), DauerSek = Dauer(s, st),
                    });
                    break;
                case "subtitle":
                    untertitel.Add(new(Text(s, "codec_name"), sprache, Merker("forced"))
                    {
                        Titel = titel, Default = Merker("default"), Zusaetze = string.Join(' ', Werkzeuge.CvSchreiber.Zusatzkennzeichen.Keys.Where(Merker)),
                    });
                    break;
                case "attachment":
                    anhaenge.Add(st.GetValueOrDefault("filename", L($"Attachment {anhaenge.Count + 1}", $"Anhang {anhaenge.Count + 1}")));
                    break;
            }
        }
        return new()
        {
            DauerSek = Zahl(format, "duration"), Bitrate = Zahl(format, "bit_rate"), Titel = tags.GetValueOrDefault("title", ""),
            Video = video, Audio = audio, Untertitel = untertitel, Anhaenge = anhaenge,
            Kapitel = Liste(doc.RootElement, "chapters").Count(),
            CvTags = tags.Where(t => t.Key.StartsWith("CV_", StringComparison.OrdinalIgnoreCase)).ToDictionary(),
            Aufnahme = tags.Where(t => IstAufnahmeangabe(t.Key) && t.Value.Length > 0 && t.Value.All(System.Xml.XmlConvert.IsXmlChar)).ToDictionary(),
        };
    }

    private static bool IstAufnahmeangabe(string name) => name.ToLowerInvariant() is MedienInfo.Zeitpunkt or "location" or "make" or "model" ||
        name.StartsWith("com.apple.quicktime.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("com.android.", StringComparison.OrdinalIgnoreCase);

    private static VideoSpur Video(JsonElement s, Dictionary<string, string> tags, string bildJson)
    {
        var bit = (int)Zahl(s, "bits_per_raw_sample");
        if (bit <= 0) bit = Bittiefe().Match(Text(s, "pix_fmt")) is { Success: true } m ? int.Parse(m.Groups[1].Value) : 8;

        List<string> typen = [];
        if (bildJson.Length > 0)
        {
            using var bild = JsonDocument.Parse(bildJson);
            typen.AddRange(Liste(bild.RootElement, "frames").Take(1).SelectMany(f => Liste(f, "side_data_list")).Select(d => Text(d, "side_data_type")));
        }
        var dv = 0;
        var gedreht = false;
        foreach (var d in Liste(s, "side_data_list"))
        {
            typen.Add(Text(d, "side_data_type"));
            // ffmpeg und HandBrake drehen das Bild selbst auf. Ab hier zählt nur, wie es gezeigt wird.
            gedreht |= Math.Abs(Zahl(d, "rotation")) % 180 is > 45 and < 135;
            if (Zahl(d, "dv_profile") is > 0 and var p) dv = (int)p;
        }
        bool Typ(params string[] teile) => typen.Any(t => teile.Any(x => t.Contains(x, StringComparison.OrdinalIgnoreCase)));

        var mittel = Bruch(Text(s, "avg_frame_rate"));
        var nominell = Bruch(Text(s, "r_frame_rate"));
        var (breite, hoehe) = ((int)Zahl(s, "width"), (int)Zahl(s, "height"));
        var sar = Bruch(Text(s, "sample_aspect_ratio")) is > 0 and var x ? x : 1;
        if (gedreht) (breite, hoehe, sar) = (hoehe, breite, 1 / sar);
        return new()
        {
            Codec = Text(s, "codec_name"), Profil = Text(s, "profile"), Breite = breite, Hoehe = hoehe, Sar = sar, Bit = bit,
            Fps = mittel > 0 ? mittel : nominell, FpsNominell = nominell, Feldordnung = Text(s, "field_order"),
            Bitrate = Zahl(s, "bit_rate"), Start = Zahl(s, "start_time"), DauerSek = Dauer(s, tags),
            Transfer = Text(s, "color_transfer"), Farbraum = Text(s, "color_primaries"), Matrix = Text(s, "color_space"),
            HatMastering = Typ("Mastering display"), HatMaxCll = Typ("Content light level"),
            DolbyVisionProfil = dv, HatDolbyVision = dv > 0 || Typ("Dolby Vision", "DOVI"), Hdr10Plus = Typ("SMPTE2094-40", "HDR10+"),
        };
    }

    /// <summary>Spurlänge aus "duration" (MP4, TS) oder dem Matroska-Tag DURATION ("00:42:13.123000000").</summary>
    private static double Dauer(JsonElement s, Dictionary<string, string> tags)
    {
        if (Zahl(s, "duration") is > 0 and var d) return d;
        foreach (var (name, wert) in tags)
            if (name.StartsWith("DURATION", StringComparison.OrdinalIgnoreCase) && Laenge().Match(wert) is { Success: true } m)
                return int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        return 0;
    }

    private static JsonElement Objekt(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    private static IEnumerable<JsonElement> Liste(JsonElement e, string name) =>
        Objekt(e, name) is { ValueKind: JsonValueKind.Array } l ? l.EnumerateArray() : [];

    private static string Text(JsonElement e, string name) => Objekt(e, name) switch
    {
        { ValueKind: JsonValueKind.String } v => v.GetString()!,
        { ValueKind: JsonValueKind.Number } v => v.GetRawText(),
        _ => "",
    };

    private static double Zahl(JsonElement e, string name) =>
        double.TryParse(Text(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;

    /// <summary>Doppelte Schlüssel in anderer Schreibweise ("title" und "TITLE") kommen bei fremden Muxern vor.</summary>
    private static Dictionary<string, string> Tags(JsonElement e)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Objekt(e, "tags") is { ValueKind: JsonValueKind.Object } tags)
            foreach (var t in tags.EnumerateObject()) d.TryAdd(t.Name, t.Value.ToString());
        return d;
    }

    /// <summary>"24000/1001" oder "16:15", 0 bei "0/0" oder unbekannt.</summary>
    private static double Bruch(string text) =>
        text.Split('/', ':') is [var z, var n] && double.TryParse(z, CultureInfo.InvariantCulture, out var a) &&
        double.TryParse(n, CultureInfo.InvariantCulture, out var b) && b != 0 ? a / b : 0;

    [GeneratedRegex(@"p(\d{2})(le|be)?$")]
    private static partial Regex Bittiefe();
    [GeneratedRegex(@"^(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex Laenge();
}
