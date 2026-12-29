using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Abgleich;

/// <summary>Rückt die Schätzung mit dem zurecht, was bei den fertigen Dateien dieser Bibliothek wirklich herauskam. Gespeichert
/// wird nichts: Stufe, Bildmaß, Laufzeit und Größe trägt jede konvertierte Datei selbst.
/// Gelernt wird ein Faktor auf die errechnete Größe, kein Mittelwert der Ersparnis. Die hängt vor allem vom Original ab.
/// Die Schätzung ändert nur die Anzeige, nie, was konvertiert wird.</summary>
public sealed class Erfahrung
{
    /// <summary>Mit weniger Dateien bestimmt ein einzelner Ausreißer das Ergebnis.</summary>
    public const int Mindestens = 10;

    private readonly GemeinsameEinstellungen _regeln;
    private readonly Dictionary<(string Stufe, bool? Uhd), (int Dateien, double Faktor)> _werte = [];

    public Erfahrung(IEnumerable<Eintrag> eintraege, GemeinsameEinstellungen regeln)
    {
        _regeln = regeln;
        var proben = new List<(string Stufe, bool Uhd, double Ist, double Errechnet)>();
        foreach (var e in eintraege)
        {
            // Dieselbe Datei auf D1 und D2 zählt einmal.
            if (new[] { e.D1, e.D2 }.FirstOrDefault(d => d is { IstKonvertiert: true, Info.Video: not null }) is not { Info: { } info } d) continue;
            // Nachträglich markierte Dateien kennen ihre Stufe nicht.
            if (regeln.Qualitaetsstufen.FirstOrDefault(s => s.Name.Equals(info.Cv("CV_QUALITAET"), StringComparison.OrdinalIgnoreCase)) is not { } stufe) continue;
            if (Ersparnis.Errechnet(info, stufe.ErwarteteBpp) is > 0 and var errechnet) proben.Add((stufe.Name, IstUhd(info), d.Groesse, errechnet));
        }
        // null = alle Bildgrößen zusammen, solange es für eine allein nicht reicht
        foreach (var g in proben.GroupBy(p => (p.Stufe, Uhd: (bool?)p.Uhd)).Concat(proben.GroupBy(p => (p.Stufe, Uhd: (bool?)null))))
            if (g.Count() >= Mindestens) _werte[g.Key] = (g.Count(), g.Sum(p => p.Ist) / g.Sum(p => p.Errechnet));
    }

    /// <returns>Eingesparte Bytes mit der aktiven Stufe, null = nicht zu schätzen</returns>
    public long? Schaetze(MedienInfo? info, long groesse)
    {
        var stufe = _regeln.AktiveStufe;
        if (Ersparnis.Errechnet(info, stufe.ErwarteteBpp) is not { } errechnet) return null;
        return _werte.TryGetValue((stufe.Name, IstUhd(info!)), out var w) || _werte.TryGetValue((stufe.Name, null), out w)
            ? (long)Math.Max(0, groesse - errechnet * w.Faktor) : Ersparnis.Vorsichtig(info, groesse, stufe.ErwarteteBpp);
    }

    /// <summary>Worauf die Schätzung beruht, für den Benutzer.</summary>
    public string Herkunft => _werte.TryGetValue((_regeln.AktiveStufe.Name, null), out var w)
        ? L($"Estimated from the results of {w.Dateien} files already converted here with the {_regeln.AktiveStufe.Name} level.", $"Geschätzt nach den Ergebnissen von {w.Dateien} Dateien, die hier schon mit der Stufe {_regeln.AktiveStufe.Name} konvertiert sind.")
        : L($"Cautious estimate. Once {Mindestens} files are converted with the {_regeln.AktiveStufe.Name} level, the estimate follows their results.", $"Vorsichtig geschätzt. Sind {Mindestens} Dateien mit der Stufe {_regeln.AktiveStufe.Name} konvertiert, richtet sich die Schätzung nach deren Ergebnissen.");

    private bool IstUhd(MedienInfo info) => info.Video!.LangeSeite >= _regeln.UhdAbBreite;
}
