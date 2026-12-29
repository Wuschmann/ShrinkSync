using CommunityToolkit.Mvvm.ComponentModel;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.App.ViewModels;

/// <summary>Auszufuehren fasst zusammen, was ein Schritt der Ablaufleiste meint, und ist kein eigener Zustand.</summary>
public enum Gruppe { Alle, Auszufuehren, Konvertieren, Kopieren, Ersetzen, Verschieben, Vermerken, Eingereiht, Uebersprungen, Entscheidung, Fertig, Unbekannt }

/// <summary>Was die Warteschlange über eine Datei weiß.</summary>
/// <param name="Aktion">Was dort mit ihr geschieht, null = steht nicht darin.</param>
/// <param name="Fehlschlag">Warum es zuletzt nicht geklappt hat, sonst leer.</param>
public sealed record Schlangenstand(SyncAktion? Aktion, bool Laeuft = false, string Fehlschlag = "")
{
    public static readonly Schlangenstand Leer = new(Aktion: null);
}

/// <summary>Eine Zeile der Dateiliste. Bleibt bei einer neuen Auswertung erhalten, damit Auswahl und Markierung es auch tun.</summary>
public sealed class EintragZeile : ObservableObject
{
    private bool _ausgewaehlt;

    public EintragZeile(Eintrag eintrag, GemeinsameEinstellungen regeln, Erfahrung erfahrung)
    {
        Eintrag = eintrag;
        Aktualisiere(regeln, erfahrung);
    }

    public Eintrag Eintrag { get; private set; }
    public AktionsPlan Plan { get; private set; }
    public long? Ersparnis { get; private set; }
    /// <summary>Leer = nichts fehlt. Ändert bewusst weder Stand noch geplante Aktion.</summary>
    public string UntertitelHinweis { get; private set; } = "";
    public Schlangenstand Schlange { get; private set; } = Schlangenstand.Leer;
    public bool Eingereiht => Schlange.Aktion is not null;
    public string FehlschlagText => Schlange.Fehlschlag.Length > 0 ? L($"Failed last time: {Schlange.Fehlschlag}", $"Zuletzt fehlgeschlagen: {Schlange.Fehlschlag}") : "";
    public Symbol? FehlschlagSymbol => FehlschlagText.Length > 0 ? Symbole.Fehler with { Name = FehlschlagText } : null;
    public Symbol? UntertitelSymbol => UntertitelHinweis.Length > 0 ? Symbole.UntertitelFehlen with { Name = UntertitelHinweis } : null;

    /// <summary>Wird nach jeder Änderung der Auswahl aufgerufen.</summary>
    public Action<EintragZeile>? AuswahlGeaendert { get; set; }

    public bool Ausgewaehlt
    {
        get => _ausgewaehlt;
        set { if (SetProperty(ref _ausgewaehlt, value && Waehlbar)) AuswahlGeaendert?.Invoke(this); }
    }

    // Was in der Warteschlange steht, ist aus Sicht des Benutzers erledigt und nicht noch einmal wählbar.
    public bool IstKonvertierung => Gruppe == Gruppe.Konvertieren;
    public bool IstSync => Gruppe is Gruppe.Kopieren or Gruppe.Ersetzen or Gruppe.Verschieben or Gruppe.Vermerken;
    public bool Waehlbar => IstSync || IstKonvertierung;

    public Gruppe Gruppe => Eingereiht ? Gruppe.Eingereiht : Plan.Aktion switch
    {
        SyncAktion.Konvertieren => Gruppe.Konvertieren,
        SyncAktion.NachD1Kopieren or SyncAktion.NachD2Kopieren or SyncAktion.BeideKopieren => Gruppe.Kopieren,
        SyncAktion.D1Ersetzen or SyncAktion.D2Ersetzen or SyncAktion.ErgebnisUebernehmen => Gruppe.Ersetzen,
        SyncAktion.AufD2Verschieben or SyncAktion.ErgebnisVerwerfen => Gruppe.Verschieben,
        SyncAktion.Vermerken or SyncAktion.Nachmarkieren => Gruppe.Vermerken,
        SyncAktion.Auslassen => Gruppe.Uebersprungen,
        SyncAktion.Entscheiden => Gruppe.Entscheidung,
        _ => Eintrag.Einordnung == Einordnung.Unbekannt ? Gruppe.Unbekannt : Gruppe.Fertig,
    };

    /// <summary>Bytes, die beim Synchronisieren übertragen werden.</summary>
    public long Kopiermenge => Plan.Aktion switch
    {
        SyncAktion.NachD2Kopieren or SyncAktion.D2Ersetzen => Eintrag.D1!.Groesse,
        SyncAktion.NachD1Kopieren or SyncAktion.D1Ersetzen => Eintrag.D2!.Groesse,
        SyncAktion.BeideKopieren => (Eintrag.Kandidaten.Count > 0 ? Eintrag.Kandidaten : Eintrag.Beteiligte).Sum(d => d.Groesse),
        SyncAktion.ErgebnisUebernehmen => Eintrag.Ergebnis!.Groesse,
        _ => 0,
    };

    public string Name => Eintrag.Name;
    public string Ordner => Anzeige.Ordner(Eintrag.Ordner);
    public Plakette Zustand => Anzeige.Zustand(Eintrag);
    public string AktionText => Anzeige.Aktion(Plan);
    /// <summary>Für die Liste: was geplant ist, oder dass es schon in der Warteschlange steht. Beim Überspringen
    /// gleich mit Grund, sonst stünde er nur im Tooltip.</summary>
    public string StandText => Eingereiht ? Schlange.Laeuft ? L("In progress", "In Arbeit") : L("In the queue", "In der Warteschlange")
        : Plan is { Aktion: SyncAktion.Auslassen, Begruendung: { Length: > 0 } b } ? $"{AktionText}: {b}" : AktionText;
    /// <summary>Eingereiht zählt, was dort geschieht. Mit "Trotzdem konvertieren" kann das etwas anderes sein als geplant.</summary>
    public string StandMitAktion => Schlange.Aktion is { } a ? $"{StandText}: {(a == Plan.Aktion ? AktionText : Anzeige.Aktion(a))}" : AktionText;
    public Symbol AktionSymbol => Symbole.Aktion(Schlange.Aktion ?? Plan.Aktion, Eintrag.Einordnung);
    public string GrundText => Anzeige.Grund(Plan.Grund);
    /// <summary>Bei einem verworfenen Versuch steht der Grund schon im <see cref="ErgebnisText"/>.</summary>
    public string Begruendung => Eintrag.Versuch is not null && Eintrag.Konvertierte is null ? "" : Plan.Begruendung ?? "";
    public string Aktionshinweis => Eingereiht ? StandMitAktion : Plan.Begruendung is { } b ? $"{AktionText}: {b}" : Plan.Grund != Entscheidungsgrund.Keiner ? $"{AktionText}: {GrundText}" : AktionText;

    public Symbol SymbolD1 => Stand(Eintrag.D1, Einordnung.NurD2);
    public Symbol SymbolD2 => Stand(Eintrag.D2, Einordnung.NurD1);
    public string GroesseD1 => Groesse(Eintrag.D1);
    public string GroesseD2 => Groesse(Eintrag.D2);
    public long BytesD1 => Eintrag.D1?.Groesse ?? 0;
    public long BytesD2 => Eintrag.D2?.Groesse ?? 0;
    public string OrtD1 => Eintrag.D1 is { } d ? Eintrag.EineBibliothek ? d.RelativerPfad : $"D1: {d.RelativerPfad}" : "";
    public string OrtD2 => Eintrag.D2 is { } d ? $"D2: {d.RelativerPfad}" : "";
    public IReadOnlyList<Merkmal> Vermerke => Anzeige.Vermerke(Anzeige.Vermerkt(Eintrag));
    public string VermerkeTitel => Eintrag.Ergebnis is not null ? L("Noted in the result", "Im Ergebnis vermerkt") : L("Noted in the file", "In der Datei vermerkt");
    public bool HatVermerke => Vermerke.Count > 0;
    public bool HatD1 => Eintrag.D1 is not null;
    public bool HatD2 => Eintrag.D2 is not null;
    public bool Vergleichbar => Sitzung.Vergleichbar(Eintrag) is not null;
    public bool VonHandZugeordnet => Eintrag.Weg == Zuordnungsweg.Benutzer;
    public long ErsparnisSortierung => Ersparnis ?? -1;
    /// <summary>Bewusst nicht konvertiert und so vermerkt, in der Datei oder unter Jobs\verworfen.</summary>
    public bool Geprueft => Eintrag.Versuch is not null || Eintrag.Original is { IstGeprueft: true };
    /// <summary>Hat zu wenig gespart und bleibt deshalb liegen. Fehlt der Vermerk noch auf einer Seite, gehört die Datei nicht dazu,
    /// sonst wäre das Vermerken nicht zu sehen.</summary>
    public bool SpartZuWenig => Eintrag.Versuch is not null && Gruppe == Gruppe.Uebersprungen;
    /// <summary>Was das Konvertieren schon eingespart hat, in der Bibliothek gezählt.</summary>
    public long Gespart => Eintrag.Gespart ?? 0;

    /// <summary>Was das Konvertieren gebracht hat, für die Einzelheiten. Gilt auch für ein Ergebnis, das noch wartet.</summary>
    /// <summary>Bei einem verworfenen Versuch dessen Einstellungen und Ergebnis.</summary>
    public string ErgebnisText => Eintrag.Konvertierte is { Originalgroesse: { } o } k
        ? $"Original {Anzeige.Groesse(o)} → {Anzeige.Groesse(k.Groesse)}, {100 - 100.0 * k.Groesse / o:0} % " + L("smaller", "kleiner") +
          (k.Info?.DauerSek is > 0 and var s ? $". {L("Data rate", "Datenrate")} {o * 8 / s / 1e6:0.0} → {k.Groesse * 8 / s / 1e6:0.0} Mbit/s" : "")
        : Eintrag.Versuch is { } v ? Anzeige.Versuch(v) : Eintrag.FruehererVersuch is { } f ? Anzeige.Versuch(f, frueher: true) : "";
    public Plakette? Bild => Bildqualitaet.Aus(Eintrag.Konvertierte?.Info) is { } b ? Anzeige.Bild(b) : null;
    public string BildText => Bildqualitaet.Aus(Eintrag.Konvertierte?.Info) is { } b ? Anzeige.BildText(b) : "";
    public string ErsparnisText => Ersparnis is > 0 and var e ? Anzeige.Groesse(e) : IstKonvertierung ? "–" : "";
    public string? ErsparnisErklaerung => !IstKonvertierung || Ersparnis > 0 ? null
        : Ersparnis is null ? L("Cannot be estimated. The run shows whether it saves anything.", "Lässt sich nicht schätzen. Der Lauf zeigt, ob es etwas spart.")
        : L("Already smaller than this quality level expects. The run shows whether it saves anything.", "Schon kleiner, als diese Qualitätsstufe erwartet. Der Lauf zeigt, ob es etwas spart.");

    // Ungelesen heißt: gleich groß wie D1. Ist sie anders groß, fehlt ihr der Vermerk, den D1 trägt.
    private Symbol Stand(Videodatei? d, Einordnung fehlt) => d is not null ? Symbole.Datei(d.Info is null && Eintrag.D1 is { } l && l.Groesse == d.Groesse ? l : d)
        : Eintrag.Einordnung == Einordnung.Unbekannt ? Symbole.Gesperrt : Symbole.Fehlt;
    private string Groesse(Videodatei? d) => d is not null ? Anzeige.Groesse(d.Groesse) : Eintrag.Einordnung == Einordnung.Unbekannt ? L("unknown", "unbekannt") : L("missing", "fehlt");

    public void Setze(Eintrag neu, GemeinsameEinstellungen regeln, Erfahrung erfahrung)
    {
        // Hat sich die Datei geändert, war die alte Auswahl für etwas anderes gedacht.
        if (neu.Kennung != Eintrag.Kennung) _ausgewaehlt = false;
        Eintrag = neu;
        Aktualisiere(regeln, erfahrung);
    }

    /// <returns>true, wenn sich dadurch die Zahlen an Ordnern und Filtern ändern.</returns>
    public bool SetzeSchlange(Schlangenstand neu)
    {
        if (neu == Schlange) return false;
        var vorher = Eingereiht;
        Schlange = neu;
        if (!Waehlbar) _ausgewaehlt = false;
        OnPropertyChanged(string.Empty);
        return vorher != Eingereiht;
    }

    /// <summary>Neu bewerten, nachdem eine Entscheidung oder Einstellung geändert wurde.</summary>
    public void Aktualisiere(GemeinsameEinstellungen regeln, Erfahrung erfahrung)
    {
        Plan = Aktionsregeln.Bestimme(Eintrag, regeln);
        Ersparnis = Plan.Aktion == SyncAktion.Konvertieren && (Eintrag.Original ?? Eintrag.Leitdatei) is var q
            ? erfahrung.Schaetze(q.Info, q.Groesse) : null;
        UntertitelHinweis = Untertitelpruefung.Fehlende((Eintrag.D1 ?? Eintrag.D2)?.Info ?? Eintrag.D2?.Info, regeln) is { Count: > 0 } f ? L($"No subtitles for the audio: {string.Join(", ", f)}", $"Kein Untertitel zum Ton: {string.Join(", ", f)}") : "";
        if (!Waehlbar) _ausgewaehlt = false;
        OnPropertyChanged(string.Empty);
    }
}
