using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Abgleich;

public static class Ersparnis
{
    /// <summary>Die Rechnung ist zu optimistisch: Der Ton fehlt darin. Um so viel kleiner wird die Ersparnis angesetzt, solange
    /// es noch keine eigenen Ergebnisse gibt, siehe <see cref="Erfahrung"/>.</summary>
    private const double Abschlag = 0.3;

    /// <summary>Erwartete Bits pro Pixel x Pixelrate x Laufzeit.
    /// Nur eine Hausnummer, Filmkorn und Bewegung verschieben sie deutlich.</summary>
    public static double? Errechnet(MedienInfo? info, double erwarteteBpp) =>
        info is { DauerSek: > 0 } && Pixelrate(info) is > 0 and var pixelrate ? erwarteteBpp * pixelrate * info.DauerSek / 8.0 : null;

    public static double? ErwarteteGroesse(MedienInfo? info, long groesse, double erwarteteBpp) =>
        Errechnet(info, erwarteteBpp) is { } e ? Math.Min(groesse, e) : null;

    /// <summary>Ersparnis ohne eigene Erfahrungswerte.</summary>
    public static long? Vorsichtig(MedienInfo? info, long groesse, double erwarteteBpp) =>
        ErwarteteGroesse(info, groesse, erwarteteBpp) is { } erwartet ? (long)((groesse - erwartet) * (1 - Abschlag)) : null;

    /// <summary>0 = nicht messbar. Fehlt die Bitrate der Videospur, zählt die der ganzen Datei.
    /// Das überschätzt leicht, reicht für eine Schwelle aber aus.</summary>
    public static double BitsProPixel(MedienInfo info, long groesse)
    {
        var bitrate = info.Video?.Bitrate ?? 0;
        if (bitrate <= 0) bitrate = info.Bitrate;
        if (bitrate <= 0 && info.DauerSek > 0) bitrate = groesse * 8.0 / info.DauerSek;
        return Pixelrate(info) is > 0 and var pixelrate && bitrate > 0 ? bitrate / pixelrate : 0;
    }

    private static double Pixelrate(MedienInfo info) =>
        info.Video is { } v ? (double)v.Breite * v.Hoehe * v.Fps : 0;
}
