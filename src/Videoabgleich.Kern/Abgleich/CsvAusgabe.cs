using System.Text;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;

namespace Videoabgleich.Kern.Abgleich;

/// <summary>Der Abgleich als CSV für Excel, eine Zeile je Eintrag. Mehrdeutige Dateien erhalten je eine eigene Zeile.
/// Bei nur einer Bibliothek entfällt, was D2 betrifft.</summary>
public static class CsvAusgabe
{
    private static string[] Spalten => [L("Resolution", "Auflösung"), L("Frame rate", "Bildrate"), L("Duration", "Laufzeit"), "HDR"];
    /// <summary>Was das Konvertieren gebracht hat, laut der Markierung in der Datei.</summary>
    private static string[] Ergebnisspalten => ["Original MB", L("Saved MB", "Gespart MB"), L("Picture", "Bild"), L("VMAF mean", "VMAF Mittel"), L("VMAF weakest point", "VMAF schwächste Stelle")];

    public static void Schreibe(string datei, IReadOnlyCollection<Eintrag> eintraege, GemeinsameEinstellungen regeln, Func<SyncAktion, string> aktionsname)
    {
        List<string> zeilen = [eintraege.Any(e => e.EineBibliothek)
            ? Protokoll.Csv([L("Category", "Kategorie"), "Status", L("Planned action", "Geplante Aktion"), "Name", L("Folder", "Ordner"), "MB", L("Savings %", "Ersparnis %"), .. Ergebnisspalten, .. Spalten,
                "Audio", L("Subtitles", "Untertitel"), L("Chapters", "Kapitel"), L("Findings", "Befunde"), L("Path", "Pfad"), L("Subtitles missing for", "Untertitel fehlen für")])
            : Protokoll.Csv([L("Category", "Kategorie"), "Status", L("Planned action", "Geplante Aktion"), "Name", L("Folder", "Ordner"), "D1 MB", "D2 MB", L("Savings %", "Ersparnis %"), .. Ergebnisspalten, .. Spalten,
                "Audio D1/D2", L("Subtitles D1/D2", "Untertitel D1/D2"), L("Chapters D1/D2", "Kapitel D1/D2"), L("Findings", "Befunde"), L("D1 path", "D1 Pfad"), L("D2 path", "D2 Pfad"), L("Subtitles missing for", "Untertitel fehlen für")])];
        foreach (var e in eintraege)
        {
            var aktion = Aktionsregeln.Bestimme(e, regeln);
            var text = aktionsname(aktion.Aktion) + (aktion.Begruendung is { } b ? $" ({b})" : "");
            if (e.Kandidaten.Count > 0)
                foreach (var d in e.Kandidaten) zeilen.Add(Zeile(e, text, d.Seite == Seite.D1 ? d : null, d.Seite == Seite.D2 ? d : null, regeln));
            else zeilen.Add(Zeile(e, text, e.D1, e.D2, regeln));
        }
        File.WriteAllLines(datei, zeilen, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string Zeile(Eintrag e, string aktion, Videodatei? d1, Videodatei? d2, GemeinsameEinstellungen regeln)
    {
        var (q, z) = (e.Original?.Groesse, e.Konvertierte?.Groesse);
        var eine = e.EineBibliothek;
        var art = e.Einordnung != Einordnung.Einzeln ? Kategorie(e.Einordnung) : d1!.IstKonvertiert ? L("Converted", "Konvertiert") : d1.IstGeprueft ? L("Checked", "Geprüft") : "Original";
        return Protokoll.Csv([art, Status(e), aktion, (d1 ?? d2)!.Name, (d1 ?? d2)!.Ordner, Mb(d1), .. eine ? [] : (string[])[Mb(d2)],
            q > 0 && z is not null ? $"{100 - 100.0 * z.Value / q.Value:0.0}" : "",
            .. Ergebnis(e.KonvertiertInBibliothek),
            .. Spalten.Select(s => e.Merkmale.FirstOrDefault(m => m.Name == s) is not { } m ? "" : m.Links == m.Rechts || m.Rechts.Length == 0 ? m.Links : $"{m.Links} / {m.Rechts}"),
            Anzahl(i => i.Audio.Count), Anzahl(i => i.Untertitel.Count), Anzahl(i => i.Kapitel),
            e.Befunde.Any(b => b.Stufe != Stufe.Info) ? string.Join(" | ", e.Befunde.Where(b => b.Stufe != Stufe.Info).Select(b => $"{Stufenname(b.Stufe)}: {b.Text}")) : e.Hinweis,
            d1?.RelativerPfad ?? "", .. eine ? [] : (string[])[d2?.RelativerPfad ?? ""], string.Join(", ", Untertitelpruefung.Fehlende(d1?.Info ?? d2?.Info, regeln))]);

        // Gleiche Kopien wurden nur auf D1 gelesen.
        string Anzahl(Func<MedienInfo, int> n) => eine ? d1?.Info is { } i ? $"{n(i)}" : "" : $"{(d1?.Info is { } a ? n(a) : "-")}/{((d2?.Info ?? (d2 is null ? null : d1?.Info)) is { } b ? n(b) : "-")}";
        static string Mb(Videodatei? d) => d is null ? "" : $"{d.Groesse / 1048576.0:0.0}";
        static string[] Ergebnis(Videodatei? k) => k is null ? ["", "", "", "", ""] :
        [
            k.Originalgroesse is { } o ? $"{o / 1048576.0:0.0}" : "", k.Gespart is { } g ? $"{g / 1048576.0:0.0}" : "",
            .. Bildqualitaet.Aus(k.Info) is { } b ? (string[])[Bildwort(b.Guete), $"{b.Mittel:0.0}", $"{b.Tief:0.0}"] : ["", "", ""],
        ];
    }

    private static string Bildwort(Bildguete g) => g switch { Bildguete.SehrGut => L("very good", "sehr gut"), Bildguete.Gut => L("good", "gut"), _ => L("have a look", "ansehen") };

    // Deutsch bleiben die Namen der Aufzählung.
    private static string Kategorie(Einordnung e) => L(e switch
    {
        Einordnung.Identisch => "Identical", Einordnung.Gleich => "Same", Einordnung.Konvertiert => "Converted",
        Einordnung.Unmarkiert => "Unmarked", Einordnung.Abweichend => "Different", Einordnung.ZweiFassungen => "TwoVersions",
        Einordnung.Ergebnis => "Result", Einordnung.NurD1 => "OnlyD1", Einordnung.NurD2 => "OnlyD2", Einordnung.Einzeln => "Single",
        Einordnung.Mehrdeutig => "Ambiguous", _ => "Unknown",
    }, $"{e}");

    private static string Stufenname(Stufe s) => s switch { Stufe.Fehler => L("Error", "Fehler"), Stufe.Warnung => L("Warning", "Warnung"), _ => "Info" };

    public static string Status(Eintrag e) => e.Einordnung is not (Einordnung.Konvertiert or Einordnung.Ergebnis) ? ""
        : e.SchlimmsteStufe is Stufe.Fehler ? L("Error", "Fehler") : e.SchlimmsteStufe is Stufe.Warnung ? L("Warning", "Warnung") : "OK";
}
