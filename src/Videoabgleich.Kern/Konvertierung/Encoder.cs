using System.Text.RegularExpressions;

namespace Videoabgleich.Kern.Konvertierung;

public enum Recheneinheit { Cpu, Gpu }

/// <summary>Umgang mit HDR. Gpu: schnell, HDR10 bleibt, HDR10+ und Dolby Vision entfallen
/// (Profil 5 geht trotzdem über die CPU). Cpu: nur x265 in 10 Bit. Auslassen: nicht konvertieren.</summary>
public enum HdrModus { Gpu, Cpu, Auslassen }

/// <summary>Umgang mit Dolby Vision und HDR10+. Die GPU verwirft diese Daten, die CPU erhält sie,
/// braucht aber sehr lange.</summary>
public enum DynamischesHdr { Ueberspringen, UeberCpu, UeberGpu }


/// <param name="Id">Name in HandBrake, zum Beispiel nvenc_h265_10bit</param>
public sealed record EncoderFund(string Id, bool ZehnBit);

/// <summary>Bevorzugt wird 10 Bit. Fehlt die Variante in HandBrake, greift 8 Bit, für HDR aber nie.</summary>
/// <param name="PresetUhd">4K mit x265 "slow" läuft im einstelligen fps-Bereich, der
/// Qualitätsunterschied zu "medium" ist dort klein.</param>
public sealed record EncoderVorgabe(string Anzeigename, string Bevorzugt, string Rueckfall, string Preset, string PresetUhd)
{
    public static readonly EncoderVorgabe X265 = new("x265", "x265_10bit", "x265", "slow", "medium");
    public static readonly EncoderVorgabe Nvidia = new("NVENC", "nvenc_h265_10bit", "nvenc_h265", "slowest", "slowest");
    public static readonly EncoderVorgabe Amd = new("VCE", "vce_h265_10bit", "vce_h265", "quality", "quality");

    public static EncoderVorgabe FuerGrafikkarte(string karte) =>
        karte.Equals("Amd", StringComparison.OrdinalIgnoreCase) ? Amd : Nvidia;

    /// <summary>Sucht den Encoder in der Ausgabe von "HandBrakeCLI --help".</summary>
    public EncoderFund? Suche(string hilfetext)
    {
        foreach (var name in (string[])[Bevorzugt, Rueckfall])
        {
            var n = Regex.Escape(name);
            if (Regex.IsMatch(hilfetext, $@"^\s*{n}\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase) ||
                Regex.IsMatch(hilfetext, $@"[\s,]{n}[\s,]", RegexOptions.IgnoreCase))
                return new(name, name == Bevorzugt);
        }
        return null;
    }
}

/// <param name="Threads">Threadpool für x265, 0 = unbegrenzt</param>
/// <param name="Zusatz">Weitere Encoder-Optionen, leer = keine</param>
public sealed record EncoderWahl(string Id, string Preset, int Wert, int Threads, string Zusatz);
