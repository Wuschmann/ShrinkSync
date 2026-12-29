using System.Globalization;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Konvertierung;

/// <summary>Eine Konvertierung, deren Ergebnis zu wenig sparte. Das Original bleibt, und der Versuch steht als Prüfvermerk in der
/// Datei (nur MKV) und für alle Formate unter Jobs\verworfen. So gilt die Datei als fertig bearbeitet, bis eine sparsamere
/// Stufe gewählt oder die Mindestersparnis gesenkt wird.</summary>
public sealed record Versuch
{
    /// <summary>Inhalt von CV_GEPRUEFT_ERGEBNIS. Unterscheidet den Versuch vom Vermerk für Dolby Vision und HDR10+.
    /// Ältere Dateien tragen den deutschen Text, gelesen wird beides.</summary>
    public const string Ergebnistext = "saves too little";
    private const string ErgebnistextFrueher = "spart zu wenig";

    public string Name { get; init; } = "";
    public string Ordner { get; init; } = "";
    /// <summary>Größe des Originals ohne Vermerk, 0 = unbekannt (älterer Vermerk).</summary>
    public long Groesse { get; init; }
    public required string Stufe { get; init; }
    public required double Mindestersparnis { get; init; }
    public string Encoder { get; init; } = "";
    public string Preset { get; init; } = "";
    public int Wert { get; init; }
    public string HandBrake { get; init; } = "";
    /// <summary>Größe des Ergebnisses am Ende oder beim Abbruch.</summary>
    public long Ergebnisgroesse { get; init; }
    /// <summary>Der Größenwächter hat HandBrake vorzeitig beendet. Die Ergebnisgröße ist dann der Stand beim Abbruch.</summary>
    public bool Abgebrochen { get; init; }
    public DateTime Zeit { get; init; }
    public string Rechner { get; init; } = "";
    public string App { get; init; } = "";
    /// <summary>Nachträglich vermerkt, etwa aus Protokollen: woher die Angaben stammen.</summary>
    public string? Nachtraeglich { get; init; }

    /// <summary>Kennt Einstellungen und Ergebnis. Ältere Vermerke kennen nur Stufe und Mindestersparnis.</summary>
    public bool Vollstaendig => Groesse > 0 && Encoder.Length > 0;

    /// <summary>Erreichte Ersparnis in Prozent. null = vorzeitig abgebrochen oder unbekannt, dann war es weniger als verlangt.</summary>
    public double? Ersparnis => Abgebrochen || Groesse <= 0 || Ergebnisgroesse <= 0 ? null : 100 - 100.0 * Ergebnisgroesse / Groesse;

    /// <summary>Gilt noch, die Datei würde wieder verworfen: Die Stufe ist dieselbe oder hochwertiger, und die erreichte Ersparnis
    /// genügt auch heute nicht. Ist sie unbekannt, weil der Größenwächter vorher abbrach, darf die verlangte Ersparnis nicht
    /// kleiner geworden sein.</summary>
    public bool Gilt(GemeinsameEinstellungen regeln) => GiltFuerStufe(regeln) &&
        (Ersparnis is { } p ? p < regeln.MindestersparnisProzent : Mindestersparnis <= regeln.MindestersparnisProzent + 0.001);

    /// <summary>Eine hochwertigere Stufe ergibt eine größere Datei und spart also noch weniger. Eine unbekannte Stufe gilt nicht.</summary>
    private bool GiltFuerStufe(GemeinsameEinstellungen regeln) =>
        regeln.Qualitaetsstufen.FirstOrDefault(s => s.Name == Stufe) is { } damals && damals.ErwarteteBpp <= regeln.AktiveStufe.ErwarteteBpp;

    /// <summary>Warum eine schon versuchte Datei wieder Kandidat ist. Nur sinnvoll, wenn <see cref="Gilt"/> false ist.</summary>
    public string Wiedertext(GemeinsameEinstellungen regeln) => L($"Tried before: {Kurztext}. ", $"Schon einmal versucht: {Kurztext}. ") + (!GiltFuerStufe(regeln)
        ? L($"Level {regeln.AktiveStufe.Name} applies now, so it is a candidate again.", $"Jetzt gilt Stufe {regeln.AktiveStufe.Name}, deshalb wieder Kandidat.")
        : (regeln.MindestersparnisProzent > 0 ? L($"Now {Prozent(regeln.MindestersparnisProzent)} is enough", $"Jetzt reichen {Prozent(regeln.MindestersparnisProzent)}") : L("Now it is enough to get smaller", "Jetzt genügt, dass sie kleiner wird")) +
          (Ersparnis is null ? L(", so it is a candidate again. Only the run shows whether it is enough this time.", ", deshalb wieder Kandidat. Ob es diesmal reicht, zeigt erst der Lauf.") : L(", so it is a candidate again.", ", deshalb wieder Kandidat.")));

    /// <summary>"spart nur 7 % (verlangt 10 %)"</summary>
    public string Kurztext => Ersparnis is { } p
        ? p < 0.5 ? L($"would not have become smaller (required {Prozent(Mindestersparnis)})", $"wäre nicht kleiner geworden (verlangt {Prozent(Mindestersparnis)})") : L($"saves only {p:0} % (required {Prozent(Mindestersparnis)})", $"spart nur {p:0} % (verlangt {Prozent(Mindestersparnis)})")
        : Mindestersparnis > 0 ? L($"saves less than {Prozent(Mindestersparnis)}", $"spart weniger als {Prozent(Mindestersparnis)}") : L("would not have become smaller", "wäre nicht kleiner geworden");

    private static string Prozent(double p) => $"{p.ToString("0.#", CultureInfo.CurrentCulture)} %";

    // --- In der Datei -----------------------------------------------------------------

    /// <summary>Prüfvermerk wie bei Dolby Vision, dazu alle Einstellungen und das Ergebnis. Ohne CV_VERSION, sonst gälte die
    /// Datei als konvertiert. D1 und D2 erhalten denselben Vermerk.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Tags()
    {
        var tags = new List<KeyValuePair<string, string>>
        {
            new("CV_GEPRUEFT", Zeit.ToString("o", CultureInfo.InvariantCulture)),
            new("CV_GEPRUEFT_ERGEBNIS", Ergebnistext),
            new("CV_GEPRUEFT_GROESSE", Zahl(Groesse)),
            new("CV_GEPRUEFT_RECHNER", Rechner),
            new("CV_GEPRUEFT_QUALITAET", Stufe),
            new("CV_GEPRUEFT_ENCODER", Encoder),
            new("CV_GEPRUEFT_PRESET", Preset),
            new("CV_GEPRUEFT_WERT", Zahl(Wert)),
            new("CV_GEPRUEFT_HANDBRAKE", HandBrake),
            new("CV_GEPRUEFT_MINDESTERSPARNIS", Mindestersparnis.ToString(CultureInfo.InvariantCulture)),
            new("CV_GEPRUEFT_ERGEBNIS_GROESSE", Zahl(Ergebnisgroesse)),
            new("CV_GEPRUEFT_ABGEBROCHEN", Abgebrochen ? "1" : "0"),
            new("CV_GEPRUEFT_ERSPARNIS", Ersparnis is { } p ? p.ToString("0.0", CultureInfo.InvariantCulture) : $"below {Mindestersparnis.ToString(CultureInfo.InvariantCulture)}"),
            new("CV_GEPRUEFT_APP", App),
        };
        if (Nachtraeglich is { Length: > 0 } n) tags.Add(new("CV_GEPRUEFT_NACHTRAEGLICH", n));
        return tags;
    }

    private static string Zahl(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>Liest den Versuch aus dem Prüfvermerk der Datei. null = kein Vermerk dieser Art.</summary>
    public static Versuch? Aus(Videodatei? d)
    {
        if (d?.Info is not { } i || i.Cv("CV_GEPRUEFT_ERGEBNIS") is not (Ergebnistext or ErgebnistextFrueher)) return null;
        return new()
        {
            Name = d.Name, Ordner = d.Ordner, Groesse = d.Vergleichsgroesse, Stufe = i.Cv("CV_GEPRUEFT_QUALITAET"),
            Mindestersparnis = Kommazahl(i.Cv("CV_GEPRUEFT_MINDESTERSPARNIS")) ?? Auftragsablage.VorgabeMindestersparnis,
            Encoder = i.Cv("CV_GEPRUEFT_ENCODER"), Preset = i.Cv("CV_GEPRUEFT_PRESET"), Wert = (int)(Kommazahl(i.Cv("CV_GEPRUEFT_WERT")) ?? 0),
            HandBrake = i.Cv("CV_GEPRUEFT_HANDBRAKE"), Ergebnisgroesse = (long)(Kommazahl(i.Cv("CV_GEPRUEFT_ERGEBNIS_GROESSE")) ?? 0),
            Abgebrochen = i.Cv("CV_GEPRUEFT_ABGEBROCHEN") == "1", Rechner = i.Cv("CV_GEPRUEFT_RECHNER"), App = i.Cv("CV_GEPRUEFT_APP"),
            Zeit = DateTime.TryParse(i.Cv("CV_GEPRUEFT"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : default,
            Nachtraeglich = i.Cv("CV_GEPRUEFT_NACHTRAEGLICH") is { Length: > 0 } n ? n : null,
        };
    }

    private static double? Kommazahl(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
}

/// <summary>Die Vermerke unter Jobs\verworfen, je Datei einer für jede versuchte Stufe. Gefunden wird über den Auftragsschlüssel
/// und, damit ein umbenannter Ordner nichts ändert, über Name und Größe.</summary>
public sealed class Verwurfliste
{
    public static readonly Verwurfliste Leer = new([]);

    private readonly Dictionary<string, List<Versuch>> _schluessel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Versuch>> _nameGroesse = new(StringComparer.OrdinalIgnoreCase);

    public Verwurfliste(IEnumerable<(string Schluessel, Versuch Versuch)> vermerke)
    {
        foreach (var (s, v) in vermerke)
        {
            Dazu(_schluessel, s, v);
            if (v.Groesse > 0 && v.Name.Length > 0) Dazu(_nameGroesse, NameGroesse(v.Name, v.Groesse), v);
        }

        static void Dazu(Dictionary<string, List<Versuch>> d, string k, Versuch v)
        {
            if (!d.TryGetValue(k, out var l)) d[k] = l = [];
            l.Add(v);
        }
    }

    /// <summary>Zahl der Dateien mit Vermerk.</summary>
    public int Anzahl => _schluessel.Count;

    /// <summary>Alle Versuche mit dieser Datei, gleich mit welcher Stufe.</summary>
    public IReadOnlyList<Versuch> Suche(Videodatei d) =>
        _schluessel.GetValueOrDefault(Auftragsschluessel.Von(d)) ?? _nameGroesse.GetValueOrDefault(NameGroesse(d.Name, d.Vergleichsgroesse)) ?? [];

    private static string NameGroesse(string name, long groesse) => $"{name}|{groesse}";
}
