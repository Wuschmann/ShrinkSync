namespace Videoabgleich.Kern.Modell;

/// <summary>Zusätze für Sonderfälle. Beide gelten auch ohne Tag als "bereits konvertiert".</summary>
public static class Namenszusatz
{
    /// <summary>Die Markierung ließ sich nicht schreiben.</summary>
    public const string Ungetaggt = " [ungetaggt]";
    /// <summary>Der Konverter hat eine Auffälligkeit gemeldet, zum Beispiel eine andere Laufzeit.</summary>
    public const string Pruefen = " [pruefen]";
}

public sealed record Videodatei
{
    public required Seite Seite { get; init; }
    /// <summary>Ordner relativ zur Bibliothek, leer für den Hauptordner.</summary>
    public required string Ordner { get; init; }
    public required string Name { get; init; }
    public required long Groesse { get; init; }
    public DateTime GeaendertUtc { get; init; }
    public MedienInfo? Info { get; init; }

    public string RelativerPfad => Ordner.Length == 0 ? Name : Ordner + '\\' + Name;

    /// <summary>Stammt die Datei aus dem Konverter? CV-Tag oder Namenszusatz.</summary>
    public bool IstKonvertiert => IstUngetaggt || HatPruefzusatz || Info?.CvTags.ContainsKey("CV_VERSION") == true;

    public bool IstUngetaggt => Name.Contains(Namenszusatz.Ungetaggt.Trim(), StringComparison.OrdinalIgnoreCase);
    public bool HatPruefzusatz => Name.Contains(Namenszusatz.Pruefen.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Wurde geprüft und bewusst nicht konvertiert, siehe CvMarkierung.Pruefvermerk.</summary>
    public bool IstGeprueft => Info?.CvTags.ContainsKey("CV_GEPRUEFT") == true;

    /// <summary>Nur MKV nimmt unsere Tags auf.</summary>
    public bool KannTagsTragen => Name.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase);

    /// <summary>Größe ohne Prüfvermerk. Der Abgleich erkennt gleiche Dateien an der Größe, der
    /// Vermerk ändert sie. Ohne diesen Wert gälte das Paar als verschiedene Fassung, solange nur
    /// eine Seite markiert ist.</summary>
    public long Vergleichsgroesse =>
        long.TryParse(Info?.Cv("CV_GEPRUEFT_GROESSE"), out var bytes) ? bytes : Groesse;

    /// <summary>Größe des Originals laut Markierung. null = nicht konvertiert oder nachträglich markiert, dann fehlt die Angabe.</summary>
    public long? Originalgroesse => IstKonvertiert && long.TryParse(Info?.Cv("CV_QUELLE_GROESSE"), out var bytes) && bytes > 0 ? bytes : null;

    /// <summary>Was das Konvertieren eingespart hat, null = unbekannt.</summary>
    public long? Gespart => Originalgroesse is { } o ? Math.Max(0, o - Groesse) : null;

    /// <summary>Ist laut CV_QUELLE_GROESSE aus genau dieser Datei entstanden? null = die Angabe fehlt.</summary>
    public bool? StammtVon(Videodatei original) =>
        !long.TryParse(Info?.Cv("CV_QUELLE_GROESSE"), out var bytes) ? null : bytes == original.Groesse || bytes == original.Vergleichsgroesse;
}

public sealed record Befund(Stufe Stufe, string Bereich, string Text);

/// <param name="Links">D1 oder das Ergebnis, siehe <see cref="Eintrag.SpalteLinks"/></param>
/// <param name="Rechts">Leer, wenn es nur eine Datei gibt.</param>
public sealed record Merkmal(string Name, string Links, string Rechts, bool Abweichend = false);

/// <summary>Eine Zeile des Abgleichs: Paar, einseitige Datei oder mehrdeutige Gruppe.</summary>
public sealed class Eintrag
{
    public Videodatei? D1 { get; init; }
    public Videodatei? D2 { get; init; }
    /// <summary>Fertige Datei im Ergebnisordner, die zu diesem Eintrag gehört.</summary>
    public Videodatei? Ergebnis { get; init; }
    public required Einordnung Einordnung { get; init; }
    public Zuordnungsweg Weg { get; init; }

    /// <summary>Entstanden ohne D2. Dann darf auch nichts nach D2 geschrieben werden.</summary>
    public bool EineBibliothek { get; init; }

    /// <summary>Nur über den Namen zugeordnet, ohne dass Größe, CV_QUELLE oder Laufzeit es stützen.</summary>
    public bool ZuordnungUnsicher { get; init; }

    /// <summary>Mit der aktiven Qualitätsstufe schon versucht, das Ergebnis sparte zu wenig, und die verlangte Ersparnis ist
    /// seitdem nicht kleiner geworden. Aus dem Prüfvermerk in der Datei oder aus Jobs\verworfen.</summary>
    public Konvertierung.Versuch? Versuch { get; init; }
    public bool SchonVerworfen => Versuch is not null;
    /// <summary>Ein Versuch, der nicht mehr gilt, weil Stufe oder Mindestersparnis sich geändert haben. Die Datei ist dann wieder Kandidat.</summary>
    public Konvertierung.Versuch? FruehererVersuch { get; init; }

    /// <summary>Alle Dateien einer mehrdeutigen Gruppe.</summary>
    public IReadOnlyList<Videodatei> Kandidaten { get; init; } = [];
    public IReadOnlyList<Befund> Befunde { get; init; } = [];
    public IReadOnlyList<Merkmal> Merkmale { get; init; } = [];

    public string Hinweis { get; init; } = "";

    public Entscheidung Entscheidung { get; set; }

    /// <summary>D1 gibt die Ordnerstruktur vor.</summary>
    public Videodatei Leitdatei => D1 ?? D2 ?? throw new InvalidOperationException(L("Entry without a file", "Eintrag ohne Datei"));
    public string Ordner => Leitdatei.Ordner;
    public string Name => Leitdatei.Name;

    public bool AndererOrdner =>
        D1 is not null && D2 is not null &&
        !string.Equals(D1.Ordner, D2.Ordner, StringComparison.OrdinalIgnoreCase);

    /// <summary>Die nicht konvertierte Datei des Paares, falls es eine gibt.</summary>
    public Videodatei? Original =>
        // Ohne Markierung gilt die kleinere HEVC-Datei als vermutlich konvertiert.
        Einordnung == Einordnung.Unmarkiert ? D1!.Groesse > D2!.Groesse ? D1 : D2 :
        // Gleiche Kopien werden nur auf D1 gelesen.
        Einordnung == Einordnung.Identisch ? D1 :
        D2 is { IstKonvertiert: false } ? D2 : D1 is { IstKonvertiert: false } ? D1 : null;

    /// <summary>Die konvertierte Datei, die gegen das Original verglichen wird.</summary>
    public Videodatei? Konvertierte =>
        Ergebnis ?? (D1 is { IstKonvertiert: true } ? D1 : D2 is { IstKonvertiert: true } ? D2 : null);

    /// <summary>Die konvertierte Datei, die schon in der Bibliothek liegt, D1 zuerst. Ein Ergebnis, das noch wartet, zählt nicht.</summary>
    public Videodatei? KonvertiertInBibliothek => D1 is { IstKonvertiert: true } ? D1 : D2 is { IstKonvertiert: true } ? D2 : null;

    /// <summary>Was das Konvertieren in einer Bibliothek eingespart hat. Liegt die Datei auf D1 und D2, zählt sie einmal.</summary>
    public long? Gespart => KonvertiertInBibliothek?.Gespart;

    public string SpalteLinks => Ergebnis is not null ? "Ergebnis" : EineBibliothek ? "Datei" : "D1";
    /// <summary>Leer, wenn es nichts zu vergleichen gibt.</summary>
    public string SpalteRechts => Ergebnis is not null ? "Original" : EineBibliothek ? "" : "D2";

    public Stufe? SchlimmsteStufe => Befunde.Count == 0 ? null : Befunde.Max(b => b.Stufe);

    public bool DynamischesHdrVerloren =>
        Einordnung is Einordnung.Konvertiert or Einordnung.Ergebnis &&
        Original?.Info?.Video is { } alt && Konvertierte?.Info?.Video is { } neu &&
        ((alt.HatDolbyVision && !neu.HatDolbyVision) || (alt.Hdr10Plus && !neu.Hdr10Plus));

    /// <summary>Kennung für gemerkte Entscheidungen und die Auswahl. Ändert sich eine beteiligte
    /// Datei, ändert sich die Kennung, und eine alte Entscheidung gilt nicht mehr.</summary>
    public string Kennung => field ??= string.Join(';', (Kandidaten.Count > 0 ? Kandidaten : Beteiligte)
        .Select(d => $"{d.Seite}:{d.RelativerPfad.ToLowerInvariant()}|{d.Groesse}"));

    public IReadOnlyList<Videodatei> Beteiligte => [.. new[] { D1, D2, Ergebnis }.OfType<Videodatei>()];
}

public sealed record AbgleichErgebnis(
    IReadOnlyList<Eintrag> Eintraege,
    IReadOnlyList<string> NichtLesbareOrdner,
    DateTime Eingelesen);
