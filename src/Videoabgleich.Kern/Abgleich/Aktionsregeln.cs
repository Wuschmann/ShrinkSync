using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Abgleich;

/// <param name="MitVerschieben">Zusätzlich auf D2 an den Ort von D1 verschieben.</param>
/// <param name="Begruendung">Warum eine Datei ausgelassen wird.</param>
public readonly record struct AktionsPlan(SyncAktion Aktion, bool MitVerschieben = false,
    Entscheidungsgrund Grund = Entscheidungsgrund.Keiner, string? Begruendung = null);

/// <summary>Einzige Stelle, an der die Sync-Regeln stehen.</summary>
public static class Aktionsregeln
{
    public static AktionsPlan Bestimme(Eintrag e, GemeinsameEinstellungen regeln)
    {
        var grund = BrauchtEntscheidung(e, regeln);
        if (grund != Entscheidungsgrund.Keiner)
            return new(NachEntscheidung(e), e.AndererOrdner && e.Entscheidung is
                Entscheidung.D1Behalten or Entscheidung.D2Behalten or Entscheidung.NeuKonvertieren or Entscheidung.ErgebnisUebernehmen, grund);

        return e.Einordnung switch
        {
            Einordnung.NurD1 => new(SyncAktion.NachD2Kopieren),
            Einordnung.NurD2 => new(SyncAktion.NachD1Kopieren),
            Einordnung.Identisch => Unkonvertiert(e, regeln),
            Einordnung.Einzeln => e.D1!.IstKonvertiert ? new(SyncAktion.Keine) : Unkonvertiert(e, regeln),
            Einordnung.Gleich => new(e.AndererOrdner ? SyncAktion.AufD2Verschieben : SyncAktion.Keine),
            Einordnung.Konvertiert => new(
                e.D1!.IstKonvertiert ? SyncAktion.D2Ersetzen : SyncAktion.D1Ersetzen, e.AndererOrdner),
            Einordnung.Ergebnis => new(SyncAktion.ErgebnisUebernehmen, e.AndererOrdner),
            _ => new(SyncAktion.Keine),
        };
    }

    /// <summary>Darf der Benutzer die Datei konvertieren lassen, auch wenn der Plan etwas anderes vorsieht? Eine einseitige
    /// Datei spart sich dann das Kopieren des Originals.</summary>
    public static bool KannKonvertieren(Eintrag e, GemeinsameEinstellungen regeln) =>
        e.Einordnung is Einordnung.Identisch or Einordnung.NurD1 or Einordnung.NurD2 or Einordnung.Einzeln &&
        e.Original?.Info?.Video is { Breite: > 0 } v && Rechenplan.HdrAusschluss(v, regeln) is null;

    private static AktionsPlan Unkonvertiert(Eintrag e, GemeinsameEinstellungen regeln)
    {
        // Gibt es nur eine Bibliothek, steht die Datei für beide Seiten.
        var (d1, d2) = (e.D1!, e.D2 ?? e.D1!);
        var leit = d1.Info is null ? d2 : d1;
        string? grund = null;
        if (leit.Info?.Video is { } v && Rechenplan.HdrAusschluss(v, regeln) is { } hdr)
        {
            if (v.HatDynamischesHdr && (Fehlt(d1, d => d.IstGeprueft) || Fehlt(d2, d => d.IstGeprueft)))
                return new(SyncAktion.Vermerken, e.AndererOrdner, Begruendung: hdr);
            grund = hdr;
        }
        else if (leit.Info is { Lesbar: false } i) grund = L($"not readable: {i.Fehler}", $"nicht lesbar: {i.Fehler}");
        else if (e.Versuch is { } versuch)
        {
            grund = L($"checked with level {versuch.Stufe}, {versuch.Kurztext}", $"mit Stufe {versuch.Stufe} geprüft, {versuch.Kurztext}");
            // Ältere Vermerke kennen die Einstellungen nicht, in die Datei kommen nur vollständige.
            if (versuch.Vollstaendig && (Fehlt(d1, d => Versuch.Aus(d)?.Zeit == versuch.Zeit) || Fehlt(d2, d => Versuch.Aus(d)?.Zeit == versuch.Zeit)))
                return new(SyncAktion.Vermerken, e.AndererOrdner, Begruendung: grund);
        }

        if (grund is null) return new(SyncAktion.Konvertieren, e.AndererOrdner, Begruendung: e.FruehererVersuch?.Wiedertext(regeln));
        return e.AndererOrdner ? new(SyncAktion.AufD2Verschieben) : new(SyncAktion.Auslassen, Begruendung: grund);

        // Bei gleicher Größe wird D2 nicht gelesen, dann gilt der Stand von D1. Ist D2 ungelesen, aber anders groß, fehlt ihr
        // der Vermerk, den D1 trägt.
        bool Fehlt(Videodatei d, Func<Videodatei, bool> hat) =>
            d.KannTagsTragen && !(d == d1 || d.Info is not null ? hat(d) : d.Groesse == d1.Groesse && hat(d1));
    }

    private static Entscheidungsgrund BrauchtEntscheidung(Eintrag e, GemeinsameEinstellungen regeln)
    {
        switch (e.Einordnung)
        {
            case Einordnung.Mehrdeutig: return Entscheidungsgrund.Mehrdeutig;
            case Einordnung.NurD1 or Einordnung.NurD2 or Einordnung.Einzeln or Einordnung.Unbekannt: return Entscheidungsgrund.Keiner;
        }
        if (e.ZuordnungUnsicher) return Entscheidungsgrund.UnsichereZuordnung;

        return e.Einordnung switch
        {
            Einordnung.Unmarkiert => Entscheidungsgrund.Unmarkiert,
            Einordnung.Abweichend => Entscheidungsgrund.AndereFassung,
            Einordnung.ZweiFassungen => Entscheidungsgrund.ZweiFassungen,
            Einordnung.Konvertiert or Einordnung.Ergebnis => e.SchlimmsteStufe switch
            {
                Stufe.Fehler => Entscheidungsgrund.Fehler,
                Stufe.Warnung => Entscheidungsgrund.Warnung,
                _ => regeln.DynamischesHdrVorlegen && e.DynamischesHdrVerloren ? Entscheidungsgrund.DynamischesHdrVerloren : Entscheidungsgrund.Keiner,
            },
            _ => Entscheidungsgrund.Keiner,
        };
    }

    private static SyncAktion NachEntscheidung(Eintrag e) => e.Entscheidung switch
    {
        Entscheidung.D1Behalten => SyncAktion.D2Ersetzen,
        Entscheidung.D2Behalten => SyncAktion.D1Ersetzen,
        Entscheidung.NeuKonvertieren => SyncAktion.Konvertieren,
        Entscheidung.VerschiedeneInhalte => SyncAktion.BeideKopieren,
        Entscheidung.ErgebnisUebernehmen => SyncAktion.ErgebnisUebernehmen,
        Entscheidung.ErgebnisVerwerfen => SyncAktion.ErgebnisVerwerfen,
        Entscheidung.MarkierungNachholen => SyncAktion.Nachmarkieren,
        _ => SyncAktion.Entscheiden,
    };

    /// <summary>Was der Benutzer in diesem Fall wählen kann.</summary>
    public static IEnumerable<Entscheidung> Moeglich(Eintrag e, GemeinsameEinstellungen regeln)
    {
        var grund = BrauchtEntscheidung(e, regeln);
        if (grund == Entscheidungsgrund.Keiner) yield break;
        if (grund is Entscheidungsgrund.Mehrdeutig or Entscheidungsgrund.UnsichereZuordnung)
        {
            yield return Entscheidung.GehoertZusammen;
            yield return Entscheidung.VerschiedeneInhalte;
        }
        else
        {
            if (e.Einordnung == Einordnung.Ergebnis)
            {
                // Ohne Markierung in der Datei soll nichts ein Original ersetzen.
                yield return e.Ergebnis!.IstUngetaggt ? Entscheidung.MarkierungNachholen : Entscheidung.ErgebnisUebernehmen;
                yield return Entscheidung.ErgebnisVerwerfen;
            }
            else
            {
                if (Unmarkierte(e) is not null) yield return Entscheidung.MarkierungNachholen;
                if (!e.D1!.IstUngetaggt) yield return Entscheidung.D1Behalten;
                if (!e.D2!.IstUngetaggt) yield return Entscheidung.D2Behalten;
            }
            // Ohne Original gibt es nichts, woraus neu konvertiert werden könnte.
            if (grund is Entscheidungsgrund.Fehler or Entscheidungsgrund.Warnung or Entscheidungsgrund.DynamischesHdrVerloren or Entscheidungsgrund.Unmarkiert
                && e.Original?.Info?.Video is { } v && Rechenplan.HdrAusschluss(v, regeln) is null)
                yield return Entscheidung.NeuKonvertieren;
        }
        yield return Entscheidung.Zurueckgestellt;
    }

    /// <summary>Die Datei, der die Markierung fehlt: mit Zusatz [ungetaggt] oder HEVC ohne Tags.</summary>
    public static Videodatei? Unmarkierte(Eintrag e)
    {
        var d = e.Ergebnis is { IstUngetaggt: true } r ? r : e.D1 is { IstUngetaggt: true } a ? a : e.D2 is { IstUngetaggt: true } b ? b
            : e.Einordnung == Einordnung.Unmarkiert ? e.D1!.Groesse < e.D2!.Groesse ? e.D1 : e.D2 : null;
        return d is { KannTagsTragen: true } ? d : null;
    }
}
