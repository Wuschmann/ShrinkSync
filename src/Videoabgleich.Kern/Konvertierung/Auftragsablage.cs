using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Konvertierung;

public static class Auftragsschluessel
{
    /// <summary>Aus Ordner, Name und Größe. Bewusst ohne den vollen Pfad: Auf einem
    /// anderen Rechner kann dieselbe Bibliothek einen anderen Laufwerksbuchstaben haben.</summary>
    public static string Von(Videodatei d) => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(
        $"{d.Ordner.ToLowerInvariant()}|{d.Name.ToLowerInvariant()}|{d.Groesse}")))[..12];
}

/// <summary>Ein Konvertierauftrag, gültig für alle Rechner.</summary>
public sealed record Auftrag
{
    public required string Schluessel { get; init; }
    /// <summary>Die Datei, aus der konvertiert wird, samt gelesener Angaben.</summary>
    public required Videodatei Quelle { get; init; }
    /// <summary>Was das Ergebnis auf D1 und D2 ersetzen soll. null = dort liegt noch nichts.</summary>
    public Videodatei? D1 { get; init; }
    public Videodatei? D2 { get; init; }
    /// <summary>Eingestellt von einem Rechner ohne D2: Das Ergebnis kommt nur nach D1. Fehlt die Angabe, gilt beides.</summary>
    public bool NurD1 { get; init; }
    /// <summary>Früheres Ergebnis, das durch dieses überholt wird.</summary>
    public Videodatei? AltesErgebnis { get; init; }
    /// <summary>Ordner des Ergebnisses, D1 gibt ihn vor.</summary>
    public required string Ordner { get; init; }
    public required string Stufe { get; init; }
    public DateTime Erstellt { get; init; }
    /// <summary>Mit welcher Auswertung die Quelle gelesen wurde. Ältere werden vor dem Konvertieren neu gelesen.</summary>
    public int Lesefassung { get; init; }
    /// <summary>Kleinere Zahlen zuerst, sonst nach Größe.</summary>
    public long Rang { get; init; }
    public int Versuche { get; init; }
    public string LetzterFehler { get; init; } = "";
    /// <summary>Mit "Trotzdem konvertieren" gewählt: Das Ergebnis darf nur nicht größer werden als das Original.</summary>
    public bool OhneMindestersparnis { get; init; }

    /// <summary>Ab welcher Größe das Ergebnis verworfen wird, in Prozent Ersparnis.</summary>
    public double Mindestersparnis(GemeinsameEinstellungen regeln) => OhneMindestersparnis ? 0 : regeln.MindestersparnisProzent;

    /// <param name="e">Muss eine nicht konvertierte, lesbare Datei enthalten.</param>
    /// <param name="ausdruecklich">Vom Benutzer gegen den Plan gewählt, siehe <see cref="OhneMindestersparnis"/>.</param>
    public static Auftrag Aus(Eintrag e, GemeinsameEinstellungen regeln, bool ausdruecklich = false)
    {
        var quelle = e.Original is { Info.Video: not null } q ? q : throw new ArgumentException(L("No readable source", "Keine lesbare Quelle"), nameof(e));
        return new()
        {
            Schluessel = Auftragsschluessel.Von(quelle), Quelle = quelle, D1 = e.D1, D2 = e.D2, AltesErgebnis = e.Ergebnis,
            NurD1 = e.EineBibliothek, Ordner = e.Ordner, Stufe = regeln.AktiveStufe.Name, Erstellt = DateTime.UtcNow, Lesefassung = Medien.InfoSpeicher.Version,
            OhneMindestersparnis = ausdruecklich,
        };
    }
}

public enum Ausgang { Ersetzt, Bereitgelegt, Verworfen, Fehlgeschlagen }

public sealed record Erledigt(DateTime Zeit, string Schluessel, string Name, string Ordner, string Rechner, string Stufe, Ausgang Ausgang,
    long VorherBytes, long NachherBytes, double Minuten, string Encoder, string Hinweis)
{
    /// <summary>Ordner auf D2, falls er von dem auf D1 abwich.</summary>
    public string? OrdnerD2 { get; init; }
    /// <summary>Bei Verworfen: die Mindestersparnis, die nicht erreicht wurde. null = nicht vermerkt, dann gilt die Vorgabe.</summary>
    public double? Mindestersparnis { get; init; }
    /// <summary>Bei Verworfen: Einstellungen und Ergebnis, wie sie auch im Prüfvermerk stehen.</summary>
    public Versuch? Versuch { get; init; }
    /// <summary>Was das Ersetzen eingespart hat, 0 = nichts ersetzt.</summary>
    public long Gespart => Ausgang == Ausgang.Ersetzt ? Math.Max(0, VorherBytes - NachherBytes) : 0;
    /// <summary>null = nicht gemessen</summary>
    public Bildqualitaet? Bildqualitaet { get; init; }
    /// <summary>Sollte gemessen werden, ging aber nicht, zum Beispiel bei HDR.</summary>
    public bool NichtMessbar { get; init; }
}

/// <summary>Stand eines Platzes, für die eigene Anzeige und die anderen Rechner.</summary>
public sealed record Platzstand(string Bezeichnung, string Datei, string Ordner, string Phase, double Prozent, string Tempo, string Rest)
{
    public string Schluessel { get; init; } = "";
}
public sealed record Rechnerstand(string Rechner, DateTime Aktualisiert, bool HaeltAn, IReadOnlyList<Platzstand> Plaetze);

public sealed record Reservierung(string Schluessel, string Rechner, string Kennung, DateTime Lebenszeichen);

/// <summary>Gemeinsame Auftragsliste unter ShrinkSync\Jobs auf D1. Alle Rechner arbeiten dieselbe Liste ab und
/// verständigen sich nur über Dateien, eine .claim je reserviertem Auftrag.</summary>
public sealed class Auftragsablage(string ordner, string rechner, TimeSpan? zeitlimit = null)
{
    private static readonly TimeSpan RechnerSichtbar = TimeSpan.FromMinutes(5);
    private readonly TimeSpan _zeitlimit = zeitlimit ?? TimeSpan.FromMinutes(45);
    private readonly Dictionary<string, (DateTime Stand, object? Inhalt)> _speicher = new(StringComparer.OrdinalIgnoreCase);

    public string Ordner { get; } = ordner;
    public string Rechner { get; } = rechner;

    private string Pfad(string schluessel, string endung) => Path.Combine(Ordner, schluessel + endung);
    private string ErledigtOrdner => Path.Combine(Ordner, "erledigt");
    private string RechnerOrdner => Path.Combine(Ordner, "rechner");
    private string VerworfenOrdner => Path.Combine(Ordner, "verworfen");
    /// <summary>Unfertiger Encode, der direkt ins Netz schreibt. Nicht "*.mkv.part": Solche Reste räumen andere Werkzeuge gern weg.</summary>
    public string Teildatei(string schluessel) => Pfad(schluessel, ".mkv.unfertig");

    // --- Aufträge ----------------------------------------------------------------

    /// <returns>false, wenn es den Auftrag schon gibt.</returns>
    public bool StelleEin(Auftrag a)
    {
        Directory.CreateDirectory(Ordner);
        // Ein wartender Auftrag aus der Zeit vor einem Wechsel der Betriebsart wird ersetzt, sonst bliebe er liegen.
        if (File.Exists(Pfad(a.Schluessel, ".auftrag")) && (Lade(a.Schluessel) is not { } da || da.NurD1 == a.NurD1 || !Entferne(da))) return false;
        JsonDatei.Schreibe(Pfad(a.Schluessel, ".auftrag"), a);
        return true;
    }

    public void Aendere(Auftrag a)
    {
        if (File.Exists(Pfad(a.Schluessel, ".auftrag"))) JsonDatei.Schreibe(Pfad(a.Schluessel, ".auftrag"), a);
    }

    /// <summary>Der Auftrag, wie er jetzt in der Liste steht. null = inzwischen erledigt oder entfernt.</summary>
    public Auftrag? Lade(string schluessel) => JsonDatei.Lies<Auftrag>(Pfad(schluessel, ".auftrag"));

    /// <summary>Entfernt einen wartenden Auftrag. false, wenn ihn gerade jemand bearbeitet.</summary>
    public bool Entferne(Auftrag a)
    {
        if (Reserviere(a.Schluessel) is not { } r) return false;
        Entferne(a, r);
        return true;
    }

    public void Entferne(Auftrag a, Reservierung eigene)
    {
        if (!Gehoert(eigene)) return;
        File.Delete(Pfad(a.Schluessel, ".auftrag"));
        Gib(eigene);
    }

    /// <summary>Alle Aufträge in der Reihenfolge ihrer Bearbeitung, dazu wer sie gerade hat.</summary>
    public IReadOnlyList<(Auftrag Auftrag, Reservierung? Bei)> Liste()
    {
        var reserviert = Lies<Reservierung>(Ordner, "*.claim").Where(Lebt).DistinctBy(r => r.Schluessel).ToDictionary(r => r.Schluessel);
        return [.. Lies<Auftrag>(Ordner, "*.auftrag").OrderBy(a => a.Rang).ThenByDescending(a => a.Quelle.Groesse)
            .Select(a => (a, reserviert.GetValueOrDefault(a.Schluessel)))];
    }

    // --- Reservierung --------------------------------------------------------------

    private bool Lebt(Reservierung r) => DateTime.UtcNow - r.Lebenszeichen < _zeitlimit;

    /// <summary>Holt sich einen Auftrag, oder null, wenn ihn schon jemand hat. Entscheidend ist CreateNew: Das Dateisystem
    /// legt die Datei nur an, wenn es sie noch nicht gibt. Vorher nachsehen und dann schreiben wäre ein Wettlauf.</summary>
    public Reservierung? Reserviere(string schluessel)
    {
        // Greifen mehrere zugleich zu, meldet Windows mal "belegt", mal "Zugriff verweigert". Beides heißt: ein anderer war schneller.
        try { return Versuche(schluessel); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private Reservierung? Versuche(string schluessel)
    {
        var pfad = Pfad(schluessel, ".claim");
        var neu = new Reservierung(schluessel, Rechner, $"{Environment.ProcessId}-{Guid.NewGuid():N}", DateTime.UtcNow);
        if (File.Exists(pfad))
        {
            if (!Verwaist(pfad)) return null;
            // Übernehmen darf nur, wer die Sperrdatei offen hält, und erst dann zählt der Blick auf die Reservierung. Sie wird
            // in einem Schritt ersetzt: Wäre sie zwischendurch weg, könnte ein dritter Rechner seine eigene anlegen.
            // Stürzt der Rechner ab, schließt Windows die Sperrdatei und löscht sie.
            using var sperre = new FileStream(Pfad(schluessel, ".uebernahme"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            for (var versuch = 1; Verwaist(pfad); versuch++)
                try
                {
                    JsonDatei.Schreibe(pfad, neu);
                    return neu;
                }
                // Sieht gerade jemand nach, lässt Windows das Ersetzen manchmal nicht zu.
                catch (Exception e) when (versuch < 10 && (e is IOException or UnauthorizedAccessException)) { Thread.Sleep(10); }
            return null;
        }
        using (var f = new FileStream(pfad, FileMode.CreateNew, FileAccess.Write, FileShare.None)) f.Write(JsonDatei.Bytes(neu));
        return neu;
    }

    /// <summary>Was gerade nicht lesbar ist, gilt nicht gleich als verwaist, sonst bekämen zwei Rechner denselben Auftrag.</summary>
    private bool Verwaist(string pfad) => JsonDatei.Lies<Reservierung>(pfad) is { } r ? !Lebt(r)
        : File.Exists(pfad) && DateTime.UtcNow - File.GetLastWriteTimeUtc(pfad) >= _zeitlimit;

    /// <summary>Gehört der Auftrag noch uns? Nach einer langen Netzstörung kann ihn ein anderer übernommen haben.</summary>
    public bool Gehoert(Reservierung r) => JsonDatei.Lies<Reservierung>(Pfad(r.Schluessel, ".claim"))?.Kennung == r.Kennung;

    public void Lebenszeichen(Reservierung r)
    {
        if (Gehoert(r)) JsonDatei.Schreibe(Pfad(r.Schluessel, ".claim"), r with { Lebenszeichen = DateTime.UtcNow });
    }

    public void Gib(Reservierung r)
    {
        if (Gehoert(r)) File.Delete(Pfad(r.Schluessel, ".claim"));
    }

    /// <summary>Gibt frei, was ein abgestürzter Lauf der App auf diesem Rechner hinterlassen hat. Sonst wartete es
    /// bis zum Zeitlimit.</summary>
    public void GibEigeneFrei()
    {
        foreach (var r in Lies<Reservierung>(Ordner, "*.claim").Where(r => r.Rechner == Rechner))
            if (int.TryParse(r.Kennung.Split('-')[0], out var pid) && pid != Environment.ProcessId && !Laeuft(pid)) Gib(r);

        static bool Laeuft(int pid)
        {
            try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.ProcessName == System.Diagnostics.Process.GetCurrentProcess().ProcessName; }
            catch (ArgumentException) { return false; }
        }
    }

    // --- Abschluss -------------------------------------------------------------------

    public void SchliesseAb(Reservierung r, Erledigt e)
    {
        if (!Gehoert(r)) return;
        if (e.Ausgang == Ausgang.Verworfen)
            Verwirf(r.Schluessel, e.Versuch ?? new() { Name = e.Name, Ordner = e.Ordner, Stufe = e.Stufe, Mindestersparnis = e.Mindestersparnis ?? VorgabeMindestersparnis });
        JsonDatei.Schreibe(Path.Combine(ErledigtOrdner, $"{e.Zeit:yyyyMMdd-HHmmss}_{e.Schluessel}.json"), e);
        File.Delete(Pfad(r.Schluessel, ".auftrag"));
        Gib(r);
    }

    public IReadOnlyList<Erledigt> Erledigte(int hoechstens = 200) =>
        [.. Lies<Erledigt>(ErledigtOrdner, "*.json", hoechstens).OrderByDescending(e => e.Zeit)];

    /// <summary>Gilt für ältere Vermerke ohne Angabe.</summary>
    public const double VorgabeMindestersparnis = 10;

    /// <summary>Merkt sich, dass sich die Datei mit dieser Stufe nicht lohnt, samt Einstellungen und Ergebnis.
    /// Anders als der Vermerk in der Datei geht das bei jedem Format.</summary>
    public void Verwirf(string schluessel, Versuch v) => JsonDatei.Schreibe(Path.Combine(VerworfenOrdner, $"{schluessel}_{v.Stufe}"), v);

    /// <summary>Alle Vermerke, gleich mit welcher Stufe. Ob einer noch gilt, entscheidet <see cref="Versuch.Gilt"/>.</summary>
    public Verwurfliste Verworfene()
    {
        if (!Directory.Exists(VerworfenOrdner)) return Verwurfliste.Leer;
        var liste = new List<(string, Versuch)>();
        foreach (var f in new DirectoryInfo(VerworfenOrdner).EnumerateFiles("*_*"))
        {
            // Nebendateien eines Schreibvorgangs ("…_Stufe.<guid>.neu"), die Vermerke selbst haben keine Endung.
            if (f.Name.Contains('.')) continue;
            var trenner = f.Name.IndexOf('_');
            var stufe = f.Name[(trenner + 1)..];
            Versuch? v;
            lock (_speicher) v = _speicher.TryGetValue(f.FullName, out var s) && s.Stand == f.LastWriteTimeUtc ? s.Inhalt as Versuch : null;
            if (v is null)
            {
                v = Lies(f.FullName, stufe);
                lock (_speicher) _speicher[f.FullName] = (f.LastWriteTimeUtc, v);
            }
            liste.Add((f.Name[..trenner], v));
        }
        return new(liste);
    }

    /// <summary>Ältere Vermerke sind leer oder enthalten nur die Mindestersparnis.</summary>
    private static Versuch Lies(string vermerk, string stufe)
    {
        string inhalt;
        try { inhalt = File.ReadAllText(vermerk).Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { inhalt = ""; }
        if (inhalt.StartsWith('{') && JsonDatei.Lies<Versuch>(vermerk) is { } v) return v;
        return new() { Stufe = stufe, Mindestersparnis = double.TryParse(inhalt, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : VorgabeMindestersparnis };
    }

    // --- Andere Rechner -----------------------------------------------------------------

    public void Melde(IReadOnlyList<Platzstand> plaetze, bool haeltAn) =>
        JsonDatei.Schreibe(Path.Combine(RechnerOrdner, Rechner + ".json"), new Rechnerstand(Rechner, DateTime.UtcNow, haeltAn, plaetze));

    public void MeldeAb() => Sync.Dateikopie.LoescheEigene(Path.Combine(RechnerOrdner, Rechner + ".json"));

    public IReadOnlyList<Rechnerstand> AndereRechner() =>
        [.. Lies<Rechnerstand>(RechnerOrdner, "*.json").Where(r => r.Rechner != Rechner && DateTime.UtcNow - r.Aktualisiert < RechnerSichtbar).OrderBy(r => r.Rechner)];

    /// <summary>Liest nur neu, was sich seit dem letzten Mal geändert hat. Bei hunderten Aufträgen spart das die
    /// meisten Netzzugriffe.</summary>
    private List<T> Lies<T>(string wo, string muster, int hoechstens = int.MaxValue) where T : class
    {
        if (!Directory.Exists(wo)) return [];
        var liste = new List<T>();
        foreach (var f in new DirectoryInfo(wo).EnumerateFiles(muster).OrderByDescending(f => f.Name).Take(hoechstens))
        {
            lock (_speicher)
                if (_speicher.TryGetValue(f.FullName, out var s) && s.Stand == f.LastWriteTimeUtc)
                {
                    if (s.Inhalt is T bekannt) liste.Add(bekannt);
                    continue;
                }
            if (JsonDatei.Lies<T>(f.FullName) is not { } neu) continue;
            lock (_speicher) _speicher[f.FullName] = (f.LastWriteTimeUtc, neu);
            liste.Add(neu);
        }
        return liste;
    }
}
