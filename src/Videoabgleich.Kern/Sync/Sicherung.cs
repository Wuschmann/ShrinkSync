using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Sync;

/// <param name="Zeit">null = nicht bekannt, zum Beispiel von Hand hineingelegt. Läuft dann nie ab.</param>
/// <param name="Pfad">relativ zum Sicherungsordner</param>
/// <param name="Urspruenglich">früherer Platz, relativ zur Bibliothek</param>
/// <param name="ErsetztDurch">was jetzt an ihrer Stelle liegt, relativ zur Bibliothek, oder leer</param>
public sealed record Gesichert(Seite Seite, string Pfad, string Urspruenglich, DateTime? Zeit, long Groesse, string ErsetztDurch, string Rechner);

/// <summary>Ersetzte Dateien kommen in <see cref="Pfade.Sicherungsordner"/> derselben Bibliothek, in derselben Ordnerstruktur.
/// Weil derselbe Datenträger gemeint ist, wird nur umbenannt, nicht kopiert.</summary>
public sealed class Sicherung(Pfade pfade, string rechner)
{
    private sealed record Posten(string Pfad, string Urspruenglich, DateTime Zeit, string ErsetztDurch, string Rechner);

    private string Verzeichnis(Seite s) => Path.Combine(pfade.Sicherung(s), "sicherungen.jsonl");

    /// <summary>Legt die Datei in die Sicherung und liefert ihren neuen vollen Pfad.</summary>
    public string Lege(Videodatei d, string ersetztDurch, DateTime? zeit = null)
    {
        var jetzt = zeit ?? DateTime.UtcNow;
        var ordner = Path.Combine(pfade.Sicherung(d.Seite), d.Ordner);
        Directory.CreateDirectory(ordner);
        var ziel = Path.Combine(ordner, d.Name);
        // Schon eine Sicherung mit diesem Namen: beide behalten, die jüngere trägt das Datum.
        for (var i = 1; File.Exists(ziel); i++)
            ziel = Path.Combine(ordner, $"{Path.GetFileNameWithoutExtension(d.Name)} [gesichert {jetzt.ToLocalTime():yyyy-MM-dd HHmm}{(i > 1 ? $" {i}" : "")}]{Path.GetExtension(d.Name)}");

        // Erst eintragen, dann verschieben: Fehlt der Eintrag, wüsste niemand das Datum.
        Trage(d.Seite, new(Path.GetRelativePath(pfade.Sicherung(d.Seite), ziel), d.RelativerPfad, jetzt, ersetztDurch, rechner));
        File.Move(pfade.Voll(d), ziel);
        return ziel;
    }

    private void Trage(Seite seite, Posten p)
    {
        // Mehrere Rechner schreiben in dieselbe Datei.
        for (var versuch = 1; ; versuch++)
            try
            {
                using var f = new FileStream(Verzeichnis(seite), FileMode.Append, FileAccess.Write, FileShare.Read);
                using var w = new StreamWriter(f);
                w.WriteLine(JsonDatei.Zeile(p));
                return;
            }
            catch (IOException) when (versuch < 20) { Thread.Sleep(100); }
    }

    /// <summary>Alle gesicherten Dateien aller Bibliotheken, älteste zuerst.</summary>
    /// <param name="nichtErreichbar">Bekommt die Seiten, deren Bibliothek gerade nicht antwortet, etwa ein NAS im Ruhezustand. Ihre Sicherungen
    /// fehlen dann in der Liste, und das soll man sehen. Fehlt nur der Sicherungsordner, gibt es dort einfach noch keine.</param>
    public IReadOnlyList<Gesichert> Liste(ICollection<Seite>? nichtErreichbar = null)
    {
        var liste = new List<Gesichert>();
        foreach (var s in pfade.Seiten)
        {
            if (!Directory.Exists(pfade.Wurzel(s)))
            {
                nichtErreichbar?.Add(s);
                continue;
            }
            var wurzel = new DirectoryInfo(pfade.Sicherung(s));
            if (!wurzel.Exists) continue;
            var bekannt = new Dictionary<string, Posten>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(Verzeichnis(s)))
            {
                using var f = new StreamReader(new FileStream(Verzeichnis(s), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                while (f.ReadLine() is { } zeile)
                    if (JsonDatei.AusZeile<Posten>(zeile) is { } p) bekannt[p.Pfad] = p;
            }
            foreach (var d in wurzel.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                if (d.FullName.Equals(Verzeichnis(s), StringComparison.OrdinalIgnoreCase)) continue;
                var pfad = Path.GetRelativePath(wurzel.FullName, d.FullName);
                var p = bekannt.GetValueOrDefault(pfad);
                liste.Add(new(s, pfad, p?.Urspruenglich ?? pfad, p?.Zeit, d.Length, p?.ErsetztDurch ?? "", p?.Rechner ?? ""));
            }
        }
        return [.. liste.OrderBy(g => g.Zeit ?? DateTime.MaxValue).ThenBy(g => g.Pfad)];
    }

    public string Voll(Gesichert g) => Path.Combine(pfade.Sicherung(g.Seite), g.Pfad);

    /// <summary>Löscht endgültig. Nur nach ausdrücklicher Bestätigung aufrufen.</summary>
    public void Loesche(Gesichert g)
    {
        var pfad = Path.GetFullPath(Voll(g));
        var wurzel = Path.GetFullPath(pfade.Sicherung(g.Seite)) + '\\';
        if (!pfad.StartsWith(wurzel, StringComparison.OrdinalIgnoreCase)) throw new SyncFehler(L($"Not in the backup: {pfad}", $"Liegt nicht in der Sicherung: {pfad}"));
        MussDaSein(g);
        File.Delete(pfad);
        // Leere Unterordner der Sicherung mit aufräumen.
        for (var o = Path.GetDirectoryName(pfad)!; o.Length >= wurzel.Length && !Directory.EnumerateFileSystemEntries(o).Any(); o = Path.GetDirectoryName(o)!)
            Directory.Delete(o);
    }

    /// <summary>Die Liste kann veraltet sein, etwa weil ein anderer Rechner die Datei schon zurückgeholt hat.</summary>
    private void MussDaSein(Gesichert g)
    {
        if (!File.Exists(Voll(g))) throw new SyncFehler(L($"No longer in the backup: {g.Pfad}", $"Liegt nicht mehr in der Sicherung: {g.Pfad}"));
    }

    /// <summary>Holt eine Datei an ihren früheren Platz zurück. Was sie ersetzt hat, kommt dafür in die Sicherung.</summary>
    public void StelleWiederHer(Gesichert g)
    {
        // Vor allem anderen: Sonst wandert die heutige Datei in die Sicherung, und an ihrem Platz bleibt eine Lücke.
        MussDaSein(g);
        var ziel = Path.Combine(pfade.Wurzel(g.Seite), g.Urspruenglich);
        var platzhalter = g.ErsetztDurch.Length > 0 ? g.ErsetztDurch : g.Urspruenglich;
        if (File.Exists(ziel) && !platzhalter.Equals(g.Urspruenglich, StringComparison.OrdinalIgnoreCase))
            throw new SyncFehler(L($"Another file is already at the former place: {g.Urspruenglich}", $"Am früheren Platz liegt schon eine andere Datei: {g.Urspruenglich}"));
        if (File.Exists(Path.Combine(pfade.Wurzel(g.Seite), platzhalter)))
            Lege(new() { Seite = g.Seite, Ordner = Path.GetDirectoryName(platzhalter) ?? "", Name = Path.GetFileName(platzhalter), Groesse = 0 }, g.Urspruenglich);
        Directory.CreateDirectory(Path.GetDirectoryName(ziel)!);
        File.Move(Voll(g), ziel);
    }
}
