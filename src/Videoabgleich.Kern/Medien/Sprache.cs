namespace Videoabgleich.Kern.Medien;

/// <summary>Sprachkürzel nach ISO 639-2, wie sie in Ton- und Untertitelspuren stehen.</summary>
public static class Sprache
{
    /// <summary>ISO 639-2 kennt für 20 Sprachen zwei Kürzel. MP4 und ffmpeg schreiben "deu", HandBrake und MKVToolNix "ger".
    /// Beide gelten als dieselbe Sprache, sonst sähe es nach vertauschten Tonspuren aus.</summary>
    private static readonly Dictionary<string, string> Zweitkuerzel = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sqi"] = "alb", ["hye"] = "arm", ["eus"] = "baq", ["mya"] = "bur", ["zho"] = "chi", ["ces"] = "cze", ["nld"] = "dut", ["fra"] = "fre", ["kat"] = "geo", ["deu"] = "ger",
        ["ell"] = "gre", ["isl"] = "ice", ["mkd"] = "mac", ["mri"] = "mao", ["msa"] = "may", ["fas"] = "per", ["ron"] = "rum", ["slk"] = "slo", ["bod"] = "tib", ["cym"] = "wel",
    };

    private static readonly Dictionary<string, string> Namen = new()
    {
        ["ger"] = "Deutsch", ["eng"] = "Englisch", ["fre"] = "Französisch", ["spa"] = "Spanisch", ["ita"] = "Italienisch", ["por"] = "Portugiesisch", ["dut"] = "Niederländisch",
        ["pol"] = "Polnisch", ["cze"] = "Tschechisch", ["rus"] = "Russisch", ["ukr"] = "Ukrainisch", ["tur"] = "Türkisch", ["gre"] = "Griechisch", ["hun"] = "Ungarisch",
        ["swe"] = "Schwedisch", ["nor"] = "Norwegisch", ["dan"] = "Dänisch", ["fin"] = "Finnisch", ["jpn"] = "Japanisch", ["kor"] = "Koreanisch", ["chi"] = "Chinesisch",
        ["hin"] = "Hindi", ["ara"] = "Arabisch", ["heb"] = "Hebräisch",
    };

    private static readonly Dictionary<string, string> NamenEn = new()
    {
        ["ger"] = "German", ["eng"] = "English", ["fre"] = "French", ["spa"] = "Spanish", ["ita"] = "Italian", ["por"] = "Portuguese", ["dut"] = "Dutch",
        ["pol"] = "Polish", ["cze"] = "Czech", ["rus"] = "Russian", ["ukr"] = "Ukrainian", ["tur"] = "Turkish", ["gre"] = "Greek", ["hun"] = "Hungarian",
        ["swe"] = "Swedish", ["nor"] = "Norwegian", ["dan"] = "Danish", ["fin"] = "Finnish", ["jpn"] = "Japanese", ["kor"] = "Korean", ["chi"] = "Chinese",
        ["hin"] = "Hindi", ["ara"] = "Arabic", ["heb"] = "Hebrew",
    };

    /// <summary>Einheitliches Kürzel in Kleinbuchstaben.</summary>
    public static string Normal(string kuerzel) => Zweitkuerzel.GetValueOrDefault(kuerzel, kuerzel).ToLowerInvariant();

    public static bool Gleich(string a, string b) => Normal(a) == Normal(b);

    /// <summary>false bei fehlender Angabe und bei Kürzeln, die keine Sprache benennen: unbestimmt, mehrere, sonstige, ohne Sprache.</summary>
    public static bool IstBekannt(string kuerzel) => kuerzel.Length > 0 && Normal(kuerzel) is not ("und" or "mul" or "mis" or "zxx");

    public static string Name(string kuerzel) => (Deutsch ? Namen : NamenEn).GetValueOrDefault(Normal(kuerzel), kuerzel);
}
