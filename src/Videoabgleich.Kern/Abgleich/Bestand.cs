using System.Text.RegularExpressions;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Abgleich;

public sealed record NichtLesbar(Seite Seite, string Ordner, string Grund);

/// <summary>Alle Videodateien beider Bibliotheken. Wird einmal eingelesen und danach von der App
/// selbst fortgeschrieben, wenn sie Dateien kopiert, ersetzt oder konvertiert.</summary>
public sealed partial class Bestand
{
    private readonly Lock _sperre = new();

    private readonly Dictionary<string, Videodatei> _d1 = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Videodatei> _d2 = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Videodatei> _ergebnisse = new(StringComparer.OrdinalIgnoreCase);

    public Bestand(IEnumerable<Videodatei> dateien, IReadOnlyList<NichtLesbar> nichtLesbar, DateTime eingelesen)
    {
        (NichtLesbar, Eingelesen) = (nichtLesbar, eingelesen);
        foreach (var d in dateien) Liste(d)[d.RelativerPfad] = d;
    }

    /// <summary>Beginn des Einlesens. Nicht der Zeitpunkt des Speicherns, sonst gälten ältere fertige
    /// Ergebnisse als überholt.</summary>
    public DateTime Eingelesen { get; }
    public IReadOnlyList<NichtLesbar> NichtLesbar { get; }
    /// <summary>Zählt jede Änderung nach dem Einlesen.</summary>
    public int Stand { get { lock (_sperre) return _verlauf.Count; } }
    private readonly List<(bool Setzen, Videodatei Datei)> _verlauf = [];

    /// <summary>Ergebnisse sind die fertigen Dateien, die auf den Benutzer warten.</summary>
    public (Videodatei[] D1, Videodatei[] D2, Videodatei[] Ergebnisse) Abbild()
    {
        lock (_sperre) return ([.. _d1.Values], [.. _d2.Values], [.. _ergebnisse.Values]);
    }

    public void Setze(Videodatei d) { lock (_sperre) { _verlauf.Add((true, d)); Liste(d)[d.RelativerPfad] = d; } }
    public void Entferne(Videodatei d) { lock (_sperre) { _verlauf.Add((false, d)); Liste(d).Remove(d.RelativerPfad); } }

    /// <summary>Übernimmt, was sich im bisherigen Bestand geändert hat, während dieser eingelesen wurde.</summary>
    public void HoleNach(Bestand bisher, int abStand)
    {
        (bool Setzen, Videodatei D)[] neu;
        lock (bisher._sperre) neu = [.. bisher._verlauf.Skip(abStand)];
        foreach (var (setzen, d) in neu) if (setzen) Setze(d); else Entferne(d);
    }

    /// <summary>Liest einen einzelnen Ordner neu ein, zum Beispiel wenn ein anderer Rechner darin gearbeitet hat.</summary>
    public void LiesOrdnerNeu(Pfade pfade, GemeinsameEinstellungen regeln, Seite seite, string ordner)
    {
        if (!pfade.Seiten.Contains(seite)) return;
        var verzeichnis = new DirectoryInfo(Path.Combine(pfade.Wurzel(seite), ordner));
        var da = !verzeichnis.Exists ? [] : verzeichnis.EnumerateFiles()
            .Where(f => !f.Attributes.HasFlag(FileAttributes.Hidden) && regeln.Dateiendungen.Contains(f.Extension, StringComparer.OrdinalIgnoreCase))
            .Select(f => Aus(f, seite, ordner)).ToDictionary(d => d.RelativerPfad, StringComparer.OrdinalIgnoreCase);
        var (d1, d2, ergebnisse) = Abbild();
        foreach (var alt in d1.Concat(d2).Concat(ergebnisse).Where(d => d.Seite == seite && d.Ordner.Equals(ordner, StringComparison.OrdinalIgnoreCase)))
            if (!da.Remove(alt.RelativerPfad, out var neu)) Entferne(alt);
            else if (neu.Groesse != alt.Groesse || neu.GeaendertUtc != alt.GeaendertUtc) Setze(neu);
        foreach (var neu in da.Values) Setze(neu);
    }

    internal static Videodatei Aus(FileInfo f, Seite seite, string ordner) =>
        new() { Seite = seite, Ordner = ordner, Name = f.Name, Groesse = f.Length, GeaendertUtc = f.LastWriteTimeUtc };

    /// <summary>Ergänzt die gelesenen Angaben, ohne als Änderung zu zählen.</summary>
    internal void MerkeInfo(Videodatei d)
    {
        lock (_sperre)
            if (Liste(d).TryGetValue(d.RelativerPfad, out var da) && da.Groesse == d.Groesse) Liste(d)[d.RelativerPfad] = d;
    }

    // Ergebnisse tragen Seite D1 und den Ergebnisordner im Pfad.
    private Dictionary<string, Videodatei> Liste(Videodatei d) =>
        d.Seite == Seite.D2 ? _d2 : IstUnter(d.Ordner, Pfade.Ergebnisordner) ? _ergebnisse : _d1;

    public static bool IstUnter(string ordner, string oben) =>
        ordner.StartsWith(oben, StringComparison.OrdinalIgnoreCase) && (ordner.Length == oben.Length || ordner[oben.Length] == '\\');

    /// <summary>Liest nur Verzeichnisse, öffnet keine Datei.</summary>
    /// <exception cref="IOException">Eine Bibliothek ist nicht erreichbar.</exception>
    public static Bestand Lies(Pfade pfade, GemeinsameEinstellungen regeln, Action<int>? gefunden = null, CancellationToken abbruch = default)
    {
        var beginn = DateTime.UtcNow;
        pfade.Pruefe();
        if (pfade.HatD2)
        {
            var (a, b) = (Path.GetFullPath(pfade.D1), Path.GetFullPath(pfade.D2));
            if (IstUnter(a, b) || IstUnter(b, a)) throw new IOException(L("D1 and D2 must not lie inside each other.", "D1 und D2 dürfen nicht ineinander liegen."));
        }

        var endungen = regeln.Dateiendungen.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var system = regeln.Systemordner.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var anzahl = 0;
        var nichtLesbar = new List<NichtLesbar>();

        var d2 = pfade.HatD2 ? Task.Run(() => Durchsuche(Seite.D2, "", regeln.Ausgeschlossen), abbruch) : Task.FromResult<List<Videodatei>>([]);
        var d1 = Durchsuche(Seite.D1, "", regeln.Ausgeschlossen);
        if (Directory.Exists(pfade.Ergebnisse)) d1.AddRange(Durchsuche(Seite.D1, Pfade.Ergebnisordner, []));
        return new(d1.Concat(d2.GetAwaiter().GetResult()), nichtLesbar, beginn);

        List<Videodatei> Durchsuche(Seite seite, string oben, HashSet<string> ausgeschlossen)
        {
            var liste = new List<Videodatei>();
            var offen = new Stack<string>([oben]);
            while (offen.TryPop(out var ordner))
            {
                abbruch.ThrowIfCancellationRequested();
                try
                {
                    foreach (var e in new DirectoryInfo(Path.Combine(pfade.Wurzel(seite), ordner)).EnumerateFileSystemInfos())
                    {

                        if (e.Attributes.HasFlag(FileAttributes.Hidden)) continue;
                        if (e is FileInfo f)
                        {
                            if (!endungen.Contains(f.Extension)) continue;
                            liste.Add(Aus(f, seite, ordner));
                            if (Interlocked.Increment(ref anzahl) is var n && n % 25 == 0) gefunden?.Invoke(n);
                        }
                        else if (!system.Contains(e.Name) && !(ordner == oben && ausgeschlossen.Contains(e.Name)))
                        {
                            var rel = Path.Combine(ordner, e.Name);
                            // Verknüpfungen könnten im Kreis führen.
                            if (e.LinkTarget is null) offen.Push(rel);
                            else Melde(new(seite, rel, L("Link, not followed", "Verknüpfung, wird nicht verfolgt")));
                        }
                    }
                }
                catch (Exception e) when (ordner.Length > 0 && e is IOException or UnauthorizedAccessException)
                {
                    Melde(new(seite, ordner, e.Message));
                }
            }
            return liste;
        }

        void Melde(NichtLesbar n) { lock (nichtLesbar) nichtLesbar.Add(n); }
    }

    /// <summary>Vergleichsname: ohne Endung und ohne die Zusätze des Konverters
    /// ("Name [Schlüssel] [pruefen].mkv"), klein geschrieben.</summary>
    public static string Vergleichsname(string dateiname) =>
        Zusaetze().Replace(Path.GetFileNameWithoutExtension(dateiname), "").Trim().ToLowerInvariant();

    [GeneratedRegex(@"(\s\[(?:pruefen|ungetaggt|[0-9a-f]{12})\])+$", RegexOptions.IgnoreCase)]
    private static partial Regex Zusaetze();
}
