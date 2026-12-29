using System.Globalization;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.App;

public enum Ton { Neutral, Leise, Gut, Hinweis, Warnung, Fehler }

/// <summary>Kurzer farbiger Text mit Symbol, Darstellung über die Vorlage in App.xaml.</summary>
public sealed record Plakette(string Text, Ton Ton, string Zeichen = "");

/// <summary>Texte und Zahlenformate der Oberfläche.</summary>
public static class Anzeige
{

    public static string Groesse(long bytes) => bytes <= 0 ? "" : Paarvergleich.Groesse(bytes);
    public static string Dauer(double sek) => Paarvergleich.Dauer(sek);
    public static string Zahl(int n) => n.ToString("N0", Kultur);

    public static string Anzahl(int n, string einzahl, string mehrzahl) => Zahl(n) + " " + (n == 1 ? einzahl : mehrzahl);

    public static string Ordner(string ordner) => ordner.Length == 0 ? L("(main folder)", "(Hauptordner)") : ordner;

    public static string Video(Videodatei d)
    {
        if (d.Info?.Video is not { } v) return d.Info is { Lesbar: false } ? L("not readable", "nicht lesbar") : "";
        var hdr = v.HatDolbyVision ? " DV" : v.Hdr10Plus ? " HDR10+" : v.IstHdr ? " HDR" : "";
        return $"{Codec(v.Codec)} {(v.LangeSeite >= 3000 ? "4K" : v.KurzeSeite + "p")}{hdr}";
    }

    public static string Codec(string codec) => codec switch
    {
        "hevc" => "HEVC",
        "h264" => "H.264",
        "mpeg2video" => "MPEG-2",
        "vc1" => "VC-1",
        "av1" => "AV1",
        _ => codec,
    };

    public static Plakette Zustand(Eintrag e)
    {
        var (text, ton) = e.Einordnung switch
        {
            Einordnung.Identisch => Unkonvertiert(e),
            Einordnung.Einzeln => e.D1!.IstKonvertiert ? (L("converted", "konvertiert"), Ton.Gut) : Unkonvertiert(e),
            Einordnung.Gleich => (L("converted on both sides", "auf beiden Seiten konvertiert"), Ton.Gut),
            Einordnung.Konvertiert or Einordnung.Ergebnis => e.SchlimmsteStufe switch
            {
                Stufe.Fehler => (L("converted, error", "konvertiert, Fehler"), Ton.Fehler),
                Stufe.Warnung => (L("converted, warning", "konvertiert, Warnung"), Ton.Warnung),
                _ => (e.Einordnung == Einordnung.Ergebnis ? L("result ready", "Ergebnis liegt bereit") : e.D1!.IstKonvertiert ? L("converted on D1", "auf D1 konvertiert") : L("converted on D2", "auf D2 konvertiert"), Ton.Gut),
            },
            Einordnung.Unmarkiert => (L("without marking", "ohne Markierung"), Ton.Warnung),
            Einordnung.Abweichend => (L("other version", "andere Fassung"), Ton.Warnung),
            Einordnung.ZweiFassungen => (L("two versions", "zwei Fassungen"), Ton.Warnung),
            Einordnung.NurD1 => (L("only on D1", "nur auf D1"), Ton.Neutral),
            Einordnung.NurD2 => (L("only on D2", "nur auf D2"), Ton.Neutral),
            Einordnung.Mehrdeutig => (L("ambiguous", "mehrdeutig"), Ton.Warnung),
            _ => (L("counterpart not readable", "Gegenstück nicht lesbar"), Ton.Fehler),
        };
        return new(text, ton, ton switch { Ton.Fehler => Symbole.Fehler.Zeichen, Ton.Warnung => Symbole.Warnung.Zeichen, Ton.Gut => Symbole.Fertig.Zeichen, _ => "" });

        static (string, Ton) Unkonvertiert(Eintrag e) =>
            e.Versuch is not null ? (L("checked, saves too little", "geprüft, spart zu wenig"), Ton.Neutral)
            : e.FruehererVersuch is not null ? (L("tried before", "schon einmal versucht"), Ton.Hinweis)
            : (e.D1!.IstGeprueft ? L("checked", "geprüft") : L("not converted", "nicht konvertiert"), Ton.Neutral);
    }

    /// <summary>"Geprüft am 24.12.2026 auf PROKYON mit Stufe Transparent: nvenc_h265_10bit, slowest, Wert 28, HandBrake 1.11.2. …"</summary>
    /// <param name="frueher">Gilt nicht mehr. Ob die Ersparnis genügt, steht dann in der Begründung des Plans.</param>
    public static string Versuch(Versuch v, bool frueher = false)
    {
        var wann = v.Zeit == default ? L("Checked", L("Checked", "Geprüft"))
            : L($"Checked on {Datum(v.Zeit.ToLocalTime())}", $"Geprüft am {Datum(v.Zeit.ToLocalTime())}") + (v.Rechner.Length > 0 ? L($" on {v.Rechner}", $" auf {v.Rechner}") : "");
        if (!v.Vollstaendig) return frueher ? "" : L($"{wann} with level {v.Stufe}, {v.Kurztext}. The settings of that time are not known.",
            $"{wann} mit Stufe {v.Stufe}, {v.Kurztext}. Die Einstellungen von damals sind nicht bekannt.");
        var ergebnis = v.Abgebrochen
            ? L($"Cancelled at {Groesse(v.Ergebnisgroesse)} of {Groesse(v.Groesse)} because it could no longer save enough",
                $"Abgebrochen bei {Groesse(v.Ergebnisgroesse)} von {Groesse(v.Groesse)}, weil es nicht mehr genug sparen konnte")
            : L($"Result {Groesse(v.Ergebnisgroesse)} instead of {Groesse(v.Groesse)}", $"Ergebnis {Groesse(v.Ergebnisgroesse)} statt {Groesse(v.Groesse)}") + (frueher ? "" : $", {v.Kurztext}");
        return L($"{wann} with level {v.Stufe}: {v.Encoder}, {v.Preset}, value {v.Wert}", $"{wann} mit Stufe {v.Stufe}: {v.Encoder}, {v.Preset}, Wert {v.Wert}") +
               $"{(v.HandBrake.Length > 0 ? $", HandBrake {v.HandBrake}" : "")}. {ergebnis}." + (frueher ? "" : " " + Wieder(v));
    }

    /// <summary>Wann eine geprüfte Datei wieder Kandidat wird, siehe <see cref="Kern.Konvertierung.Versuch.Gilt"/>.</summary>
    private static string Wieder(Versuch v) => Deutsch
        ? (v.Ersparnis is { } p ? p >= 1 ? $"Bei höchstens {Math.Floor(p):0} % Mindestersparnis, mit" : "Mit"
            : $"Bei weniger als {v.Mindestersparnis:0.#} % Mindestersparnis, mit") + $" einer sparsameren Stufe als {v.Stufe} oder mit \"Trotzdem konvertieren\" wird sie wieder Kandidat."
        : (v.Ersparnis is { } q ? q >= 1 ? $"With a minimum saving of at most {Math.Floor(q):0} %, with" : "With"
            : $"With a minimum saving below {v.Mindestersparnis:0.#} %, with") + $" a more economical level than {v.Stufe} or with “Convert anyway” it becomes a candidate again.";

    public static string Aktion(SyncAktion a) => a switch
    {
        SyncAktion.Konvertieren => L("Convert", "Konvertieren"),
        SyncAktion.NachD1Kopieren => L("Copy to D1", "Nach D1 kopieren"),
        SyncAktion.NachD2Kopieren => L("Copy to D2", "Nach D2 kopieren"),
        SyncAktion.D1Ersetzen => L("Replace on D1", "Auf D1 ersetzen"),
        SyncAktion.D2Ersetzen => L("Replace on D2", "Auf D2 ersetzen"),
        SyncAktion.AufD2Verschieben => L("Move on D2", "Auf D2 verschieben"),
        SyncAktion.BeideKopieren => L("Copy to both sides", "Auf beide Seiten kopieren"),
        SyncAktion.Vermerken => L("Note in the file", "In der Datei vermerken"),
        SyncAktion.Auslassen => L("Skipped", "Übersprungen"),
        SyncAktion.ErgebnisUebernehmen => L("Take result", "Ergebnis übernehmen"),
        SyncAktion.ErgebnisVerwerfen => L("Discard result", "Ergebnis verwerfen"),
        SyncAktion.Nachmarkieren => L("Add missing marking", "Markierung nachholen"),
        SyncAktion.Entscheiden => L("Decision needed", "Entscheidung nötig"),
        _ => L("Nothing to do", "Nichts zu tun"),
    };

    public static string Aktion(AktionsPlan p) => p.MitVerschieben ? Aktion(p.Aktion) + L(", move", ", verschieben") : Aktion(p.Aktion);

    public static string Grund(Entscheidungsgrund g) => g switch
    {
        Entscheidungsgrund.Fehler => L("Conversion faulty", "Konvertierung fehlerhaft"),
        Entscheidungsgrund.Warnung => L("Conversion with warning", "Konvertierung mit Warnung"),
        Entscheidungsgrund.DynamischesHdrVerloren => L("Dolby Vision / HDR10+ lost", "Dolby Vision / HDR10+ verloren"),
        Entscheidungsgrund.Unmarkiert => L("Without marking", "Ohne Markierung"),
        Entscheidungsgrund.AndereFassung => L("Other version", "Andere Fassung"),
        Entscheidungsgrund.ZweiFassungen => L("Two converted versions", "Zwei konvertierte Fassungen"),
        Entscheidungsgrund.Mehrdeutig => L("Name ambiguous", "Name mehrdeutig"),
        Entscheidungsgrund.UnsichereZuordnung => L("Match uncertain", "Zuordnung unsicher"),
        _ => "",
    };

    public static string Erklaerung(Entscheidungsgrund g) => g switch
    {
        Entscheidungsgrund.Fehler => L("Comparing with the original showed at least one error.", "Beim Vergleich mit dem Original ist mindestens ein Fehler aufgefallen."),
        Entscheidungsgrund.Warnung => L("The converted file is usable, but differs from the original in one respect.", "Die konvertierte Datei ist brauchbar, weicht aber in einem Punkt vom Original ab."),
        Entscheidungsgrund.DynamischesHdrVerloren =>
            L("The conversion via the GPU kept only HDR10. If the original is replaced, the dynamic HDR data is gone for good.", "Die Konvertierung über die GPU hat nur HDR10 erhalten. Wird das Original ersetzt, sind die dynamischen HDR-Daten endgültig weg."),
        Entscheidungsgrund.Unmarkiert =>
            L("One file is HEVC and much smaller, but carries no marking of the converter. Probably converted, not checked.", "Eine Datei ist HEVC und deutlich kleiner, trägt aber keine Markierung des Konverters. Vermutlich konvertiert, nicht geprüft."),
        Entscheidungsgrund.AndereFassung =>
            L("Both files are unmarked and of different size. It may be another version or an incomplete copy.", "Beide Dateien sind unmarkiert und verschieden groß. Das kann eine andere Fassung oder eine unvollständige Kopie sein."),
        Entscheidungsgrund.ZweiFassungen => L("There is a converted file on both sides, but not the same one.", "Auf beiden Seiten liegt eine konvertierte Datei, aber nicht dieselbe."),
        Entscheidungsgrund.Mehrdeutig => L("Several files have the same name. Choose which belong together.", "Mehrere Dateien tragen denselben Namen. Wähle, welche zusammengehören."),
        Entscheidungsgrund.UnsichereZuordnung => L("Only the name matches. Folder, size and duration do not fit together.", "Nur der Name stimmt überein. Ordner, Größe und Laufzeit passen nicht zusammen."),
        _ => "",
    };

    /// <summary>Wozu eine Ansicht da ist, in einem Atemzug.</summary>
    public static string Kurztext(ViewModels.Ansicht a, bool nurEine, int tage) => a switch
    {
        ViewModels.Ansicht.Bibliothek => Deutsch
            ? (nurEine ? "Hier siehst du jede Datei und was damit geplant ist. " : "Hier siehst du jede Datei auf D1 und D2 und was damit geplant ist. ") +
              "Kreuze Ordner oder Dateien an und starte unten rechts. Vorher siehst du noch einmal, was geschieht."
            : (nurEine ? "Here you see every file and what is planned for it. " : "Here you see every file on D1 and D2 and what is planned for it. ") +
              "Tick folders or files and start at the bottom right. Before that you see once more what will happen.",
        ViewModels.Ansicht.Entscheidungen => Deutsch
            ? (nurEine ? "Hier liegen nur Ergebnisse, bei denen etwas aufgefallen ist. " : "Hier liegt nur, was nicht eindeutig ist. ") +
              "Deine Wahl ändert noch nichts, das geschieht erst mit „Jetzt ausführen“."
            : (nurEine ? "Only results where something stood out are here. " : "Only what is not clear-cut is here. ") +
              "Your choice changes nothing yet, that only happens with “Run now”.",
        ViewModels.Ansicht.Warteschlange => nurEine
            ? L("Conversions run here. If you close the app, they wait here until you choose “Start converting”.",
                "Hier laufen die Konvertierungen. Schließt du die App, warten sie hier weiter, bis du „Konvertieren starten“ wählst.")
            : L("Copies and conversions run here. If you close the app, conversions wait here until you choose “Start converting”. Copies you queue again.",
                "Hier laufen Kopien und Konvertierungen. Schließt du die App, warten Konvertierungen hier weiter, bis du „Konvertieren starten“ wählst. Kopien stellst du neu ein."),
        ViewModels.Ansicht.Sicherungen => L($"Replaced originals stay here until you delete them, even after the {tage} days have passed. Only then is their space freed.",
            $"Hier liegen ersetzte Originale, bis du sie löschst, auch nach Ablauf der {tage} Tage. Erst dann wird ihr Platz frei."),
        ViewModels.Ansicht.Einstellungen => L("On the left is what applies only to this computer, on the right what applies to everyone using the same library. It takes effect with “Save”.",
            "Links steht, was nur für diesen Rechner gilt, rechts, was für alle an derselben Bibliothek gilt. Gültig wird es mit „Speichern“."),
        _ => "",
    };

    public static Plakette Ergebnis(Erledigt e) => e.Ausgang switch
    {
        Ausgang.Ersetzt => Kleiner(e.VorherBytes, e.NachherBytes),
        Ausgang.Bereitgelegt => new(L("for decision", "zur Entscheidung"), Ton.Warnung, Symbole.Entscheiden.Zeichen),
        Ausgang.Verworfen => new(L("saves too little", "spart zu wenig"), Ton.Neutral, Symbole.Uebersprungen.Zeichen),
        _ => new(L("failed", "fehlgeschlagen"), Ton.Fehler, Symbole.Fehler.Zeichen),
    };

    // --- In der Datei vermerkt: die Tags von ShrinkSync und die Angaben einer eigenen Aufnahme, sonst nur mit VLC zu sehen ---

    /// <summary>Reihenfolge und Bezeichnung. CV_VERSION sagt nur, dass konvertiert wurde, CV_VMAF_MITTEL steht bei CV_VMAF.</summary>
    private static readonly (string Tag, string Name)[] Tagnamen =
    [
        ("CV_DATUM", L("Converted", "Konvertiert")), ("CV_RECHNER", L("Computer", "Rechner")), ("CV_APP", L("Program", "Programm")), ("CV_NACHTRAEGLICH", L("Afterwards", "Nachträglich")),
        ("CV_QUALITAET", L("Level", "Stufe")), ("CV_ENCODER", "Encoder"), ("CV_PRESET", "Preset"), ("CV_WERT", L("Value", "Wert")), ("CV_HANDBRAKE", "HandBrake"), ("CV_HDR", "HDR"),
        ("CV_QUELLE", "Original"), ("CV_QUELLE_GROESSE", L("Original size", "Originalgröße")), ("CV_QUELLE_VIDEO", L("Original picture", "Originalbild")), ("CV_VMAF", L("Picture quality", "Bildqualität")), ("CV_HINWEIS", L("Note", "Hinweis")),
        ("CV_GEPRUEFT", L("Checked", "Geprüft")), ("CV_GEPRUEFT_RECHNER", L("Computer", "Rechner")), ("CV_GEPRUEFT_APP", L("Program", "Programm")), ("CV_GEPRUEFT_ERGEBNIS", L("Result", "Ergebnis")),
        ("CV_GEPRUEFT_QUALITAET", L("Level", "Stufe")), ("CV_GEPRUEFT_ENCODER", "Encoder"), ("CV_GEPRUEFT_PRESET", "Preset"), ("CV_GEPRUEFT_WERT", L("Value", "Wert")),
        ("CV_GEPRUEFT_HANDBRAKE", "HandBrake"), ("CV_GEPRUEFT_GROESSE", L("Size before", "Größe davor")), ("CV_GEPRUEFT_ERGEBNIS_GROESSE", L("Result size", "Ergebnisgröße")),
        ("CV_GEPRUEFT_ERSPARNIS", L("Savings", "Ersparnis")), ("CV_GEPRUEFT_MINDESTERSPARNIS", L("Minimum savings", "Mindestersparnis")), ("CV_GEPRUEFT_ABGEBROCHEN", L("Cancelled", "Abgebrochen")),
        ("CV_GEPRUEFT_NACHTRAEGLICH", L("Added later", "Nachgetragen")),
    ];

    /// <summary>Die Datei, deren Vermerke die Einzelheiten zeigen: ein wartendes Ergebnis, sonst die konvertierte, sonst eine mit Vermerk.</summary>
    public static Videodatei? Vermerkt(Eintrag e) =>
        e.Ergebnis ?? e.KonvertiertInBibliothek ?? new[] { e.D1, e.D2 }.FirstOrDefault(d => d?.Info?.CvTags.Count > 0) ?? e.D1 ?? e.D2;

    /// <summary>Unbekannte CV-Tags stehen unter ihrem Namen da, etwa aus einer späteren Version.</summary>
    public static IReadOnlyList<Merkmal> Vermerke(Videodatei? d)
    {
        if (d?.Info is not { } info) return [];
        var tags = info.CvTags;
        List<Merkmal> liste = [.. Tagnamen.Where(t => tags.ContainsKey(t.Tag)).Select(t => new Merkmal(t.Name, Tagwert(t.Tag, tags[t.Tag], info), ""))];
        liste.AddRange(tags.Where(t => !Tagnamen.Any(n => n.Tag.Equals(t.Key, StringComparison.OrdinalIgnoreCase)) && t.Key is not ("CV_VERSION" or "CV_VMAF_MITTEL"))
            .OrderBy(t => t.Key).Select(t => new Merkmal(t.Key, t.Value, "")));
        if (!info.IstEigeneAufnahme) return liste;
        if (info.AufgenommenUtc is { } am) liste.Add(new(L("Recorded", "Aufgenommen"), Zeitpunkt(am.ToLocalTime()), ""));
        foreach (var (k, v) in info.Aufnahme.Where(a => !a.Key.Equals(MedienInfo.Zeitpunkt, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Key))
            if (Aufnahmename(k) is { } name && !liste.Any(m => m.Name == name && m.Links == v)) liste.Add(new(name, v, ""));
        return liste;
    }

    private static string Tagwert(string tag, string wert, MedienInfo info) => tag switch
    {
        "CV_DATUM" or "CV_GEPRUEFT" when DateTime.TryParse(wert, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) => Zeitpunkt(t.ToLocalTime()),
        _ when tag.EndsWith("GROESSE", StringComparison.Ordinal) && long.TryParse(wert, out var b) => Groesse(b),
        "CV_VMAF" => Bildqualitaet.Aus(info) is { } q ? L($"mean {q.Mittel:0}, weakest point {q.Tief:0} (VMAF)", $"im Schnitt {q.Mittel:0}, schwächste Stelle {q.Tief:0} (VMAF)")
            : L($"weakest point {wert} (VMAF, old measurement)", $"schwächste Stelle {wert} (VMAF, alte Messung)"),
        "CV_GEPRUEFT_ERSPARNIS" or "CV_GEPRUEFT_MINDESTERSPARNIS" => wert.EndsWith('%') ? wert : wert + " %",
        "CV_NACHTRAEGLICH" or "CV_GEPRUEFT_ABGEBROCHEN" when wert == "1" => L("yes", "ja"),
        _ => wert,
    };

    /// <summary>Handys schreiben dieselbe Angabe oft zweimal, einmal mit ihrem eigenen Namen.</summary>
    private static string Aufnahmename(string tag) => tag.ToLowerInvariant().Replace("com.apple.quicktime.", "").Replace("com.android.", "") switch
    {
        "location" or "location.iso6709" => L("Location", "Ort"),
        "make" or "manufacturer" => L("Manufacturer", "Hersteller"),
        "model" => L("Device", "Gerät"),
        "software" => "Software",
        "creationdate" => L("Recorded (device)", "Aufgenommen (Gerät)"),
        "version" => "Android",
        _ => tag,
    };

    public static Plakette Kleiner(long vorher, long nachher) => new(L($"{100 - 100.0 * nachher / vorher:0} % smaller", $"{100 - 100.0 * nachher / vorher:0} % kleiner"), Ton.Gut, Symbole.Fertig.Zeichen);

    // --- Bildqualität: eine Bewertung statt des VMAF-Werts, der allein kaum jemandem etwas sagt ---

    public static Plakette Bild(Bildqualitaet b) => b.Guete switch
    {
        Bildguete.SehrGut => new(L("Picture very good", "Bild sehr gut"), Ton.Gut),
        Bildguete.Gut => new(L("Picture good", "Bild gut"), Ton.Neutral),
        _ => new(L("Check picture", "Bild ansehen"), Ton.Warnung, Symbole.Warnung.Zeichen),
    };
    public static Plakette BildNichtMessbar => new(L("Picture not measurable", "Bild nicht messbar"), Ton.Leise);

    public static string BildText(Bildqualitaet b) => b.Guete switch
    {
        Bildguete.SehrGut => L("During playback there is practically no visible difference from the original.", "Beim Abspielen ist praktisch kein Unterschied zum Original zu sehen."),
        Bildguete.Gut => L("Differences show at most in a direct comparison.", "Unterschiede fallen höchstens im direkten Vergleich auf."),
        _ => L("The result could be visibly worse than the original. Have a look with “Compare pictures”.", "Das Ergebnis könnte sichtbar schlechter sein als das Original. Sieh es dir mit „Bild vergleichen“ an."),
    } + L($"\nMeasured at up to five points: mean {b.Mittel:0} of 100, weakest point {b.Tief:0} (VMAF). 100 = indistinguishable.",
        $"\nGerechnet an bis zu fünf Stellen: im Schnitt {b.Mittel:0} von 100, schwächste Stelle {b.Tief:0} (VMAF). 100 = nicht zu unterscheiden.");
    public static string BildNichtMessbarText => L("There is no suitable measuring method for HDR. Nothing can be measured either in almost black or very uniform pictures, such as only sky.\n" +
        "This says nothing about the quality. “Compare pictures” shows you whether everything is right.",
        "Für HDR gibt es kein passendes Messverfahren. Auch bei fast schwarzen oder sehr gleichmäßigen Bildern, etwa nur Himmel, lässt sich nichts messen.\n" +
        "Über die Qualität sagt das nichts. Ob alles stimmt, zeigt dir „Bild vergleichen“.");
}
