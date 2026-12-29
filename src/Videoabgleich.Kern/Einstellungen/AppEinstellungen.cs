using System.Text.Json.Serialization;
using Videoabgleich.Kern.Konvertierung;

namespace Videoabgleich.Kern.Einstellungen;

/// <summary>Alle einstellbaren Werte der App.</summary>
public sealed class AppEinstellungen
{
    public GemeinsameEinstellungen Gemeinsam { get; init; } = new();
    public RechnerEinstellungen DieserRechner { get; init; } = new();

    /// <summary>Vorschlag für einen neuen Nutzer. Die Vorgaben der Klassen bleiben, wie sie sind, damit gespeicherte Werte
    /// und Tests nicht stillschweigend ihre Bedeutung ändern.</summary>
    public static AppEinstellungen FuerNeue()
    {
        var e = new AppEinstellungen();
        // Spart oft die Hälfte, der Unterschied zeigt sich erst bei starker Vergrößerung.
        e.Gemeinsam.Stufe = "Konservativ";
        // x265 braucht selbst auf einer schnellen CPU ein Vielfaches der Zeit. Ohne nutzbare Grafikkarte setzt die Einrichtung 1.
        e.DieserRechner.CpuPlaetze = 0;
        return e;
    }
}

/// <summary>Gilt für alle Rechner gleich.</summary>
public sealed class GemeinsameEinstellungen
{
    public List<string> Dateiendungen { get; init; } =
    [
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".ts", ".m2ts", ".mts", ".wmv",
        ".webm", ".mpg", ".mpeg", ".vob", ".flv", ".divx", ".ogm", ".rmvb", ".asf",
    ];

    /// <summary>Weitere Ordner direkt unter D1 oder D2, die der Abgleich auslässt.</summary>
    public List<string> Arbeitsordner { get; init; } = [];

    /// <summary>Alle Ordner direkt unter einer Bibliothek, die nicht zum Bestand gehören. Der eigene Ordner zählt immer dazu:
    /// Sicherungen und wartende Ergebnisse gälten sonst als Filme und kämen auf die andere Seite.</summary>
    public HashSet<string> Ausgeschlossen => new([.. Arbeitsordner, Programm.Name], StringComparer.OrdinalIgnoreCase);

    /// <summary>Systemordner von NAS und Windows, in jeder Tiefe ausgeschlossen.</summary>
    public List<string> Systemordner { get; init; } =
    [
        "#recycle", "@eaDir", "#snapshot", ".@__thumb", "@Recycle", "@Recently-Snapshot",
        "$RECYCLE.BIN", "System Volume Information",
    ];

    public List<Qualitaetsstufe> Qualitaetsstufen { get; init; } =
    [
        new("Transparent", 18, 23, 19, 0.080),
        new("Konservativ", 21, 26, 22, 0.055),
        new("Sparsam", 23, 28, 24, 0.040),
        new("Aggressiv", 25, 30, 26, 0.030),
    ];
    public string Stufe { get; set; } = "Transparent";
    public Qualitaetsstufe AktiveStufe => StufeMitNamen(Stufe);
    public Qualitaetsstufe StufeMitNamen(string name) => Qualitaetsstufen.FirstOrDefault(s => s.Name == name) ?? Qualitaetsstufen[0];

    /// <summary>Weitere Optionen je Encoder, in jeder Stufe. NVENC neigt ohne adaptive Quantisierung zu Streifen in dunklen Flächen,
    /// bei sparsamen Stufen eher noch mehr. Steht fest im Code: Ältere Einstellungen enthalten nur den Eintrag für Transparent,
    /// er würde die anderen Stufen sonst auslassen.</summary>
    [JsonIgnore]
    public Dictionary<string, string> EncoderZusatz { get; } = new()
    {
        ["Nvidia"] = "spatial-aq=1:temporal-aq=1:aq-strength=8:rc-lookahead=32",
    };

    /// <summary>Auf fehlende Untertitel zu Tonspuren in diesen Sprachen weist die App nicht hin. Kürzel nach ISO 639-2 mit
    /// Leerzeichen dazwischen, leer = immer hinweisen.</summary>
    public string UntertitelAusnahmen { get; set; } = "ger";

    public HdrModus HdrModus { get; set; } = HdrModus.Gpu;
    public DynamischesHdr DynamischesHdr { get; set; } = DynamischesHdr.Ueberspringen;
    public int UhdAbBreite { get; set; } = 3000;
    public int ReservekerneJeGpuPlatz { get; set; } = 3;
    /// <summary>Tonformate, die unverändert übernommen werden.</summary>
    public string AudioUnveraendert { get; set; } = "aac,ac3,eac3,dts,dtshd,truehd,flac,mp3,opus,vorbis";
    public string AudioErsatz { get; set; } = "ac3";

    public double MindestersparnisProzent { get; set; } = 10;
    public double LaufzeitToleranzSek { get; set; } = 10;
    public double LaufzeitToleranzProzent { get; set; } = 2;

    /// <summary>Verlust von Dolby Vision oder HDR10+ zur Entscheidung vorlegen,
    /// statt das Original zu ersetzen.</summary>
    public bool DynamischesHdrVorlegen { get; set; } = true;

    public int SicherungTage { get; set; } = 30;

    /// <summary>Nach einer Konvertierung ohne Befund die Originale auf D1 und D2 gleich ersetzen.
    /// Sonst wartet das Ergebnis in <see cref="Pfade.Ergebnisse"/>, bis es übernommen wird.</summary>
    public bool GleichErsetzen { get; set; } = true;
    /// <summary>Anfang, Mitte und Ende des Ergebnisses probeweise dekodieren. 0 = aus.</summary>
    public int DekodierprobeSek { get; set; } = 10;
    /// <summary>Bildqualität an Stichproben messen. Das Ergebnis ist nur ein Hinweis, es hält nichts auf.</summary>
    public bool BildqualitaetPruefen { get; set; } = true;
}

/// <summary>Je kleiner <see cref="ErwarteteBpp"/>, desto sparsamer die Stufe.</summary>
/// <param name="Crf">x265</param>
/// <param name="CqNvidia">NVENC</param>
/// <param name="CqAmd">VCE, bewusst niedriger als NVENC</param>
public sealed record Qualitaetsstufe(string Name, int Crf, int CqNvidia, int CqAmd, double ErwarteteBpp);

/// <summary>Gilt nur für diesen Rechner. Pfade sind anfangs leer, damit nichts
/// unbeabsichtigt auf die echten Bibliotheken zugreift.</summary>
public sealed class RechnerEinstellungen
{
    public string PfadD1 { get; set; } = "";
    /// <summary>Leer = es gibt nur eine Bibliothek, die App konvertiert dann nur. Einen eigenen Schalter gibt es
    /// bewusst nicht, er könnte dem Pfad widersprechen.</summary>
    public string PfadD2 { get; set; } = "";
    /// <summary>Lokaler Ordner für GPU-Aufträge, leer = Ordner für temporäre Dateien.</summary>
    public string Zwischenspeicher { get; set; } = "";
    public int ReserveGb { get; set; } = 20;
    public int FfprobeParallel { get; set; } = 4;
    public int CpuPlaetze { get; set; } = 2;
    /// <summary>Die CPU nimmt nur, was die Grafikkarte nicht ohne Verlust kann, vor allem Dolby Vision und HDR10+.
    /// Ohne GPU-Plätze ohne Wirkung, sonst bliebe alles andere liegen.</summary>
    public bool CpuNurDynamischesHdr { get; set; }
    public int GpuPlaetze { get; set; } = 2;
    public string Grafikkarte { get; set; } = "Nvidia";
    /// <summary>Solange konvertiert oder kopiert wird, geht Windows nicht in den Ruhezustand.</summary>
    public bool WachBleiben { get; set; } = true;

    /// <summary>Dateien, die mit dieser oder einer sparsameren Stufe zu wenig gespart haben, erscheinen in der Bibliothek nicht.</summary>
    public bool ZuWenigGespartAusblenden { get; set; }

    /// <summary>Ansichten, deren Kurzerklärung der Benutzer ausgeblendet hat.</summary>
    public List<string> AusgeblendeteHinweise { get; init; } = [];

    /// <summary>Ältere Konvertierungen zeigt die Liste "Erledigt" hier nicht mehr. Auf D1 bleiben sie stehen,
    /// andere Rechner erkennen daran, was sich geändert hat.</summary>
    public DateTime ErledigtAufgeraeumtBis { get; set; }

    /// <summary>Sprache der Oberfläche: "en", "de" oder leer für die Sprache von Windows. Gilt nach einem Neustart.</summary>
    public string Sprache { get; set; } = "";

    public bool IstEingerichtet => PfadD1.Trim().Length > 0;
}
