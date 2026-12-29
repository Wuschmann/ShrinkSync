using System.Text;
using Videoabgleich.Kern.Einstellungen;

namespace Videoabgleich.Kern.Sync;

/// <summary>Schreibt jeden Vorgang sofort als CSV-Zeile mit. So steht auch nach einem Absturz fest, was schon
/// erledigt war. Ziel ist die Bibliothek D1, damit die Protokolle aller Rechner beisammen liegen. Ist sie gerade
/// nicht erreichbar oder die Datei in Excel offen, bleiben die Zeilen auf diesem Rechner und werden beim nächsten
/// Mal nachgetragen.</summary>
/// <param name="lokal">Zwischenablage auf diesem Rechner</param>
public sealed class Protokoll(Pfade pfade, string lokal, string rechner)
{
    private static readonly UTF8Encoding Utf8MitBom = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly string Kopf = Csv("Time", "Result", "Action", "File", "Bytes", "Seconds", "Message");
    private const string HandBrake = "handbrake";
    private readonly Lock _sperre = new();

    /// <summary>Wo zuletzt geschrieben wurde: auf D1, sonst auf diesem Rechner.</summary>
    public string Ordner => pfade.D1.Length > 0 && Directory.Exists(pfade.Protokolle) ? pfade.Protokolle : lokal;

    public void Schreibe(string ergebnis, string aktion, string datei, long bytes, TimeSpan dauer, string meldung = "")
    {
        // Je Rechner und Tag eine Datei, sonst schrieben mehrere Rechner in dieselbe.
        var name = $"Log_{DateTime.Now:yyyy-MM-dd}_{rechner}.csv";
        string[] zeile = [Csv($"{DateTime.Now:s}", ergebnis, aktion, datei, $"{bytes}", $"{dauer.TotalSeconds:0.0}", meldung)];
        AufD1SonstHier(ordner => Haenge(Path.Combine(ordner, name), zeile));
    }

    /// <summary>Ergebnis und Aktion stehen englisch im Protokoll, auch bei deutscher Oberfläche. Ältere Zeilen sind deutsch.</summary>
    public static string Wort(Enum wert) => $"{wert}" switch
    {
        "Ersetzt" => "Replaced", "Bereitgelegt" => "Ready", "Verworfen" => "Discarded", "Fehlgeschlagen" => "Failed",
        "Fertig" => "Done", "Fehler" => "Error", "Abgebrochen" => "Cancelled", "Wartet" => "Waiting", "Laeuft" => "Running",
        "Keine" => "None", "Konvertieren" => "Convert", "NachD1Kopieren" => "CopyToD1", "NachD2Kopieren" => "CopyToD2",
        "D1Ersetzen" => "ReplaceD1", "D2Ersetzen" => "ReplaceD2", "AufD2Verschieben" => "MoveOnD2", "BeideKopieren" => "CopyBoth",
        "Vermerken" => "Note", "Auslassen" => "Skip", "ErgebnisUebernehmen" => "TakeResult", "ErgebnisVerwerfen" => "DiscardResult",
        "Nachmarkieren" => "MarkAfterwards", "Entscheiden" => "Decide",
        var w => w,
    };

    /// <summary>Ein unerwarteter Fehler der App. Bleibt auf diesem Rechner: Vielleicht ist gerade die Bibliothek das Problem.</summary>
    /// <returns>Pfad der Datei, null = ließ sich nicht schreiben</returns>
    public static string? SchreibeAbsturz(string ordner, Exception fehler)
    {
        try
        {
            Directory.CreateDirectory(ordner);
            var pfad = Path.Combine(ordner, $"Absturz_{DateTime.Now:yyyy-MM-dd_HHmmss}.txt");
            File.AppendAllText(pfad, $"{Programm.Name} {Programm.Version}, {DateTime.Now:s}\n{System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n\n{fehler}\n\n");
            return pfad;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Ausgabe von HandBrake zu einer Konvertierung.</summary>
    public void SchreibeLog(string schluessel, string text)
    {
        var name = Path.Combine(HandBrake, $"{DateTime.Now:yyyyMMdd-HHmmss}_{schluessel}_{rechner}.log");
        AufD1SonstHier(ordner =>
        {
            Directory.CreateDirectory(Path.Combine(ordner, HandBrake));
            File.WriteAllText(Path.Combine(ordner, name), text);
        });
    }

    private void AufD1SonstHier(Action<string> schreibe)
    {
        lock (_sperre)
        {
            try
            {
                // Fehlt die Bibliothek selbst, darf hier kein neuer Ordner an ihrer Stelle entstehen.
                if (pfade.D1.Length > 0 && Directory.Exists(pfade.D1))
                {
                    TrageNach();
                    schreibe(pfade.Protokolle);
                    return;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* dann eben hier */ }
            try { schreibe(lokal); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Das Protokoll hält die Arbeit nicht auf. */ }
        }
    }

    private void TrageNach()
    {
        if (!Directory.Exists(lokal)) return;
        foreach (var datei in Directory.EnumerateFiles(lokal, "*.csv").Order().ToList())
        {
            // Fehlt der Rechner im Namen, kommt er dazu, damit sich die Rechner auf D1 nicht in die Quere kommen.
            var stamm = Path.GetFileNameWithoutExtension(datei);
            Haenge(Path.Combine(pfade.Protokolle, stamm.EndsWith("_" + rechner) ? $"{stamm}.csv" : $"{stamm}_{rechner}.csv"), File.ReadAllLines(datei).Skip(1));
            File.Delete(datei);
        }
        if (!Directory.Exists(Path.Combine(lokal, HandBrake))) return;
        foreach (var datei in Directory.EnumerateFiles(Path.Combine(lokal, HandBrake), "*.log").ToList())
        {
            Directory.CreateDirectory(Path.Combine(pfade.Protokolle, HandBrake));
            File.Move(datei, Path.Combine(pfade.Protokolle, HandBrake, Path.GetFileName(datei)), overwrite: true);
        }
    }

    private static void Haenge(string pfad, IEnumerable<string> zeilen)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(pfad)!);
        var neu = !File.Exists(pfad);
        using var w = new StreamWriter(pfad, append: true, Utf8MitBom);
        if (neu) w.WriteLine(Kopf);
        foreach (var z in zeilen) w.WriteLine(z);
    }

    /// <summary>Semikolon und Anführungszeichen wie für Excel. Ein Vorgang bleibt eine Zeile.</summary>
    public static string Csv(params IEnumerable<string> felder) =>
        string.Join(';', felder.Select(f => $"\"{f.Replace("\"", "\"\"").ReplaceLineEndings(" ")}\""));
}
