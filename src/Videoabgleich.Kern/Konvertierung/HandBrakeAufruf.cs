using System.Globalization;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Konvertierung;

public static class HandBrakeAufruf
{
    /// <summary>Argumente für HandBrakeCLI, einzeln und ohne Anführungszeichen (ProcessStartInfo.ArgumentList).</summary>
    /// <param name="mitZusatz">false für den zweiten Versuch, siehe <see cref="Ergebnisregeln.OhneZusatzWiederholen"/></param>
    public static List<string> Argumente(string eingabe, string ausgabe, EncoderWahl wahl, MedienInfo info,
        GemeinsameEinstellungen regeln, bool mitZusatz = true)
    {
        var v = info.Video ?? throw new ArgumentException(L("File has no video track", "Datei ohne Videospur"), nameof(info));

        // MKV, weil MP4 keine PGS- und VobSub-Untertitel aufnimmt.
        List<string> a = ["-i", eingabe, "-o", ausgabe, "-f", "av_mkv", "--markers",
            "-e", wahl.Id, "-q", Zahl(wahl.Wert), "--encoder-preset", wahl.Preset];

        List<string> opts = [];
        if (wahl.Threads > 0) opts.Add($"pools={Zahl(wahl.Threads)}");
        if (mitZusatz && wahl.Zusatz.Length > 0) opts.Add(wahl.Zusatz);
        if (opts.Count > 0) a.AddRange(["--encopts", string.Join(':', opts)]);

        // Auflösung, Zuschnitt und Bildrate wie in der Quelle. Ohne diese Angaben greift
        // HandBrakes Standardpreset und skaliert auf 1080p.
        a.AddRange(["-w", Zahl(v.Breite), "-l", Zahl(v.Hoehe), "--crop", "0:0:0:0", "--auto-anamorphic",
            "--no-comb-detect", "--no-deinterlace", "--vfr"]);

        // Spuren nach Nummer wählen: -A ordnet die Namen nach Position zu, und --all-audio
        // sichert die Originalreihenfolge nicht zu.
        if (info.Audio.Count > 0)
            a.AddRange(["-a", string.Join(',', Enumerable.Range(1, info.Audio.Count)),
                "-A", string.Join(',', info.Audio.Select(Spurname))]);
        else
            a.AddRange(["--audio-lang-list", "any", "--all-audio"]);

        a.AddRange(["-E", "copy", "--audio-copy-mask", regeln.AudioUnveraendert, "--audio-fallback", regeln.AudioErsatz,
            "--subtitle-lang-list", "any", "--all-subtitles"]);
        return a;
    }

    /// <summary>HandBrake übernimmt den Spurnamen nicht, sondern schreibt nur "Stereo" o. Ä.
    /// Deshalb Originalname, ersatzweise Sprache, Codec und Kanäle. Steht in der Datei, deshalb immer englisch.</summary>
    public static string Spurname(AudioSpur s, int index)
    {
        // Das Komma trennt bei -A die Spuren und lässt sich nicht maskieren.
        var titel = s.Titel.Trim().Replace(',', ';');
        if (titel.Length > 0) return titel;

        var layout = s.Layout.Length > 0
            ? char.IsAsciiLetter(s.Layout[0]) ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Layout) : s.Layout
            : s.Kanaele switch { 1 => "Mono", 2 => "Stereo", > 0 => $"{Zahl(s.Kanaele)} channels", _ => "" };
        var teile = new[] { s.Sprache, Codecname(s.Codec), layout }.Where(t => t.Length > 0).ToArray();
        return teile.Length > 0 ? string.Join(' ', teile) : $"Track {Zahl(index + 1)}";
    }

    private static string Codecname(string codec)
    {
        var c = codec.ToLowerInvariant();
        if (c.Contains("truehd")) return "TrueHD";
        if (c == "dts") return "DTS";
        if (c.Contains("dtshd") || (c.IndexOf("dts", StringComparison.Ordinal) is >= 0 and var i && c.Length > i + 4 && c[(i + 4)..].StartsWith("hd"))) return "DTS-HD";
        if (c == "eac3") return "EAC3";
        if (c == "ac3") return "AC3";
        foreach (var (teil, name) in new[] { ("aac", "AAC"), ("flac", "FLAC"), ("mp3", "MP3"), ("opus", "Opus"), ("vorbis", "Vorbis"), ("pcm", "PCM") })
            if (c.Contains(teil)) return name;
        return codec.ToUpperInvariant();
    }

    private static string Zahl(int n) => n.ToString(CultureInfo.InvariantCulture);
}
