using Microsoft.Win32;

namespace Videoabgleich.Kern.Werkzeuge;

/// <summary>Welche Grafikkarten Windows kennt. Ob HandBrake sie auch nutzen kann, sagt erst <see cref="Konvertierung.HandBrake"/>.</summary>
public static class Grafikkarten
{
    /// <summary>Geräteklasse "Display" in der Registry. Ohne Zusatzpaket und ohne Rechte zu lesen.</summary>
    private const string Klasse = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>Namen wie "NVIDIA GeForce RTX 4070", ohne Doppelte. Leer, wenn nichts zu lesen ist.</summary>
    public static IReadOnlyList<string> Namen()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var namen = new List<string>();
        try
        {
            using var klasse = Registry.LocalMachine.OpenSubKey(Klasse);
            foreach (var n in klasse?.GetSubKeyNames() ?? [])
                try
                {
                    using var geraet = klasse!.OpenSubKey(n);
                    if (geraet?.GetValue("DriverDesc") is string name && name.Trim() is { Length: > 0 } t && !namen.Contains(t, StringComparer.OrdinalIgnoreCase)) namen.Add(t);
                }
                // "Properties" und Ähnliches darf nur das System lesen.
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return namen;
    }

    /// <summary>"Nvidia" oder "Amd" wie in <see cref="Einstellungen.RechnerEinstellungen.Grafikkarte"/>, null = keine, mit der HandBrake hier umgeht
    /// (Intel, virtuelle Adapter).</summary>
    public static string? Hersteller(string name) =>
        name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) || name.Contains("Quadro", StringComparison.OrdinalIgnoreCase) ? "Nvidia"
        : name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "Amd"
        : null;

    /// <summary>Offizielle Übersicht von NVIDIA, wie viele Encoder (NVENC) eine Karte hat.</summary>
    public const string NvidiaTabelle = "https://developer.nvidia.com/video-encode-and-decode-gpu-support-matrix-new";

    /// <summary>Für AMD gibt es keine solche Übersicht, dort heißen die Encoder VCN.</summary>
    public static string Suche(string name) => "https://www.google.com/search?q=" + Uri.EscapeDataString(
        $"{name} {(Hersteller(name) == "Amd" ? "VCN" : "NVENC")} encoder count");
}
