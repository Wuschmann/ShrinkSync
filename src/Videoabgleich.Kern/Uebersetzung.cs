using System.Globalization;

namespace Videoabgleich.Kern;

/// <summary>Oberfläche in Englisch und Deutsch. Jeder Text steht als Paar an seiner Stelle, Englisch zuerst: L("Delete", "Löschen").
/// Gewählt wird einmal beim Start, ein Wechsel gilt nach einem Neustart. Was in Dateien landet (Tags, Vermerke, Protokolle,
/// Aufträge), ist immer englisch und geht nicht über L. Ältere Dateien können deutsche Einträge haben, das muss die App lesen.</summary>
public static class Uebersetzung
{
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    public static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    public static bool Deutsch { get; private set; }
    /// <summary>Schon festgelegt, etwa von einem Test. Dann gilt die Einstellung nicht.</summary>
    public static bool Gewaehlt { get; private set; }
    /// <summary>Zahlen und Datumsangaben folgen der Sprache, damit Text und Zahl zusammenpassen.</summary>
    public static CultureInfo Kultur => Deutsch ? De : En;

    /// <param name="einstellung">"de", "en" oder leer für die Sprache von Windows</param>
    public static void Waehle(string einstellung)
    {
        Deutsch = einstellung switch { "de" => true, "en" => false, _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" };
        Gewaehlt = true;
    }

    public static string L(string en, string de) => Deutsch ? de : en;

    /// <summary>"28.12.2026 16:14" oder "2026-12-28 16:14"</summary>
    public static string Zeitpunkt(DateTime lokal) => lokal.ToString(Deutsch ? "dd.MM.yyyy HH:mm" : "yyyy-MM-dd HH:mm", Kultur);
    public static string Datum(DateOnly tag) => Datum(tag.ToDateTime(TimeOnly.MinValue));
    public static string Datum(DateTime lokal) => lokal.ToString(Deutsch ? "dd.MM.yyyy" : "yyyy-MM-dd", Kultur);
}
