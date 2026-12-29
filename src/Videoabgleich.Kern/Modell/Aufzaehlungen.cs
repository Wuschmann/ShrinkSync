namespace Videoabgleich.Kern.Modell;

public enum Seite { D1, D2 }

/// <summary>Befund zum Paar.</summary>
public enum Einordnung
{
    /// <summary>Gleiche Größe, unmarkiert: noch unkonvertierte Kopie.</summary>
    Identisch,
    /// <summary>Auf beiden Seiten dieselbe konvertierte Datei.</summary>
    Gleich,
    /// <summary>Genau eine Seite trägt eine konvertierte Datei.</summary>
    Konvertiert,
    /// <summary>HEVC und kleiner, aber ohne CV-Markierung.</summary>
    Unmarkiert,
    /// <summary>Unmarkiert und von anderer Größe.</summary>
    Abweichend,
    /// <summary>Beide Seiten konvertiert, aber verschieden.</summary>
    ZweiFassungen,
    /// <summary>Im Ergebnisordner liegt ein fertiges Ergebnis, das noch nichts ersetzt hat.</summary>
    Ergebnis,
    NurD1,
    NurD2,
    /// <summary>Es gibt nur eine Bibliothek, also auch kein Gegenstück.</summary>
    Einzeln,
    Mehrdeutig,
    /// <summary>Das Gegenstück liegt in einem nicht lesbaren Ordner.</summary>
    Unbekannt,
}

/// <summary>Benutzer: unter Entscheidungen als zusammengehörig bestätigt.</summary>
public enum Zuordnungsweg { Ohne, Pfad, Name, Tag, Benutzer }

public enum Stufe { Info, Warnung, Fehler }

public enum SyncAktion
{
    Keine,
    Konvertieren,
    NachD1Kopieren,
    NachD2Kopieren,
    D1Ersetzen,
    D2Ersetzen,
    AufD2Verschieben,
    /// <summary>Verschiedene Inhalte gleichen Namens: jede Datei fehlt auf der anderen Seite.</summary>
    BeideKopieren,
    /// <summary>Wird nicht konvertiert, der Prüfvermerk in der Datei fehlt noch.</summary>
    Vermerken,
    /// <summary>Wird nicht konvertiert, nichts weiter zu tun.</summary>
    Auslassen,
    /// <summary>Das fertige Ergebnis ersetzt die Originale auf D1 und D2.</summary>
    ErgebnisUebernehmen,
    /// <summary>Das fertige Ergebnis wandert in die Sicherung, die Originale bleiben.</summary>
    ErgebnisVerwerfen,
    /// <summary>Die fehlende CV-Markierung nachtragen.</summary>
    Nachmarkieren,
    Entscheiden,
}

public enum Entscheidungsgrund
{
    Keiner,
    Fehler,
    Warnung,
    DynamischesHdrVerloren,
    Unmarkiert,
    AndereFassung,
    ZweiFassungen,
    Mehrdeutig,
    UnsichereZuordnung,
}

public enum Entscheidung
{
    Offen,
    D1Behalten,
    D2Behalten,
    NeuKonvertieren,
    /// <summary>Wirkt über die gemerkte Paarung, nicht über die Aktionsregeln.</summary>
    GehoertZusammen,
    VerschiedeneInhalte,
    ErgebnisUebernehmen,
    ErgebnisVerwerfen,
    MarkierungNachholen,
    Zurueckgestellt,
}
