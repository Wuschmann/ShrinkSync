namespace Videoabgleich.Kern.Modell;

/// <summary>Ausgewertete ffprobe-Angaben einer Datei, Felder wie ConvertTo-MediaInfo.</summary>
public sealed record MedienInfo
{
    /// <summary>Warum die Datei nicht lesbar ist, leer = lesbar.</summary>
    public string Fehler { get; init; } = "";
    public bool Lesbar => Fehler.Length == 0;

    public double DauerSek { get; init; }
    /// <summary>Gesamtbitrate in Bit/s, 0 = unbekannt.</summary>
    public double Bitrate { get; init; }
    public string Titel { get; init; } = "";
    public VideoSpur? Video { get; init; }
    public IReadOnlyList<AudioSpur> Audio { get; init; } = [];
    public IReadOnlyList<UntertitelSpur> Untertitel { get; init; } = [];
    public int Kapitel { get; init; }
    public IReadOnlyList<string> Anhaenge { get; init; } = [];

    /// <summary>Globale CV_-Tags, Schlüssel ohne Groß-/Kleinschreibung.</summary>
    public IReadOnlyDictionary<string, string> CvTags
    {
        get;
        init => field = new Dictionary<string, string>(value, StringComparer.OrdinalIgnoreCase);
    } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string Cv(string name) => CvTags.GetValueOrDefault(name, "");

    /// <summary>Was Handy oder Kamera zur Aufnahme vermerkt haben: Zeitpunkt, Ort, Gerät. Namen wie in der Quelle.</summary>
    public IReadOnlyDictionary<string, string> Aufnahme { get; init => field = new Dictionary<string, string>(value, StringComparer.OrdinalIgnoreCase); }
        = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Einen Zeitpunkt trägt fast jede Datei. Ort oder Gerät stehen nur in eigenen Aufnahmen.</summary>
    public bool IstEigeneAufnahme => Aufnahme.Keys.Any(k => !k.Equals(Zeitpunkt, StringComparison.OrdinalIgnoreCase));

    /// <summary>null = unbekannt. Manche Geräte schreiben 1904 oder 1970, wenn ihre Uhr nicht gestellt ist.</summary>
    public DateTime? AufgenommenUtc => DateTime.TryParse(Aufnahme.GetValueOrDefault(Zeitpunkt), System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t) && t.Year >= 1980 ? t : null;

    public const string Zeitpunkt = "creation_time";
}

public sealed record VideoSpur
{
    public string Codec { get; init; } = "";
    public string Profil { get; init; } = "";
    /// <summary>Wie das Bild gezeigt wird. Handys speichern Hochkant-Videos quer und vermerken die Drehung nur.</summary>
    public int Breite { get; init; }
    public int Hoehe { get; init; }
    public int LangeSeite => Math.Max(Breite, Hoehe);
    public int KurzeSeite => Math.Min(Breite, Hoehe);
    /// <summary>Seitenverhältnis eines Bildpunkts, meist 1.</summary>
    public double Sar { get; init; } = 1;
    public int Bit { get; init; } = 8;
    /// <summary>Mittlere Bildrate, ersatzweise die nominelle.</summary>
    public double Fps { get; init; }
    /// <summary>Nominelle Bildrate. Interlaced-TS meldet zum Beispiel 50 bei 25 im Mittel.</summary>
    public double FpsNominell { get; init; }
    /// <summary>tt, bb, tb oder bt = Halbbilder</summary>
    public string Feldordnung { get; init; } = "";
    /// <summary>Bitrate der Videospur in Bit/s, 0 = unbekannt (bei MKV häufig).</summary>
    public double Bitrate { get; init; }
    public double Start { get; init; }
    public double DauerSek { get; init; }
    public string Transfer { get; init; } = "";
    public string Farbraum { get; init; } = "";
    public string Matrix { get; init; } = "";
    public bool HatMastering { get; init; }
    public bool HatMaxCll { get; init; }
    public int DolbyVisionProfil { get; init; }
    public bool HatDolbyVision { get; init; }
    public bool Hdr10Plus { get; init; }

    public double Seitenverhaeltnis => Hoehe > 0 ? Breite * Sar / Hoehe : 0;
    public bool IstInterlaced => Feldordnung is "tt" or "bb" or "tb" or "bt";

    /// <summary>Dolby Vision oder HDR10+, also mehr als die feste HDR10-Basis.</summary>
    public bool HatDynamischesHdr => HatDolbyVision || Hdr10Plus;
    /// <summary>Für die Oberfläche, <see cref="DynamischesHdrEnglisch"/> für die Datei.</summary>
    public string DynamischesHdrName => !HatDolbyVision ? "HDR10+" : DolbyVisionProfil > 0 ? L($"Dolby Vision profile {DolbyVisionProfil}", $"Dolby Vision Profil {DolbyVisionProfil}") : "Dolby Vision";
    public string DynamischesHdrEnglisch => !HatDolbyVision ? "HDR10+" : DolbyVisionProfil > 0 ? $"Dolby Vision profile {DolbyVisionProfil}" : "Dolby Vision";

    public bool IstHdr => HatDolbyVision || Transfer is "smpte2084" or "arib-std-b67";
}

public sealed record AudioSpur(string Codec, string Layout, string Sprache, string Titel = "", int Kanaele = 0)
{
    public string Profil { get; init; } = "";
    public bool Default { get; init; }
    public bool Forced { get; init; }
    public double Start { get; init; }
    public double DauerSek { get; init; }
}

public sealed record UntertitelSpur(string Codec, string Sprache, bool Forced = false)
{
    public string Titel { get; init; } = "";
    public bool Default { get; init; }
    /// <summary>Weitere gesetzte Kennzeichen mit den Namen von ffprobe, etwa "hearing_impaired". In älteren Einträgen des
    /// Zwischenspeichers fehlen sie. Wer sie braucht, liest die Datei mit <c>LiesNeuAsync</c>.</summary>
    public string Zusaetze { get; init; } = "";
}
