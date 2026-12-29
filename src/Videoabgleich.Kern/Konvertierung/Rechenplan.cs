using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Konvertierung;

/// <summary>Was dieser Rechner womit konvertiert. Einzige Stelle mit den Regeln für HDR,
/// Encoderwahl und Auftragsreihenfolge.</summary>
public sealed class Rechenplan(
    GemeinsameEinstellungen gemeinsam, RechnerEinstellungen rechner,
    EncoderFund? cpu, EncoderFund? gpu, int logischeKerne)
{
    private bool HdrUeberCpu => gemeinsam.HdrModus != HdrModus.Auslassen && rechner.CpuPlaetze > 0 && cpu?.ZehnBit == true;
    private bool HdrUeberGpu => gemeinsam.HdrModus == HdrModus.Gpu && rechner.GpuPlaetze > 0 && gpu?.ZehnBit == true;

    /// <summary>Darf ein Platz dieser Art die Datei übernehmen? HDR verlangt immer echte 10 Bit.
    /// Dolby Vision Profil 5 hat keine HDR10-Basis: Ohne die Dolby-Vision-Daten, die die GPU
    /// verwirft, stimmen die Farben nicht mehr.</summary>
    public bool Passt(VideoSpur v, Recheneinheit einheit) =>
        !v.IstHdr || (einheit == Recheneinheit.Cpu ? HdrUeberCpu : HdrUeberGpu && v.DolbyVisionProfil != 5 &&
            !(v.HatDynamischesHdr && gemeinsam.DynamischesHdr == DynamischesHdr.UeberCpu));

    /// <summary>Grund, wenn die Einstellungen diese HDR-Datei ausschließen, sonst null.</summary>
    public static string? HdrAusschluss(VideoSpur v, GemeinsameEinstellungen g) =>
        v.HatDynamischesHdr && g.DynamischesHdr == DynamischesHdr.Ueberspringen ? L($"{v.DynamischesHdrName}, skipped as set", $"{v.DynamischesHdrName}, laut Einstellung übersprungen")
        : v.IstHdr && g.HdrModus == HdrModus.Auslassen ? L("HDR, skipped as set", "HDR, laut Einstellung übersprungen") : null;

    public bool IstUhd(VideoSpur v) => v.LangeSeite >= gemeinsam.UhdAbBreite;

    /// <summary>Begrenzt x265, sobald mehrere Encodes gleichzeitig laufen. Je GPU-Platz bleiben
    /// Kerne frei, denn HandBrake dekodiert auch für die GPU auf der CPU.</summary>
    public int ThreadsJeCpuPlatz
    {
        get
        {
            if (rechner.CpuPlaetze <= 0 || (rechner.CpuPlaetze == 1 && rechner.GpuPlaetze <= 0)) return 0;
            var fuerCpu = Math.Max(4, logischeKerne - gemeinsam.ReservekerneJeGpuPlatz * rechner.GpuPlaetze);
            return Math.Max(2, fuerCpu / rechner.CpuPlaetze);
        }
    }

    /// <param name="stufenname">Stufe des Auftrags, null = die eingestellte</param>
    public EncoderWahl Waehle(VideoSpur v, Recheneinheit einheit, string? stufenname = null)
    {
        var stufe = gemeinsam.StufeMitNamen(stufenname ?? gemeinsam.Stufe);
        if (einheit == Recheneinheit.Cpu)
        {
            var x265 = EncoderVorgabe.X265;
            return new(cpu?.Id ?? throw new InvalidOperationException(L("HandBrake has no x265 encoder.", "HandBrake kennt keinen x265-Encoder.")),
                IstUhd(v) ? x265.PresetUhd : x265.Preset, stufe.Crf, ThreadsJeCpuPlatz, Zusatz("x265"));
        }
        var karte = EncoderVorgabe.FuerGrafikkarte(rechner.Grafikkarte);
        return new(gpu?.Id ?? throw new InvalidOperationException(L($"HandBrake has no {karte.Anzeigename} encoder.", $"HandBrake kennt keinen {karte.Anzeigename}-Encoder.")),
            IstUhd(v) ? karte.PresetUhd : karte.Preset,
            karte == EncoderVorgabe.Amd ? stufe.CqAmd : stufe.CqNvidia, 0, Zusatz(rechner.Grafikkarte));

        string Zusatz(string encoder) => gemeinsam.EncoderZusatz.GetValueOrDefault(encoder, "");
    }

    /// <summary>Warum eine Datei nicht konvertiert wird, oder null. Einen Vorfilter für schon sparsame Dateien gibt es
    /// bewusst nicht: Ob es sich lohnt, zeigt der Lauf, und was zu wenig spart, bekommt einen Vermerk.</summary>
    public string? Ausschlussgrund(Videodatei d)
    {
        if (d.IstKonvertiert) return L("already converted", "bereits konvertiert");
        if (d.Info?.Video is not { Breite: > 0 } v) return L("no readable video track", "keine lesbare Videospur");
        if (HdrAusschluss(v, gemeinsam) is { } hdr) return hdr;
        if (Passt(v, Recheneinheit.Cpu) || Passt(v, Recheneinheit.Gpu)) return null;
        return v.DolbyVisionProfil == 5 ? L("Dolby Vision profile 5, no 10-bit CPU slot", "Dolby Vision Profil 5, kein 10-Bit-CPU-Platz") : L("HDR, no 10-bit slot available", "HDR, kein 10-Bit-Platz verfügbar");
    }

    /// <summary>Nächster Auftrag für einen freien Platz, -1 = keiner. Der Vorrat ist nach Größe sortiert.
    /// GPU: 4K zuerst. CPU: zuerst, was nur sie kann. Am Rest rechnet sie nur mit, wenn die
    /// GPU-Plätze nicht ausreichen, sonst wäre sie stundenlang mit einer Datei belegt, die die GPU
    /// in Minuten schafft.</summary>
    public int Naechster(IReadOnlyList<VideoSpur> vorrat, Recheneinheit einheit, int gpuBelegt)
    {
        if (einheit == Recheneinheit.Gpu)
        {
            var uhd = Suche(v => IstUhd(v) && Passt(v, Recheneinheit.Gpu));
            return uhd >= 0 ? uhd : Suche(v => Passt(v, Recheneinheit.Gpu));
        }
        var nurCpu = Suche(v => Passt(v, Recheneinheit.Cpu) && !Passt(v, Recheneinheit.Gpu));
        if (nurCpu >= 0) return nurCpu;
        if (rechner.CpuNurDynamischesHdr && rechner.GpuPlaetze > 0) return -1;
        var gpuFrei = rechner.GpuPlaetze - gpuBelegt;
        return gpuFrei >= 1 && vorrat.Count <= gpuFrei ? -1 : Suche(v => Passt(v, Recheneinheit.Cpu));

        int Suche(Func<VideoSpur, bool> passt)
        {
            for (var i = 0; i < vorrat.Count; i++) if (passt(vorrat[i])) return i;
            return -1;
        }
    }

    /// <summary>Platzbedarf im Zwischenspeicher: Quelle, erwartetes Ergebnis und Reserve.
    /// Reicht er nicht, wird direkt über das Netz encodiert.</summary>
    public double Zwischenspeicherbedarf(long quelle, double erwarteteGroesse) =>
        quelle + Math.Max(erwarteteGroesse, quelle * 0.6) + rechner.ReserveGb * 1024.0 * 1024 * 1024;
}
