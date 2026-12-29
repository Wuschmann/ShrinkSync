using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.App.ViewModels;

/// <summary>Ein Schritt des üblichen Ablaufs, für die Leiste über der Bibliothek und für die Hilfe.</summary>
/// <param name="Filter">In der Bibliothek zeigt der Schritt nur diese Dateien.</param>
public sealed record Schritt(int Nummer, Symbol Symbol, string Titel, string Erklaerung, Ansicht Ansicht, Gruppe? Filter = null)
{
    /// <summary>Aktuelle Zahlen, zum Beispiel "12 offen".</summary>
    public string Stand { get; init; } = "";
    /// <summary>Steht leise neben dem Titel, beim Konvertieren was es schon gespart hat.</summary>
    public string Zusatz { get; init; } = "";
    public bool Erledigt { get; init; }
    /// <summary>Dieser Schritt wird gerade empfohlen.</summary>
    public bool Jetzt { get; init; }
}

/// <summary>Zeigt, wo man steht und was als Nächstes sinnvoll ist. Nur eine Empfehlung, gesperrt wird nichts.</summary>
public sealed partial class AblaufViewModel(HauptViewModel haupt) : ObservableObject
{
    [ObservableProperty] private Schritt[] _schritte = [];
    [ObservableProperty] private string _naechstes = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HatZiel))] private Schritt? _ziel;
    public bool HatZiel => Ziel is not null;

    public static Schritt[] Alle(bool nurEine, int tage) => nurEine ?
    [
        new(1, Symbole.Einlesen, L("Scan", "Einlesen"), L("Reads the library and shows where converting is worthwhile. Nothing changes. The first time takes longer, after that the app reads only what is new. Start it at the bottom left.", "Liest die Bibliothek und zeigt, wo sich das Konvertieren lohnt. Dabei ändert sich nichts. Das erste Mal dauert länger, danach liest die App nur Neues. Gestartet wird unten links."), Ansicht.Bibliothek),
        new(2, Symbole.Konvertieren, L("Convert", "Konvertieren"), L("Converts originals to HEVC and checks every result. If it has no findings, it replaces the original. By default, files with Dolby Vision or HDR10+ stay as they are.", "Wandelt Originale nach HEVC um und prüft jedes Ergebnis. Ist es ohne Befund, ersetzt es das Original. Dateien mit Dolby Vision oder HDR10+ bleiben in der Grundeinstellung, wie sie sind."), Ansicht.Bibliothek, Gruppe.Auszufuehren),
        new(3, Symbole.Entscheiden, L("Decide", "Entscheiden"), L("If something stood out in a result, such as a missing audio track or a different duration, the original stays and you decide.", "Ist an einem Ergebnis etwas aufgefallen, etwa eine fehlende Tonspur oder eine andere Laufzeit, bleibt das Original, und du entscheidest."), Ansicht.Entscheidungen),
        new(4, Symbole.Sichern, L("Free up space", "Platz freigeben"), L($"The replaced originals stay in the backup for {tage} days, on the same drive. Space is only freed when you delete them. Check samples in the picture comparison first.",
            $"Die ersetzten Originale liegen {tage} Tage in der Sicherung, auf demselben Laufwerk. Platz wird erst frei, wenn du sie löschst. Sieh dir vorher Stichproben im Bildvergleich an."), Ansicht.Sicherungen),
    ] :
    [
        new(1, Symbole.Einlesen, L("Compare", "Abgleichen"), L("Reads both libraries and compares them. Nothing changes. The first time takes longer, after that the app reads only what is new. Start it at the bottom left.", "Liest beide Bibliotheken und vergleicht sie. Dabei ändert sich nichts. Das erste Mal dauert länger, danach liest die App nur Neues. Gestartet wird unten links."), Ansicht.Bibliothek),
        new(2, Symbole.Entscheiden, L("Decide", "Entscheiden"), L("If a case is not clear-cut, for example with two different versions, you decide. The app plans everything else itself.", "Ist ein Fall nicht eindeutig, zum Beispiel bei zwei verschiedenen Fassungen, entscheidest du. Alles andere plant die App selbst."), Ansicht.Entscheidungen),
        new(3, Symbole.Ersetzen, L("Sync", "Synchronisieren"), L("Whatever is missing on one side is copied. A converted file replaces the original on the other side. If a file is in different folders, the location on D1 applies.", "Was auf einer Seite fehlt, wird kopiert. Eine konvertierte Datei ersetzt das Original auf der anderen Seite. Liegt eine Datei in verschiedenen Ordnern, gilt der Ort auf D1."), Ansicht.Bibliothek, Gruppe.Auszufuehren),
        new(4, Symbole.Konvertieren, L("Convert", "Konvertieren"), L("Converts originals to HEVC and checks every result. If it has no findings, it replaces the original on D1 and D2. By default, files with Dolby Vision or HDR10+ stay as they are.", "Wandelt Originale nach HEVC um und prüft jedes Ergebnis. Ist es ohne Befund, ersetzt es das Original auf D1 und D2. Dateien mit Dolby Vision oder HDR10+ bleiben in der Grundeinstellung, wie sie sind."), Ansicht.Bibliothek, Gruppe.Konvertieren),
        new(5, Symbole.Sichern, L("Check", "Kontrollieren"), L($"The replaced originals stay in the backup for {tage} days. Compare samples in the picture and then delete what you no longer need.",
            $"Die ersetzten Originale liegen {tage} Tage in der Sicherung. Vergleiche Stichproben im Bild und lösche dann, was du nicht mehr brauchst."), Ansicht.Sicherungen),
    ];

    /// <summary>Nach jeder Änderung an Plan, Warteschlange oder Sicherungen.</summary>
    public void Aktualisiere()
    {
        if (!haupt.HatErgebnis) return;
        var (w, s, eine) = (haupt.Warteschlange, haupt.Sicherungen, haupt.NurEine);
        var offen = haupt.Zeilen.Where(z => z.Waehlbar).ToList();
        List<EintragZeile> sync = [.. offen.Where(z => z.IstSync)], konv = [.. offen.Where(z => z.IstKonvertierung)];
        var entscheiden = haupt.OffeneEntscheidungen;
        var ersparnis = konv.Sum(z => z.Ersparnis ?? 0);
        var menge = sync.Sum(z => z.Kopiermenge);
        var summe = haupt.Zeilen.Sum(z => z.Gespart);
        var gespart = summe > 0 ? L($"{Anzeige.Groesse(summe)} saved", $"{Anzeige.Groesse(summe)} gespart") : "";
        var bisher = summe > 0 ? L($" So far converting has saved {Anzeige.Groesse(summe)}{(eine ? "" : " per library")}.", $" Bisher hat das Konvertieren {Anzeige.Groesse(summe)}{(eine ? "" : " je Bibliothek")} gespart.") : "";

        var alle = Alle(eine, haupt.Sitzung.Einstellungen.Gemeinsam.SicherungTage).Select(x => x switch
        {
            { Nummer: 1 } => x with { Stand = haupt.StandText, Erledigt = true },
            { Ansicht: Ansicht.Entscheidungen } => x with { Stand = entscheiden == 0 ? L("nothing open", "nichts offen") : L($"{Anzeige.Zahl(entscheiden)} open", $"{Anzeige.Zahl(entscheiden)} offen"), Erledigt = entscheiden == 0 },
            { Ansicht: Ansicht.Sicherungen } => x with { Stand = s.Anzahl == 0 ? L("no originals yet", "noch keine Originale") : $"{Anzeige.Anzahl(s.Anzahl, L("file", "Datei"), L("files", "Dateien"))}, {Anzeige.Groesse(s.Bytes)}" },
            _ when eine => Arbeit(x, offen.Count, ersparnis > 0 ? L($"saves about {Anzeige.Groesse(ersparnis)}", $"spart etwa {Anzeige.Groesse(ersparnis)}") : "", gespart),
            { Filter: Gruppe.Konvertieren } => Arbeit(x, konv.Count, ersparnis > 0 ? L($"saves about {Anzeige.Groesse(ersparnis)}", $"spart etwa {Anzeige.Groesse(ersparnis)}") : "", gespart),
            _ => Arbeit(x, sync.Count, menge > 0 ? Anzeige.Groesse(menge) : ""),
        }).ToArray();

        var (text, nummer) = Empfiehl();
        for (var i = 0; i < alle.Length; i++) if (alle[i].Nummer == nummer) alle[i] = alle[i] with { Jetzt = true };
        if (!alle.SequenceEqual(Schritte)) Schritte = alle;
        Naechstes = text;

        // Beim Konvertieren steht immer, was es schon gebracht hat, neben dem Titel. In der Zeile darunter wäre kein Platz.
        Schritt Arbeit(Schritt x, int n, string zusatz, string gespart = "") => x with
        {
            Stand = n > 0 ? Anzeige.Anzahl(n, L("file", "Datei"), L("files", "Dateien")) + (zusatz.Length > 0 ? ", " + zusatz : "")
                : w.Anzahl > 0 ? L($"{Anzeige.Zahl(w.Anzahl)} in progress", $"{Anzeige.Zahl(w.Anzahl)} in Arbeit") : L("nothing open", "nichts offen"),
            Zusatz = gespart,
            Erledigt = n == 0 && w.Anzahl == 0,
        };

        (string, int) Empfiehl()
        {
            var schlange = new Schritt(0, Symbole.Konvertieren, "", "", Ansicht.Warteschlange);
            (Ziel, var was) = (null, "");
            if (w.Stoerung.Length > 0) (Ziel, was) = (schlange, L($"Converting has stopped. {w.Stoerung}", $"Das Konvertieren steht. {w.Stoerung}"));
            else if (w.WartendeAuftraege > 0 && !w.Laeuft && !haupt.StelltEin && haupt.Sitzung.Konverter is not { Laeuft: true, HaeltAn: false })
                (Ziel, was) = (schlange, L($"{Anzeige.Anzahl(w.WartendeAuftraege, "job is", "jobs are")} waiting in the queue, but converting is paused. You can start it there.",
                    $"{Anzeige.Anzahl(w.WartendeAuftraege, "Auftrag wartet", "Aufträge warten")} in der Warteschlange, aber das Konvertieren macht Pause. Dort lässt es sich starten."));
            else if (entscheiden > 0)
                (Ziel, was) = (alle.First(x => x.Ansicht == Ansicht.Entscheidungen), L($"{Anzeige.Anzahl(entscheiden, "case needs", "cases need")} your decision. ", $"{Anzeige.Anzahl(entscheiden, "Fall braucht", "Fälle brauchen")} deine Entscheidung. ") +
                    (eine ? L("Something stood out in the result, the original is still there.", "Am Ergebnis ist etwas aufgefallen, das Original ist noch da.")
                    : sync.Count > 0 ? L("You can also sync everything else first.", "Alles andere kannst du auch vorher synchronisieren.")
                    : offen.Count > 0 ? L("You can also convert everything else first.", "Alles andere kannst du auch vorher konvertieren.") : L("Everything else is done.", "Alles andere ist erledigt.")));
            else if (!eine && sync.Count > 0)
                (Ziel, was) = (alle[2], L($"Sync {Anzeige.Anzahl(sync.Count, "file", "files")}{(menge > 0 ? $", transfers {Anzeige.Groesse(menge)}" : "")}. Whatever is replaced goes into the backup, nothing is deleted.",
                    $"{Anzeige.Anzahl(sync.Count, "Datei", "Dateien")} synchronisieren{(menge > 0 ? $", überträgt {Anzeige.Groesse(menge)}" : "")}. Ersetztes kommt in die Sicherung, gelöscht wird nichts."));
            else if (offen.Count > 0)
                (Ziel, was) = (alle.First(x => x.Symbol == Symbole.Konvertieren), L($"Convert {Anzeige.Anzahl(offen.Count, "file", "files")}{(ersparnis > 0 ? $", saves about {Anzeige.Groesse(ersparnis)}" : "")}. Best start with one folder and check the result in the picture comparison.",
                    $"{Anzeige.Anzahl(offen.Count, "Datei", "Dateien")} konvertieren{(ersparnis > 0 ? $", spart etwa {Anzeige.Groesse(ersparnis)}" : "")}. Fang am besten mit einem Ordner an und sieh dir das Ergebnis im Bildvergleich an."));
            else if (w.Anzahl > 0) (Ziel, was) = (schlange, L($"{Anzeige.Anzahl(w.Anzahl, "job is", "jobs are")} running or waiting. There is nothing you need to do right now.",
                $"{Anzeige.Anzahl(w.Anzahl, "Auftrag läuft oder wartet", "Aufträge laufen oder warten")}. Du musst gerade nichts tun."));
            else if (s.AbgelaufeneAnzahl > 0) (Ziel, was) = (alle[^1], L($"{Anzeige.Anzahl(s.AbgelaufeneAnzahl, "file in the backup has", "files in the backup have")} expired. Deleting {(s.AbgelaufeneAnzahl == 1 ? "it" : "them")} frees {Anzeige.Groesse(s.AbgelaufeneBytes)}.{bisher}",
                $"{Anzeige.Anzahl(s.AbgelaufeneAnzahl, "Datei in der Sicherung ist", "Dateien in der Sicherung sind")} abgelaufen. Löschst du sie, {(s.AbgelaufeneAnzahl == 1 ? "wird" : "werden")} {Anzeige.Groesse(s.AbgelaufeneBytes)} frei.{bisher}"));
            else if (s.Anzahl > 0) (Ziel, was) = (alle[^1], L($"All done. The backup still holds {Anzeige.Anzahl(s.Anzahl, "file", "files")} with {Anzeige.Groesse(s.Bytes)}.{bisher}",
                $"Alles erledigt. In der Sicherung {(s.Anzahl == 1 ? "liegt" : "liegen")} noch {Anzeige.Anzahl(s.Anzahl, "Datei", "Dateien")} mit {Anzeige.Groesse(s.Bytes)}.{bisher}"));
            else was = L($"All done.{bisher} When new files arrive, simply scan again.", $"Alles erledigt.{bisher} Kommen neue Dateien dazu, lies einfach neu ein.");
            return (was, Ziel?.Nummer ?? 0);
        }
    }

    [RelayCommand]
    private void Gehe(Schritt? s)
    {
        if (s is null) return;
        haupt.AktiveAnsicht = s.Ansicht;
        if (s.Ansicht == Ansicht.Bibliothek) haupt.Bibliothek.ZeigeGruppe(s.Filter ?? Gruppe.Alle);
    }
}
