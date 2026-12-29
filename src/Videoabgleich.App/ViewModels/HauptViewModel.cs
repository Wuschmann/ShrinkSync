using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Videoabgleich.Kern;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.App.ViewModels;

/// <summary>Rückfrage mit oder ohne Dateiliste.</summary>
/// <param name="Gefahr">Der Vorgang lässt sich nicht rückgängig machen.</param>
/// <param name="Warnung">Steht hervorgehoben unter dem Text.</param>
public sealed record Vorschau(string Titel, string Text, IReadOnlyList<EintragZeile> Zeilen, string Bestaetigen, bool Gefahr = false, string Warnung = "");

/// <summary>In der Reihenfolge der Seitenleiste.</summary>
public enum Ansicht { Bibliothek, Entscheidungen, Warteschlange, Sicherungen, Einrichten, Einstellungen, Hilfe }

public sealed partial class HauptViewModel : ObservableObject
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _nachziehen = new() { Interval = TimeSpan.FromSeconds(1.5) };
    /// <summary>Hält den Rechner wach, solange gearbeitet wird. Immer vom selben Thread, so verlangt es Windows.</summary>
    private readonly DispatcherTimer _wach = new() { Interval = TimeSpan.FromSeconds(20) };
    private bool _wertetAus;

    public HauptViewModel(Sitzung sitzung)
    {
        Sitzung = sitzung;
        Ablauf = new(this);
        Bibliothek = new(this);
        Entscheidungen = new(this);
        Warteschlange = new(this);
        Sicherungen = new(this);
        Einstellungen = new(this);
        Einrichtung = new(this);
        Hilfe = new(this);
        _nachziehen.Tick += async (_, _) => await ZieheNachAsync();
        _wach.Tick += (_, _) => Wachhalter.Setze(Sitzung.Einstellungen.DieserRechner.WachBleiben && (Sitzung.Arbeitet || LiestEin || StelltEin));
        _wach.Start();
        sitzung.KonvertierungFertig += e => _ui.BeginInvoke(() =>
        {
            Meldung = $"{e.Name}: {Anzeige.Ergebnis(e).Text}{(e.Bildqualitaet is { } b ? $", {Anzeige.Bild(b).Text}" : "")}{(e.Hinweis.Length > 0 ? $" ({e.Hinweis})" : "")}";
            MerkeAenderung();
        });
        sitzung.SyncFertig += v => _ui.BeginInvoke(async () =>
        {
            if (v.Stand == Vorgangsstand.Fehler)
            {
                Meldung = $"{v.Eintrag.Name}: {v.Meldung}";
                // Meist hat sich die Datei außerhalb der App geändert.
                await Sitzung.LiesNeuAsync(v.Eintrag.Beteiligte.Concat(v.Eintrag.Kandidaten).Select(d => (d.Seite, d.Ordner)));
            }
            MerkeAenderung();
        });
        Meldung = sitzung.Eingerichtet ? L("Ready. Scanning changes nothing.", "Bereit. Das Einlesen ändert nichts.") : "";
    }

    /// <summary>Erst wenn das Fenster steht: Die Bibliothek muss einmal aufgebaut sein, sonst finden ihre Spaltenköpfe ihre Tabelle nicht.</summary>
    public void ZeigeErsteAnsicht()
    {
        if (BrauchtEinrichtung) AktiveAnsicht = Ansicht.Einrichten;
    }

    public Sitzung Sitzung { get; }
    public List<EintragZeile> Zeilen { get; } = [];
    public AbgleichErgebnis? Ergebnis { get; private set; }
    /// <summary>Lernt bei jeder Auswertung neu, also auch aus jeder gerade fertigen Datei.</summary>
    public Erfahrung Erfahrung { get; private set; } = new([], new());
    public AblaufViewModel Ablauf { get; }
    public BibliothekViewModel Bibliothek { get; }
    public EntscheidungenViewModel Entscheidungen { get; }
    public WarteschlangeViewModel Warteschlange { get; }
    public SicherungenViewModel Sicherungen { get; }
    public EinstellungenViewModel Einstellungen { get; }
    public EinrichtungViewModel Einrichtung { get; }
    public HilfeViewModel Hilfe { get; }

    /// <summary>Zeigt den Dialog und meldet, ob bestätigt wurde. Setzt das Hauptfenster.</summary>
    public Func<Vorschau, bool>? Dialog { get; set; }
    public Action<Vergleichspaar, string>? Vergleichsfenster { get; set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AbgleichenCommand))] private bool _liestEin;
    [ObservableProperty] private double _einleseFortschritt;
    [ObservableProperty] private bool _fortschrittUnbekannt;
    [ObservableProperty] private string _meldung = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Kurztext))] private Ansicht _aktiveAnsicht;

    public bool HatErgebnis => Ergebnis is not null;
    public bool BrauchtEinrichtung => !Sitzung.Eingerichtet;
    public bool WartetAufAbgleich => Sitzung.Eingerichtet && !HatErgebnis;
    public string StandText => Ergebnis is null ? "" : L("As of ", "Stand ") + Zeitpunkt(Ergebnis.Eingelesen.ToLocalTime());

    // --- Betriebsart: Ohne D2 wird nur konvertiert ----------------------------------------

    public bool HatD2 => Sitzung.Pfade.HatD2;
    public bool NurEine => !HatD2;
    public bool IstEingerichtet => Sitzung.Eingerichtet;
    public string BetriebsartText => BrauchtEinrichtung ? "" : Sitzung.OhneD2 is not null ? L("Convert only, D2 not connected", "Nur konvertieren, D2 nicht angeschlossen")
        : NurEine ? L("Convert only", "Nur konvertieren") : L("Compare and convert", "Abgleichen und konvertieren");
    public string EinlesenText => NurEine ? L("Scan library", "Bibliothek einlesen") : L("Start comparison", "Abgleich starten");
    public string EinlesenHinweis => NurEine ? L("Scans the library again. Changes nothing.", "Liest die Bibliothek neu ein. Ändert nichts.") : L("Scans both libraries again. Changes nothing.", "Liest beide Bibliotheken neu ein. Ändert nichts.");
    public string BereitTitel => NurEine ? L("Ready to scan", "Bereit zum Einlesen") : L("Ready to compare", "Bereit zum Abgleich");
    public string BereitText => NurEine
        ? L("The app reads the library and shows where converting is worthwhile. Nothing changes. The first time takes longer, after that it reads only what is new.", "Die App liest die Bibliothek und zeigt, wo sich das Konvertieren lohnt. Dabei ändert sich nichts. Beim ersten Mal dauert es länger, danach liest sie nur Neues.")
        : L("The app reads both libraries and shows what needs doing. Nothing changes. The first time takes longer, after that it reads only what is new.", "Die App liest beide Bibliotheken und zeigt, was zu tun ist. Dabei ändert sich nichts. Beim ersten Mal dauert es länger, danach liest sie nur Neues.");

    // --- Kurzerklärung je Ansicht ---------------------------------------------------------

    private List<string> Ausgeblendet => Sitzung.Einstellungen.DieserRechner.AusgeblendeteHinweise;
    public string Kurztext => Ausgeblendet.Contains($"{AktiveAnsicht}") || (AktiveAnsicht == Ansicht.Bibliothek && !HatErgebnis) ? ""
        : Anzeige.Kurztext(AktiveAnsicht, NurEine, Sitzung.Einstellungen.Gemeinsam.SicherungTage);
    public bool HatAusgeblendete => Ausgeblendet.Count > 0;

    public string Fusszeile { get; } = $"{Programm.Name} {Programm.Version}";

    [RelayCommand]
    private void ZeigeEinstellungen() => AktiveAnsicht = Ansicht.Einstellungen;

    [RelayCommand]
    private void ZeigeEinrichtung() => AktiveAnsicht = Ansicht.Einrichten;

    [RelayCommand]
    private void ZeigeUeber()
    {
        AktiveAnsicht = Ansicht.Hilfe;
        Hilfe.ZeigeUeber();
    }

    [RelayCommand]
    private Task KurztextAusblendenAsync() => MerkeKurztexteAsync(() => Ausgeblendet.Add($"{AktiveAnsicht}"));
    [RelayCommand]
    private Task KurztexteEinblendenAsync() => MerkeKurztexteAsync(Ausgeblendet.Clear);

    private Task MerkeKurztexteAsync(Action aendere) => VersucheAsync(() =>
    {
        aendere();
        OnPropertyChanged(nameof(Kurztext));
        OnPropertyChanged(nameof(HatAusgeblendete));
        Sitzung.SpeichereRechner();
        return Task.CompletedTask;
    });
    public int OffeneEntscheidungen => Zeilen.Count(z => z.Gruppe == Gruppe.Entscheidung && z.Eintrag.Entscheidung == Entscheidung.Offen);

    partial void OnAktiveAnsichtChanged(Ansicht value)
    {
        if (value == Ansicht.Sicherungen) Sicherungen.LadeCommand.Execute(null);
        if (value == Ansicht.Einstellungen) Einstellungen.Oeffne();
        if (value == Ansicht.Einrichten) Einrichtung.Oeffne();
        if (value == Ansicht.Hilfe) Hilfe.Oeffne();
    }

    // --- Abgleich -------------------------------------------------------------------

    private bool KannAbgleichen() => !LiestEin && Sitzung.Eingerichtet;

    [RelayCommand(CanExecute = nameof(KannAbgleichen), IncludeCancelCommand = true)]
    private async Task AbgleichenAsync(CancellationToken abbruch)
    {
        LiestEin = true;
        try
        {
            if (!await PruefeD2Async()) return;
            var p = new Progress<Fortschritt>(f =>
            {
                if (!LiestEin) return;
                (Meldung, FortschrittUnbekannt) = (f.Gesamt > 0 ? L($"{f.Fertig:N0} of {f.Gesamt:N0}: {f.Text}", $"{f.Fertig:N0} von {f.Gesamt:N0}: {f.Text}") : f.Text, f.Gesamt == 0);
                EinleseFortschritt = f.Gesamt > 0 ? 100.0 * f.Fertig / f.Gesamt : 0;
            });
            (Meldung, FortschrittUnbekannt) = (L("Searching the folders", "Durchsucht die Ordner"), true);
            Zeige(await Sitzung.LiesEinAsync(p, abbruch));
            LadeSicherungen();
            Meldung = Deutsch
                ? $"{(NurEine ? "Eingelesen" : "Abgleich fertig")}: {Anzeige.Anzahl(Zeilen.Count, NurEine ? "Datei" : "Eintrag", NurEine ? "Dateien" : "Einträge")}, {Anzeige.Anzahl(OffeneEntscheidungen, "Entscheidung", "Entscheidungen")} offen."
                : $"{(NurEine ? "Scanned" : "Comparison done")}: {Anzeige.Anzahl(Zeilen.Count, NurEine ? "file" : "entry", NurEine ? "files" : "entries")}, {Anzeige.Anzahl(OffeneEntscheidungen, "decision", "decisions")} open.";
        }
        catch (OperationCanceledException) { Meldung = L("Scan cancelled.", "Einlesen abgebrochen."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SyncFehler) { Meldung = L($"Scan not possible: {e.Message}", $"Einlesen nicht möglich: {e.Message}"); }
        finally { LiestEin = false; }
    }

    /// <summary>Eine Sicherungsplatte ist nicht immer angeschlossen. Dann auf Wunsch nur D1 bearbeiten, der nächste Abgleich mit D2 holt den Rest nach.</summary>
    /// <returns>false, wenn nicht eingelesen werden soll.</returns>
    private async Task<bool> PruefeD2Async()
    {
        if (Sitzung.OhneD2 is { } d2)
        {
            // Wieder da: zurück zum Abgleich, sobald nichts mehr läuft.
            if (Sitzung.Arbeitet || !await Task.Run(() => Directory.Exists(d2))) return true;
            Sitzung.ArbeiteOhneD2(false);
        }
        else
        {
            if (!await Sitzung.FehltD2Async()) return true;
            if (!Bestaetigt(new(L("D2 not connected", "D2 nicht angeschlossen"),
                L($"D2 ({Sitzung.Pfade.D2}) cannot be reached. Work on the collection D1 alone for now?\n" +
                  "Converting then works as with one library. Originals are replaced only on D1, the next comparison with D2 catches up on the rest.",
                  $"D2 ({Sitzung.Pfade.D2}) ist nicht erreichbar. Vorerst nur die Sammlung D1 bearbeiten?\n" +
                  "Konvertiert wird dann wie bei einer Bibliothek. Originale werden nur auf D1 ersetzt, der nächste Abgleich mit D2 holt den Rest nach."),
                [], L("Only D1", "Nur D1"))))
            {
                Meldung = L("Not scanned. Connect D2 and start again.", "Nicht eingelesen. D2 anschließen und neu starten.");
                return false;
            }
            Sitzung.ArbeiteOhneD2(true);
        }
        EinstellungenGelten(true);
        return true;
    }

    /// <summary>Nach einem Vorgang den Plan nachziehen. Viele kurz hintereinander ergeben nur eine Auswertung.</summary>
    public void MerkeAenderung() => _nachziehen.Start();

    private async Task ZieheNachAsync()
    {
        _nachziehen.Stop();
        if (Sitzung.Bestand is null) return;
        if (LiestEin || _wertetAus) { _nachziehen.Start(); return; }
        _wertetAus = true;
        try
        {
            Zeige(await Sitzung.WerteAusAsync());
            LadeSicherungen();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Meldung = e.Message; }
        finally { _wertetAus = false; }
        // Ist das Nachziehen gescheitert, blieben sonst Kennzeichen stehen, die ZeigeSchlange dafür zurückgehalten hat.
        ZeigeSchlange();
    }

    /// <summary>Für die Zahlen der Ablaufleiste. Ist die Ansicht gerade offen, ginge dort sonst die Auswahl verloren.</summary>
    private void LadeSicherungen()
    {
        if (AktiveAnsicht != Ansicht.Sicherungen) Sicherungen.LadeCommand.Execute(null);
    }

    /// <summary>Übernimmt ein Ergebnis in die vorhandenen Zeilen, damit Auswahl, Markierung und Blätterstand bleiben.</summary>
    private void Zeige(AbgleichErgebnis neu)
    {
        static string Platz(Eintrag e) => $"{e.Leitdatei.Seite}:{e.Leitdatei.RelativerPfad}".ToLowerInvariant();
        var regeln = Sitzung.Einstellungen.Gemeinsam;
        var nachPlatz = Zeilen.ToDictionary(z => Platz(z.Eintrag));
        Ergebnis = neu;
        Erfahrung = new(neu.Eintraege, regeln);
        Zeilen.Clear();
        foreach (var e in neu.Eintraege.OrderBy(e => e.Ordner, StringComparer.CurrentCultureIgnoreCase).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (nachPlatz.Remove(Platz(e), out var z)) z.Setze(e, regeln, Erfahrung);
            else z = new(e, regeln, Erfahrung);
            z.SetzeSchlange(Warteschlange.Stand(e));
            Zeilen.Add(z);
        }
        Bibliothek.Lade();
        Entscheidungen.Fuelle();
        MeldeStand();
    }

    /// <summary>Kennzeichnet in der Bibliothek, was in der Warteschlange steht.</summary>
    public void ZeigeSchlange()
    {
        if (!HatErgebnis) return;
        // Ist etwas gerade fertig geworden, steht hier noch der alte Plan. Ohne Kennzeichen sähe die Datei kurz wieder offen aus.
        var planVeraltet = _nachziehen.IsEnabled || _wertetAus;
        var zahlen = false;
        foreach (var z in Zeilen)
            if (Warteschlange.Stand(z.Eintrag) is var s && !(planVeraltet && z.Eingereiht && s.Aktion is null)) zahlen |= z.SetzeSchlange(s);
        if (zahlen)
        {
            Bibliothek.Neuberechnen();
            Entscheidungen.MeldeSchlange();
        }
        Ablauf.Aktualisiere();
    }

    private void MeldeStand()
    {
        foreach (var n in new[] { nameof(HatErgebnis), nameof(BrauchtEinrichtung), nameof(IstEingerichtet), nameof(BetriebsartText), nameof(WartetAufAbgleich), nameof(StandText), nameof(OffeneEntscheidungen), nameof(Kurztext) }) OnPropertyChanged(n);
        AbgleichenCommand.NotifyCanExecuteChanged();
        Ablauf.Aktualisiere();
    }

    public void NeuBewerten(IEnumerable<EintragZeile> zeilen)
    {
        foreach (var z in zeilen) z.Aktualisiere(Sitzung.Einstellungen.Gemeinsam, Erfahrung);
        Bibliothek.Neuberechnen();
        Entscheidungen.Fuelle();
        MeldeStand();
    }

    /// <summary>Nach dem Speichern der Einstellungen.</summary>
    public void EinstellungenGelten(bool andereBibliotheken)
    {
        if (andereBibliotheken)
        {
            Ergebnis = null;
            Zeilen.Clear();
            Bibliothek.Lade();
            Entscheidungen.Fuelle();
            // Die Betriebsart kann gewechselt haben, davon hängen viele Texte und Spalten ab.
            OnPropertyChanged(string.Empty);
        }
        else if (HatErgebnis) MerkeAenderung();
        Warteschlange.SieNach();
        MeldeStand();
    }

    // --- Aufträge ---------------------------------------------------------------------

    public bool Bestaetigt(Vorschau v) => Dialog?.Invoke(v) == true;

    /// <summary>Fragt einmal für alles zusammen und stellt es dann in die Warteschlangen.</summary>
    /// <param name="konvertieren">Wird konvertiert, auch wenn der Plan etwas anderes vorsieht.</param>
    /// <param name="sync">Wird ausgeführt wie geplant: kopieren, ersetzen, verschieben, vermerken.</param>
    public async Task FuehreAusAsync(IReadOnlyList<EintragZeile> konvertieren, IReadOnlyList<EintragZeile> sync)
    {
        if (Sitzung.Schlange is not { } schlange || konvertieren.Count + sync.Count == 0) return;
        var g = Sitzung.Einstellungen.Gemeinsam;
        var text = new List<string>();
        if (konvertieren.Count > 0)
            text.Add(L($"Quality level {g.AktiveStufe.Name}. ", $"Qualitätsstufe {g.AktiveStufe.Name}. ") + (!g.GleichErsetzen
                ? L($"The results wait in {Pfade.Ergebnisordner} until you take them over.", $"Die Ergebnisse warten in {Pfade.Ergebnisordner}, bis du sie übernimmst.")
                : (NurEine
                    ? L($"If a result has no findings, it replaces the original. The original then stays in the backup for {g.SicherungTage} days, on the same drive. Space is only freed when you delete it there.",
                        $"Ist ein Ergebnis ohne Befund, ersetzt es das Original. Das liegt danach {g.SicherungTage} Tage in der Sicherung, auf demselben Laufwerk. Platz wird erst frei, wenn du es dort löschst.")
                    : L($"If a result has no findings, it replaces the originals on D1 and D2. They then stay in the backup for {g.SicherungTage} days.",
                        $"Ist ein Ergebnis ohne Befund, ersetzt es die Originale auf D1 und D2. Sie liegen danach {g.SicherungTage} Tage in der Sicherung.")) +
                  L(" Everything else goes to Decisions.", " Alles andere kommt unter Entscheidungen.")));
        if (sync.Count > 0)
            text.Add(NurEine ? L("What else happens is shown in the list next to the file. Nothing is deleted.", "Was sonst geschieht, steht in der Liste neben der Datei. Gelöscht wird nichts.")
                : L($"Replaced files then stay in the backup for {g.SicherungTage} days, nothing is deleted.", $"Ersetzte Dateien liegen danach {g.SicherungTage} Tage in der Sicherung, gelöscht wird nichts."));
        if (!Bestaetigt(new(konvertieren.Count > 0 ? L("Convert", "Konvertieren") : NurEine ? L("Run", "Ausführen") : L("Sync", "Synchronisieren"), string.Join("\n", text), [.. konvertieren, .. sync],
            L("Add to queue", "In die Warteschlange"), Warnung: string.Join("\n", new[] { Werkzeugwarnung(konvertieren), Wiederholt(konvertieren), await PlatzwarnungAsync(konvertieren) }.Where(w => w.Length > 0))))) return;
        StelltEin = true;
        await VersucheAsync(async () =>
        {
            var neu = schlange.StelleEin(sync.Select(z => (z.Eintrag, z.Plan)));
            // "Trotzdem konvertieren": Wer es gegen den Plan will, will es auch bei wenig Ersparnis.
            var ausdruecklich = konvertieren.Where(z => z.Plan.Aktion != SyncAktion.Konvertieren).Select(z => z.Eintrag).ToHashSet();
            neu += await Sitzung.StelleEinAsync([.. konvertieren.Select(z => z.Eintrag)], ausdruecklich.Contains);
            foreach (var z in konvertieren.Concat(sync)) z.Ausgewaehlt = false;
            Meldung = neu == 0 ? L("These files are already waiting.", "Diese Dateien warten schon.")
                : L($"{Anzeige.Anzahl(neu, "job", "jobs")} in the queue.", $"{Anzeige.Anzahl(neu, "Auftrag", "Aufträge")} in der Warteschlange.");
            Warteschlange.SieNach();
            if (konvertieren.Count > 0) await Sitzung.StarteKonverterAsync();
        });
        StelltEin = false;
        Ablauf.Aktualisiere();
    }

    /// <summary>Der Konverter braucht einen Moment zum Anlaufen, das ist noch kein Stillstand.</summary>
    public bool StelltEin { get; private set; }

    /// <summary>Ein zweiter Lauf kodiert wieder aus dem Original. Die Qualität leidet nicht, aber er kann umsonst sein.</summary>
    private static string Wiederholt(IReadOnlyList<EintragZeile> konvertieren) =>
        konvertieren.Count(z => z.Eintrag.Versuch is not null || z.Eintrag.FruehererVersuch is not null) is > 0 and var n
            ? Deutsch
                ? $"{(n == konvertieren.Count ? n == 1 ? "Diese Datei wurde" : $"Alle {n} wurden" : $"Davon {(n == 1 ? "wurde 1" : $"wurden {n}")}")} schon einmal versucht und {(n == 1 ? "sparte" : "sparten")} zu wenig. " +
                  "Kodiert wird wieder aus dem Original, die Bildqualität leidet also nicht. Ob es diesmal genügt, zeigt erst der Lauf, und Rechenzeit kostet es in jedem Fall."
                : $"{(n == konvertieren.Count ? n == 1 ? "This file was" : $"All {n} were" : $"Of these, {n} {(n == 1 ? "was" : "were")}")} tried before and saved too little. " +
                  "It is encoded from the original again, so the picture quality does not suffer. Only the run shows whether it is enough this time, and it costs computing time in any case."
            : "";

    private string Werkzeugwarnung(IReadOnlyList<EintragZeile> konvertieren) => konvertieren.Count == 0 || Sitzung.Werkzeuge.MkvPropEdit is not null ? ""
        : L("MKVToolNix is missing. Without it the conversion cannot be noted in the file, and every result waits under Decisions instead of replacing the original. You can install it in Settings under Tools.",
            "MKVToolNix fehlt. Ohne es lässt sich die Konvertierung nicht in der Datei vermerken, und jedes Ergebnis wartet unter Entscheidungen, statt das Original zu ersetzen. Installieren kannst du es in den Einstellungen unter Werkzeuge.");

    /// <summary>Die Originale bleiben bis zum Löschen liegen, jedes Ergebnis braucht deshalb zusätzlichen Platz.</summary>
    private async Task<string> PlatzwarnungAsync(IReadOnlyList<EintragZeile> konvertieren)
    {
        var bedarf = konvertieren.Sum(z => (z.Eintrag.Original ?? z.Eintrag.Leitdatei).Groesse - (z.Ersparnis ?? 0));
        if (bedarf == 0) return "";
        var p = Sitzung.Pfade;
        var knapp = await Task.Run(() => p.Seiten.Select(s => (Seite: s, Frei: Dateikopie.Frei(p.Wurzel(s)))).Where(x => x.Frei < bedarf * 1.05).ToList());
        return knapp.Count == 0 ? "" : Deutsch
            ? $"Der Platz ist knapp: {string.Join(", ", knapp.Select(x => (HatD2 ? $"auf {x.Seite} " : "") + $"{Anzeige.Groesse(x.Frei!.Value)} frei"))}, die Ergebnisse brauchen etwa {Anzeige.Groesse(bedarf)}. " +
              "Besser in Etappen konvertieren und zwischendurch geprüfte Originale löschen. Ist das Laufwerk voll, wartet die App, bis wieder Platz ist."
            : $"Space is tight: {string.Join(", ", knapp.Select(x => $"{Anzeige.Groesse(x.Frei!.Value)} free" + (HatD2 ? $" on {x.Seite}" : "")))}, the results need about {Anzeige.Groesse(bedarf)}. " +
              "Better convert in stages and delete checked originals in between. If the drive is full, the app waits until there is space again.";
    }

    /// <summary>Führt etwas aus und zeigt einen erwartbaren Fehler unten in der Leiste.</summary>
    public async Task VersucheAsync(Func<Task> tu)
    {
        try { await tu(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SyncFehler or System.ComponentModel.Win32Exception) { Meldung = e.Message; }
    }

    // --- Dateien ansehen ------------------------------------------------------------------

    public Task VergleicheAsync(string links, string rechts, string titel) => VersucheAsync(async () =>
    {
        Meldung = L("Opening the comparison ...", "Öffnet den Vergleich ...");
        var paar = await Sitzung.OeffneVergleichAsync(links, rechts);
        Meldung = "";
        Vergleichsfenster?.Invoke(paar, titel);
    });

    public Task VergleicheAsync(Eintrag e) => Sitzung.Vergleichbar(e) is var (a, b)
        ? VergleicheAsync(Sitzung.Pfade.Voll(a), Sitzung.Pfade.Voll(b), e.Name) : Task.CompletedTask;

    public Task OeffneAsync(string pfad) => VersucheAsync(() =>
    {
        if (!File.Exists(pfad) && !Directory.Exists(pfad)) throw new SyncFehler(L($"Not found: {pfad}", $"Nicht gefunden: {pfad}"));
        Process.Start(new ProcessStartInfo(pfad) { UseShellExecute = true })?.Dispose();
        return Task.CompletedTask;
    });

    [RelayCommand]
    private Task OeffneSeiteAsync(string adresse) => VersucheAsync(() =>
    {
        Process.Start(new ProcessStartInfo(adresse) { UseShellExecute = true })?.Dispose();
        return Task.CompletedTask;
    });

    public Task ZeigeImOrdnerAsync(string pfad) => VersucheAsync(() =>
    {
        ZeigeImOrdner(pfad);
        return Task.CompletedTask;
    });

    public static void ZeigeImOrdner(string pfad) => Process.Start("explorer.exe", $"/select,\"{pfad}\"").Dispose();
}
