using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.App.ViewModels;

public sealed record GrundFilter(Entscheidungsgrund? Grund, string Text);
/// <param name="Gewaehlt">So ist der Fall schon entschieden.</param>
public sealed record Wahlmoeglichkeit(Entscheidung Entscheidung, string Zeichen, string Text, string Folge)
{
    public bool Gewaehlt { get; init; }
}
public sealed record Karte(string Titel, Symbol Symbol, string Name, string Ordner, string Groesse, string Video, string Pfad);

public sealed partial class EntscheidungenViewModel : ObservableObject
{
    private readonly HauptViewModel _haupt;
    private IReadOnlyList<EintragZeile> _markierte = [];

    public EntscheidungenViewModel(HauptViewModel haupt)
    {
        _haupt = haupt;
        Fuelle();
    }

    public HauptViewModel Haupt => _haupt;
    public ObservableCollection<EintragZeile> Faelle { get; } = [];
    public ObservableCollection<GrundFilter> Gruende { get; } = [];
    public string[] Ansichten { get; } = [L("Open", "Offen"), L("Postponed", "Zurückgestellt"), L("Decided", "Entschieden")];
    /// <summary>Nur dort unterscheiden sich die Fälle in der Maßnahme.</summary>
    public bool ZeigtEntschiedene => Ansicht == L("Decided", "Entschieden");

    [ObservableProperty] private string _ansicht = L("Open", "Offen");
    [ObservableProperty] private GrundFilter? _aktiverGrund;
    [ObservableProperty] private EintragZeile? _aktiverFall;
    [ObservableProperty] private Videodatei? _wahlD1;
    [ObservableProperty] private Videodatei? _wahlD2;
    [ObservableProperty] private string _mehrfachText = "";

    public bool HatFall => AktiverFall is not null;
    public string LeerText => !_haupt.HatErgebnis ? L("After scanning, the cases that are not clear-cut appear here.", "Nach dem Einlesen stehen hier die Fälle, die nicht eindeutig sind.")
        : Ansicht == L("Open", "Offen") ? L("Nothing to decide.", "Nichts zu entscheiden.") : L("Nothing here.", "Hier liegt nichts.");
    public string Erklaerung => Anzeige.Erklaerung(AktiverFall?.Plan.Grund ?? Entscheidungsgrund.Keiner);
    public bool IstMehrdeutig => AktiverFall?.Eintrag.Einordnung == Einordnung.Mehrdeutig;
    public Videodatei[] KandidatenD1 => Kandidaten(Seite.D1);
    public Videodatei[] KandidatenD2 => Kandidaten(Seite.D2);
    public Karte? KarteLinks => AktiverFall?.Eintrag is { } e ? BaueKarte(e.Ergebnis ?? WahlD1 ?? e.D1, e.SpalteLinks) : null;
    public Karte? KarteRechts => AktiverFall?.Eintrag is { } e ? BaueKarte(e.Ergebnis is null ? WahlD2 ?? e.D2 : e.Original, e.SpalteRechts) : null;
    public bool Vergleichbar => AktiverFall?.Vergleichbar == true;
    public bool KannZuruecknehmen => AktiverFall is { Eintrag.Entscheidung: not Entscheidung.Offen, Eingereiht: false };
    public string StandText => AktiverFall?.Eintrag.Entscheidung switch
    {
        null or Entscheidung.Offen => "",
        _ when AktiverFall.Eingereiht => AktiverFall.StandMitAktion,
        Entscheidung.Zurueckgestellt => L("Postponed", "Zurückgestellt"),
        _ => L("Decided: ", "Entschieden: ") + AktiverFall.AktionText,
    };

    private List<EintragZeile> Auszufuehren => [.. _haupt.Zeilen.Where(z => z.Waehlbar && z.Plan.Grund != Entscheidungsgrund.Keiner)];
    public bool HatAuszufuehrende => Auszufuehren.Count > 0;
    public string AusfuehrenText => Auszufuehren.Count is var n ? L($"{Anzeige.Anzahl(n, "decision has", "decisions have")} been made, but not yet carried out.",
        $"{Anzeige.Anzahl(n, "Entscheidung ist", "Entscheidungen sind")} getroffen, aber noch nicht ausgeführt.") : "";

    private Videodatei[] Kandidaten(Seite s) => [.. AktiverFall?.Eintrag.Kandidaten.Where(d => d.Seite == s) ?? []];

    private Karte? BaueKarte(Videodatei? d, string titel) => d is null ? null : new(titel, Symbole.Datei(d), d.Name, Anzeige.Ordner(d.Ordner), Anzeige.Groesse(d.Groesse),
        string.Join(" · ", new[] { Anzeige.Video(d), Anzeige.Dauer(d.Info?.DauerSek ?? 0), Bildqualitaet.Aus(d.Info) is { } b ? Anzeige.Bild(b).Text : "" }.Where(t => t.Length > 0)),
        _haupt.Sitzung.Pfade.Voll(d));

    /// <summary>Was schon in der Warteschlange steht, wird dort ausgeführt. Umentscheiden hätte keine Wirkung mehr.</summary>
    public Wahlmoeglichkeit[] Moeglichkeiten => AktiverFall is { Eingereiht: false } f
        ? [.. Aktionsregeln.Moeglich(f.Eintrag, _haupt.Sitzung.Einstellungen.Gemeinsam).Select(m => Beschreibe(m, f.Eintrag))] : [];

    private Wahlmoeglichkeit Beschreibe(Entscheidung m, Eintrag e)
    {
        var tage = L($"in the backup for {_haupt.Sitzung.Einstellungen.Gemeinsam.SicherungTage} days", $"{_haupt.Sitzung.Einstellungen.Gemeinsam.SicherungTage} Tage in der Sicherung");
        Wahlmoeglichkeit w = m switch
        {
            Entscheidung.GehoertZusammen => new(m, "\uE71B", L("Belong together", "Gehören zusammen"), L("The two selected files are compared as a pair.", "Die beiden gewählten Dateien werden als Paar verglichen.")),
            Entscheidung.VerschiedeneInhalte => new(m, "\uE8AB", L("Different content", "Verschiedene Inhalte"), L("Each file is copied to the other side.", "Jede Datei wird auf die andere Seite kopiert.")),
            Entscheidung.D1Behalten => new(m, "\uE72A", L("Keep D1", "D1 behalten"), L($"Replaces the file on D2, it stays {tage}.", $"Ersetzt die Datei auf D2, sie bleibt {tage}.")),
            Entscheidung.D2Behalten => new(m, "\uE72B", L("Keep D2", "D2 behalten"), L($"Replaces the file on D1, it stays {tage}.", $"Ersetzt die Datei auf D1, sie bleibt {tage}.")),
            Entscheidung.ErgebnisUebernehmen => new(m, "\uE73E", L("Take over", "Übernehmen"), e.EineBibliothek ? L($"Replaces the original, it stays {tage}.", $"Ersetzt das Original, es bleibt {tage}.")
                : L($"Replaces the originals on D1 and D2, they stay {tage}.", $"Ersetzt die Originale auf D1 und D2, sie bleiben {tage}.")),
            Entscheidung.ErgebnisVerwerfen => new(m, "\uE711", L("Discard", "Verwerfen"), L($"{(e.EineBibliothek ? "The original stays" : "The originals stay")}. The result stays {tage}.", $"{(e.EineBibliothek ? "Das Original bleibt" : "Die Originale bleiben")}. Das Ergebnis liegt {tage}.")),
            Entscheidung.MarkierungNachholen => new(m, "\uE8EC", L("Add missing marking", "Markierung nachholen"), L("Records the file as converted. Then it is checked again.", "Trägt die Datei als konvertiert ein. Danach wird neu geprüft.")),
            Entscheidung.NeuKonvertieren => new(m, "\uE72C", L("Convert again", "Neu konvertieren"), L($"From the original{(e.EineBibliothek ? "" : $" on {e.Original?.Seite}")}, with the current settings.", $"Aus dem Original{(e.EineBibliothek ? "" : $" auf {e.Original?.Seite}")}, mit den jetzigen Einstellungen.")),
            _ => new(m, "\uE769", L("Postpone", "Zurückstellen"), L("Change nothing, the case stays available.", "Nichts ändern, der Fall bleibt abrufbar.")),
        };
        return w with { Gewaehlt = e.Entscheidung == m };
    }

    partial void OnAnsichtChanged(string value)
    {
        OnPropertyChanged(nameof(ZeigtEntschiedene));
        Fuelle();
    }

    partial void OnAktiverGrundChanged(GrundFilter? value)
    {
        if (value is not null) FuelleFaelle();
    }

    partial void OnAktiverFallChanged(EintragZeile? value) => ZeigeFall();
    partial void OnWahlD1Changed(Videodatei? value) => OnPropertyChanged(nameof(KarteLinks));
    partial void OnWahlD2Changed(Videodatei? value) => OnPropertyChanged(nameof(KarteRechts));

    private void ZeigeFall()
    {
        WahlD1 = IstMehrdeutig ? AktiverFall!.Eintrag.D1 : null;
        WahlD2 = IstMehrdeutig ? AktiverFall!.Eintrag.D2 : null;
        OnPropertyChanged(string.Empty);
    }

    private bool InAnsicht(EintragZeile z) => z.Plan.Grund != Entscheidungsgrund.Keiner && Ansicht == z.Eintrag.Entscheidung switch
    {
        Entscheidung.Offen => L("Open", "Offen"),
        Entscheidung.Zurueckgestellt => L("Postponed", "Zurückgestellt"),
        _ => L("Decided", "Entschieden"),
    };

    /// <summary>Etwas kam in die Warteschlange oder ist aus ihr heraus.</summary>
    public void MeldeSchlange() => OnPropertyChanged(string.Empty);

    public void Fuelle()
    {
        var grund = AktiverGrund?.Grund;
        var alle = _haupt.Zeilen.Where(InAnsicht).ToList();
        AktiverGrund = null;
        Gruende.Clear();
        Gruende.Add(new(null, L($"All reasons ({alle.Count})", $"Alle Gründe ({alle.Count})")));
        foreach (var g in alle.CountBy(z => z.Plan.Grund).OrderBy(g => g.Key)) Gruende.Add(new(g.Key, $"{Anzeige.Grund(g.Key)} ({g.Value})"));
        AktiverGrund = Gruende.FirstOrDefault(g => g.Grund == grund) ?? Gruende[0];
    }

    private void FuelleFaelle()
    {
        var soll = _haupt.Zeilen.Where(z => InAnsicht(z) && (AktiverGrund!.Grund is null || z.Plan.Grund == AktiverGrund.Grund)).ToList();
        if (!soll.SequenceEqual(Faelle))
        {
            var bisher = AktiverFall;
            Faelle.Clear();
            foreach (var z in soll) Faelle.Add(z);
            AktiverFall = bisher is not null && soll.Contains(bisher) ? bisher : soll.FirstOrDefault();
        }
        ZeigeFall();
    }

    /// <summary>Markierte Zeilen der Liste, von der Ansicht gemeldet.</summary>
    public void SetzeMarkierte(IEnumerable<EintragZeile> zeilen)
    {
        _markierte = [.. zeilen];
        MehrfachText = _markierte.Count > 1 ? L($"{_markierte.Count} cases marked. The decision applies to all where it is possible.", $"{_markierte.Count} Fälle markiert. Die Entscheidung gilt für alle, bei denen sie möglich ist.") : "";
    }

    [RelayCommand]
    private void Entscheide(Wahlmoeglichkeit w)
    {
        if (AktiverFall is not { } f) return;
        var regeln = _haupt.Sitzung.Einstellungen.Gemeinsam;
        IReadOnlyList<EintragZeile> ziel = [.. (_markierte.Count > 1 ? _markierte : [f]).Where(z => !z.Eingereiht && Aktionsregeln.Moeglich(z.Eintrag, regeln).Contains(w.Entscheidung))];
        if (w.Entscheidung == Entscheidung.GehoertZusammen)
        {
            foreach (var z in ziel)
                if (((z == f ? WahlD1 : null) ?? z.Eintrag.D1) is { } a && ((z == f ? WahlD2 : null) ?? z.Eintrag.D2) is { } b)
                    _haupt.Sitzung.Merkliste.Paare(a, b);
            _haupt.Meldung = L("The pair is being compared.", "Das Paar wird verglichen.");
            _haupt.MerkeAenderung();
        }
        else Setze(ziel, w.Entscheidung);
    }

    [RelayCommand]
    private void Zuruecknehmen()
    {
        if (AktiverFall is { } f) Setze([.. (_markierte.Count > 1 ? _markierte : [f]).Where(z => !z.Eingereiht)], Entscheidung.Offen);
    }

    private void Setze(IReadOnlyList<EintragZeile> zeilen, Entscheidung e)
    {
        if (zeilen.Count == 0) return;
        var position = zeilen.Min(Faelle.IndexOf);
        foreach (var z in zeilen) z.Eintrag.Entscheidung = e;
        _haupt.Sitzung.Merkliste.Merke(zeilen.Select(z => z.Eintrag));
        _haupt.NeuBewerten(zeilen);
        if (Faelle.Count > 0) AktiverFall = Faelle[Math.Clamp(position, 0, Faelle.Count - 1)];
    }

    [RelayCommand]
    private Task AusfuehrenAsync() => Auszufuehren is var alle ? _haupt.FuehreAusAsync([.. alle.Where(z => z.IstKonvertierung)], [.. alle.Where(z => z.IstSync)]) : Task.CompletedTask;

    [RelayCommand]
    private Task VergleichenAsync()
    {
        if (AktiverFall is not { } f) return Task.CompletedTask;
        return IstMehrdeutig && WahlD1 is { } a && WahlD2 is { } b
            ? _haupt.VergleicheAsync(_haupt.Sitzung.Pfade.Voll(a), _haupt.Sitzung.Pfade.Voll(b), f.Name) : _haupt.VergleicheAsync(f.Eintrag);
    }

    [RelayCommand] private Task AbspielenAsync(Karte? k) => k is null ? Task.CompletedTask : _haupt.OeffneAsync(k.Pfad);
    [RelayCommand] private Task OrdnerOeffnenAsync(Karte? k) => k is null ? Task.CompletedTask : _haupt.ZeigeImOrdnerAsync(k.Pfad);
}
