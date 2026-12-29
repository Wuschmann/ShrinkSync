using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Abgleich;

/// <summary>Zu welchen Tonspuren fehlt ein Untertitel in derselben Sprache? Nur ein Hinweis: Er ist kein Befund und ändert
/// weder die Einordnung noch die geplante Aktion. Untertitel als eigene Dateien kennt die Prüfung nicht.</summary>
public static class Untertitelpruefung
{
    /// <returns>Namen der Sprachen, leer = nichts fehlt oder es lässt sich nicht sagen.</returns>
    public static IReadOnlyList<string> Fehlende(MedienInfo? info, GemeinsameEinstellungen regeln)
    {
        if (info is not { Lesbar: true, IstEigeneAufnahme: false }) return [];
        var ausnahmen = regeln.UntertitelAusnahmen.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Sprache.Normal);
        var volle = info.Untertitel.Where(u => IstVoll(u, info)).ToList();
        // Kann einer davon der gesuchte sein, lieber keinen Hinweis als einen falschen.
        if (volle.Any(u => !Sprache.IstBekannt(u.Sprache))) return [];
        return [.. info.Audio.Where(a => Sprache.IstBekannt(a.Sprache) && !IstKommentar(a.Titel)).Select(a => Sprache.Normal(a.Sprache)).Distinct()
            .Except(ausnahmen).Except(volle.Select(u => Sprache.Normal(u.Sprache))).Select(Sprache.Name)];
    }

    /// <summary>"Forced" übersetzt nur einzelne Stellen. HandBrake setzt das Kennzeichen aber auch bei vollständigen Spuren, die Default
    /// sind, und in älteren Ergebnissen blieb es so stehen. In konvertierten Dateien zählt eine solche Spur deshalb als vollständig.</summary>
    private static bool IstVoll(UntertitelSpur u, MedienInfo info) =>
        !u.Titel.Contains("forced", StringComparison.OrdinalIgnoreCase) && !u.Titel.Contains("erzwungen", StringComparison.OrdinalIgnoreCase) && !IstKommentar(u.Titel) &&
        (!u.Forced || (u.Default && info.Cv("CV_VERSION").Length > 0));

    private static bool IstKommentar(string titel) =>
        titel.Contains("kommentar", StringComparison.OrdinalIgnoreCase) || titel.Contains("commentary", StringComparison.OrdinalIgnoreCase);
}
