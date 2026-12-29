using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Konvertierung;

/// <summary>Wie ein fertiger HandBrake-Lauf bewertet wird.</summary>
public static class Ergebnisregeln
{
    /// <summary>Eine kleinere Zieldatei ist praktisch immer ein Fehlschlag.</summary>
    private const long Mindestgroesse = 64 * 1024;

    public static bool Gelungen(int exitcode, long groesse) => exitcode == 0 && groesse > Mindestgroesse;

    /// <summary>Scheitert der Lauf sofort und ohne brauchbares Ergebnis, liegt es wahrscheinlich an den
    /// Zusatzoptionen: Nicht jede HandBrake-Version nimmt jede an. Dann einmal ohne sie wiederholen.</summary>
    public static bool OhneZusatzWiederholen(int exitcode, long groesse, EncoderWahl wahl, TimeSpan dauer) =>
        exitcode != 0 && groesse <= Mindestgroesse && wahl.Zusatz.Length > 0 && dauer.TotalSeconds < 120;

    /// <summary>Größenwächter: Ab dieser Größe wird das Ergebnis verworfen.</summary>
    public static double Groessengrenze(long quelle, GemeinsameEinstellungen regeln) => Groessengrenze(quelle, regeln.MindestersparnisProzent);

    /// <summary>Bei 0 % darf das Ergebnis nur nicht größer werden als das Original. Sonst könnte ein größeres
    /// Ergebnis das Original ersetzen.</summary>
    public static double Groessengrenze(long quelle, double mindestersparnisProzent) => quelle * (1 - Math.Max(0, mindestersparnisProzent) / 100.0);

    public static bool ZuWenigErsparnis(long quelle, long ergebnis, GemeinsameEinstellungen regeln) => ZuWenigErsparnis(quelle, ergebnis, regeln.MindestersparnisProzent);
    public static bool ZuWenigErsparnis(long quelle, long ergebnis, double mindestersparnisProzent) => ergebnis > Groessengrenze(quelle, mindestersparnisProzent);

    /// <summary>Erlaubt ist der größere der beiden Toleranzwerte.</summary>
    public static bool LaufzeitWeichtAb(double quelleSek, double ergebnisSek, GemeinsameEinstellungen regeln) =>
        quelleSek > 0 && Math.Abs(ergebnisSek - quelleSek) >
            Math.Max(regeln.LaufzeitToleranzSek, quelleSek * regeln.LaufzeitToleranzProzent / 100.0);

    /// <summary>Namenszusatz der fertigen Datei. Eine abweichende Laufzeit wiegt schwerer als die
    /// fehlende Markierung. Die Datei wird in keinem Fall gelöscht.</summary>
    public static string Zusatz(bool laufzeitWeichtAb, bool markiert) =>
        laufzeitWeichtAb ? Namenszusatz.Pruefen : markiert ? "" : Namenszusatz.Ungetaggt;
}
