using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Einstellungen;

/// <summary>Ablage der Einstellungen auf diesem Rechner. Die gemeinsamen Werte liegen zusätzlich bei der
/// Auftragsliste auf D1, sobald es sie gibt, damit alle Rechner gleich konvertieren.</summary>
public sealed class Einstellungsspeicher(string datei)
{
    public string Datei { get; } = Path.GetFullPath(datei);
    /// <summary>Ordner für alles, was die App auf diesem Rechner ablegt.</summary>
    public string Ordner => Path.GetDirectoryName(Datei)!;

    public static string Standarddatei => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Programm.Name, "einstellungen.json");

    /// <summary>Nur die Sprache, schon bevor die Oberfläche entsteht. Liest nur die Datei dieses Rechners, nie das Netz.</summary>
    public static string LiesSprache(string datei) => JsonDatei.Lies<AppEinstellungen>(datei)?.DieserRechner.Sprache ?? "";

    public AppEinstellungen Lade()
    {
        var e = JsonDatei.Lies<AppEinstellungen>(Datei) ?? AppEinstellungen.FuerNeue();
        return Gemeinsame(e) is { } pfad && JsonDatei.Lies<GemeinsameEinstellungen>(pfad) is { } g
            ? new() { Gemeinsam = g, DieserRechner = e.DieserRechner } : e;
    }

    public void Speichere(AppEinstellungen e)
    {
        SpeichereRechner(e);
        // Den Ordner legt an, wer die Bibliothek einrichtet, hier entsteht keiner.
        if (Gemeinsame(e) is { } pfad && Directory.Exists(Path.GetDirectoryName(pfad))) JsonDatei.Schreibe(pfad, e.Gemeinsam);
    }

    /// <summary>Nur die Datei auf diesem Rechner, nichts auf D1.</summary>
    public void SpeichereRechner(AppEinstellungen e) => JsonDatei.Schreibe(Datei, e);

    /// <summary>Die gemeinsamen Einstellungen, die schon in der Bibliothek liegen. Mit einer neuen Bibliothek gelten sie statt der eigenen.</summary>
    public static GemeinsameEinstellungen? Vorhandene(AppEinstellungen e) => Gemeinsame(e) is { } pfad ? JsonDatei.Lies<GemeinsameEinstellungen>(pfad) : null;

    private static string? Gemeinsame(AppEinstellungen e) =>
        e.DieserRechner.PfadD1.Trim().Length == 0 ? null : Path.Combine(new Pfade(e).Auftraege, "einstellungen.json");
}

/// <summary>Alle Orte, die sich aus den Einstellungen ergeben. Was die App selbst ablegt, liegt je Bibliothek in einem
/// einzigen Ordner. Die Namen darin sind fest, damit alle Rechner dieselben Orte meinen.</summary>
public sealed class Pfade(AppEinstellungen e)
{
    /// <summary>Relativ zu D1. Hier warten fertige Ergebnisse auf den Benutzer.</summary>
    public const string Ergebnisordner = Programm.Name + @"\Review";
    /// <summary>Relativ zu D1 und D2. Hierhin kommen ersetzte Originale.</summary>
    public const string Sicherungsordner = Programm.Name + @"\Backup";

    public string D1 { get; } = Bereinigt(e.DieserRechner.PfadD1);
    public string D2 { get; } = Bereinigt(e.DieserRechner.PfadD2);
    /// <summary>false = nur eine Bibliothek, es wird nur konvertiert.</summary>
    public bool HatD2 => D2.Length > 0;
    public Seite[] Seiten => HatD2 ? [Seite.D1, Seite.D2] : [Seite.D1];
    /// <summary>Wirft bei fehlendem Ordner: Mit leerer Wurzel entstünde sonst ein Pfad im aktuellen Verzeichnis.</summary>
    public string Wurzel(Seite s) => (s == Seite.D1 ? D1 : D2) is { Length: > 0 } p ? p : throw new DirectoryNotFoundException(L($"No folder is set for {s}.", $"Für {s} ist kein Ordner eingestellt."));
    /// <summary>Für Meldungen: Bei nur einer Bibliothek sagt "D1" niemandem etwas.</summary>
    public string Kurz(Seite s, string pfad) => HatD2 ? $"{s}: {pfad}" : pfad;
    public string Kurz(Videodatei d) => Kurz(d.Seite, d.RelativerPfad);
    public string Voll(Videodatei d) => Path.Combine(Wurzel(d.Seite), d.RelativerPfad);
    public string Ergebnisse => Path.Combine(D1, Ergebnisordner);
    /// <summary>Auftragsliste, Reservierungen und unfertige Encodes aller Rechner, dazu die gemeinsamen Einstellungen.</summary>
    public string Auftraege => Path.Combine(D1, Programm.Name, "Jobs");
    /// <summary>Protokolle aller Rechner.</summary>
    public string Protokolle => Path.Combine(D1, Programm.Name, "Logs");
    public string Sicherung(Seite s) => Path.Combine(Wurzel(s), Sicherungsordner);
    public string Zwischenspeicher { get; } = e.DieserRechner.Zwischenspeicher.Trim() is { Length: > 0 } z
        ? z : Path.Combine(Path.GetTempPath(), Programm.Name);

    /// <summary>Bei einem Tippfehler im Pfad soll nirgends etwas entstehen.</summary>
    /// <exception cref="IOException">Mit einer der Bibliotheken lässt sich gerade nicht arbeiten.</exception>
    public void Pruefe()
    {
        foreach (var s in Seiten)
            if (!Directory.Exists(Wurzel(s))) throw new DirectoryNotFoundException(L($"{(HatD2 ? s : "The library")} cannot be reached: {Wurzel(s)}", $"{(HatD2 ? s : "Die Bibliothek")} ist nicht erreichbar: {Wurzel(s)}"));
    }

    /// <summary>Legt die eigenen Ordner an. So fällt auch gleich auf, wenn das Schreiben nicht erlaubt ist.</summary>
    /// <exception cref="IOException">Eine Bibliothek ist nicht erreichbar oder nicht beschreibbar.</exception>
    public void LegeOrdnerAn()
    {
        Pruefe();
        foreach (var s in Seiten)
            try
            {
                foreach (var o in s == Seite.D1 ? [Sicherung(s), Ergebnisse, Auftraege, Protokolle] : new[] { Sicherung(s) }) Directory.CreateDirectory(o);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                throw new IOException(L($"{(HatD2 ? $"On {s}" : "In the library")} no folder can be created, probably write permission is missing: {x.Message}",
                    $"{(HatD2 ? $"Auf {s}" : "In der Bibliothek")} lässt sich kein Ordner anlegen, es fehlt wohl das Schreibrecht: {x.Message}"), x);
            }
    }

    private static string Bereinigt(string p) => p.Trim().Trim('"') is var s && s.Length > 3 ? s.TrimEnd('\\', '/') : s;
}
