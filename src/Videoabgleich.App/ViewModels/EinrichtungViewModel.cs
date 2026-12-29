using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.App.ViewModels;

public enum Einrichtungsschritt { Betriebsart, Bibliotheken, Werkzeuge, Grafikkarte, Qualitaet, Fertig }

/// <summary>Führt Schritt für Schritt durch das, was die Einstellungen sonst alles auf einmal zeigen.
/// Bearbeitet dieselbe Kopie wie <see cref="EinstellungenViewModel"/>, gespeichert wird erst im letzten Schritt.</summary>
public sealed partial class EinrichtungViewModel : ObservableObject
{
    private readonly HauptViewModel _haupt;
    /// <summary>Was Windows und HandBrake über die Grafikkarte melden, gelesen beim ersten Betreten des Schritts.</summary>
    private bool _erkannt;

    public EinrichtungViewModel(HauptViewModel haupt)
    {
        _haupt = haupt;
        Stufen = [.. E.Gemeinsam.Qualitaetsstufen.Select(s => new KeyValuePair<string, string>(s.Name,
            (s.Name == "Konservativ" ? L("Recommended. ", "Empfohlen. ") : "") + EinstellungenViewModel.Beschreibung(s.Name)))];
    }

    public EinstellungenViewModel E => _haupt.Einstellungen;
    public HauptViewModel Haupt => _haupt;
    private RechnerEinstellungen R => E.DieserRechner;

    // --- Schritte -------------------------------------------------------------------------

    public string[] Schritte { get; } =
    [
        L("1 Mode", "1 Betriebsart"), L("2 Libraries", "2 Bibliotheken"), L("3 Tools", "3 Werkzeuge"),
        L("4 Graphics card", "4 Grafikkarte"), L("5 Quality", "5 Qualität"), L("6 Done", "6 Fertig"),
    ];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(SchrittNummer), nameof(IstBetriebsart), nameof(IstBibliotheken), nameof(IstWerkzeuge), nameof(IstGrafikkarte),
         nameof(IstQualitaet), nameof(IstFertig), nameof(HatZurueck), nameof(HatWeiter))]
    [NotifyCanExecuteChangedFor(nameof(ZurueckCommand), nameof(WeiterCommand))]
    private Einrichtungsschritt _schritt;

    /// <summary>Für die Schrittleiste, jeder Schritt lässt sich direkt wählen.</summary>
    public int SchrittNummer { get => (int)Schritt; set { if (value >= 0) Schritt = (Einrichtungsschritt)value; } }
    public bool IstBetriebsart => Schritt == Einrichtungsschritt.Betriebsart;
    public bool IstBibliotheken => Schritt == Einrichtungsschritt.Bibliotheken;
    public bool IstWerkzeuge => Schritt == Einrichtungsschritt.Werkzeuge;
    public bool IstGrafikkarte => Schritt == Einrichtungsschritt.Grafikkarte;
    public bool IstQualitaet => Schritt == Einrichtungsschritt.Qualitaet;
    public bool IstFertig => Schritt == Einrichtungsschritt.Fertig;
    public bool HatZurueck => Schritt > Einrichtungsschritt.Betriebsart;
    public bool HatWeiter => Schritt < Einrichtungsschritt.Fertig;

    [RelayCommand(CanExecute = nameof(HatZurueck))]
    private void Zurueck() { if (HatZurueck) Schritt--; }

    [RelayCommand(CanExecute = nameof(HatWeiter))]
    private void Weiter() { if (HatWeiter) Schritt++; }

    partial void OnSchrittChanged(Einrichtungsschritt value)
    {
        if (value == Einrichtungsschritt.Grafikkarte) _ = ErkenneAsync();
        if (value == Einrichtungsschritt.Qualitaet) _ = LiesVorhandeneAsync();
        if (value == Einrichtungsschritt.Fertig) OnPropertyChanged(nameof(Zusammenfassung));
    }

    /// <summary>Beim Öffnen der Seite: gespeicherter Stand, wie in den Einstellungen.</summary>
    public void Oeffne()
    {
        E.Oeffne();
        _erkannt = false;
        (Karten, Encoder, Vorhandene) = ("", "", "");
        Schritt = Einrichtungsschritt.Betriebsart;
        OnPropertyChanged(string.Empty);
    }

    public bool IstEingerichtet => _haupt.IstEingerichtet;
    public string Titel => IstEingerichtet ? L("Set up ShrinkSync", "ShrinkSync einrichten") : L("Welcome to ShrinkSync", "Willkommen bei ShrinkSync");
    public string Einleitung => IstEingerichtet
        ? L("Goes through the most important settings once more. Nothing changes until you save in the last step.", "Geht die wichtigsten Einstellungen noch einmal durch. Bis zum Speichern im letzten Schritt ändert sich nichts.")
        : L("Shrinks your videos and so frees up space. If a backup is on a second NAS or an external drive, ShrinkSync keeps both in step. A few steps, then it starts.",
            "Verkleinert deine Videos und schafft so wieder Platz. Liegt eine Sicherung auf einem zweiten NAS oder einer externen Festplatte, hält ShrinkSync beide auf demselben Stand. Ein paar Schritte, dann geht es los.");

    // --- Grafikkarte ----------------------------------------------------------------------

    public KeyValuePair<string, string>[] KartenWahl { get; } =
    [
        new("Nvidia", "NVIDIA (NVENC)"), new("Amd", "AMD (VCN)"), new("", L("None of these, only the CPU (very slow)", "Keine davon, nur die CPU (sehr langsam)")),
    ];

    /// <summary>"Nvidia", "Amd" oder leer für keine. Ohne Karte gibt es keinen GPU-Platz, dafür mindestens einen CPU-Platz.</summary>
    public string Karte
    {
        get => R.GpuPlaetze > 0 ? R.Grafikkarte : "";
        set
        {
            if (value.Length == 0) (E.GpuPlaetze, R.CpuPlaetze) = (0, Math.Max(1, R.CpuPlaetze));
            else
            {
                R.Grafikkarte = value;
                if (R.GpuPlaetze == 0) E.GpuPlaetze = 2;
            }
            MeldeKarte();
        }
    }

    public int GpuPlaetze { get => R.GpuPlaetze; set { E.GpuPlaetze = Math.Clamp(value, 0, 8); MeldeKarte(); } }
    public int CpuPlaetze { get => R.CpuPlaetze; set { R.CpuPlaetze = Math.Clamp(value, 0, 16); MeldeKarte(); } }
    public bool HatKarte => Karte.Length > 0;
    public bool IstAmd => Karte == "Amd";
    public bool IstNvidia => Karte == "Nvidia";

    private void MeldeKarte()
    {
        foreach (var n in new[] { nameof(Karte), nameof(GpuPlaetze), nameof(CpuPlaetze), nameof(HatKarte), nameof(IstAmd), nameof(IstNvidia), nameof(KartenHinweis) }) OnPropertyChanged(n);
    }

    /// <summary>Was Windows meldet, etwa "NVIDIA GeForce RTX 4070".</summary>
    [ObservableProperty] private string _karten = "";
    /// <summary>Ob HandBrake den Encoder der gewählten Karte findet.</summary>
    [ObservableProperty] private string _encoder = "";
    private EncoderFund? _nvenc, _vcn;
    private bool _handbrakeGelesen;

    /// <summary>Name für die Suche nach der Zahl der Encoder: die erkannte Karte des gewählten Herstellers, sonst nur der Hersteller.</summary>
    private string Kartenname => _namen.FirstOrDefault(n => Grafikkarten.Hersteller(n) == Karte) ?? (IstAmd ? "AMD Radeon" : "NVIDIA GeForce");
    private IReadOnlyList<string> _namen = [];

    public string Suche => Grafikkarten.Suche(Kartenname);
    public string Tabelle => Grafikkarten.NvidiaTabelle;

    public string KartenHinweis => !_handbrakeGelesen || !HatKarte ? ""
        : (IstAmd ? _vcn : _nvenc) is not null
            ? L("HandBrake can use this graphics card.", "HandBrake kann diese Grafikkarte nutzen.")
            : L("HandBrake does not find an encoder for this card. Maybe the driver is missing, or the card is too old. Without it, files with this setting stay in the queue.",
                "HandBrake findet für diese Karte keinen Encoder. Vielleicht fehlt der Treiber, oder die Karte ist zu alt. Ohne ihn bleiben Dateien mit dieser Einstellung in der Warteschlange liegen.");

    /// <summary>Liest Windows und HandBrake. Beim ersten Start wird das Erkannte gleich vorgeschlagen.</summary>
    private async Task ErkenneAsync()
    {
        if (_erkannt) return;
        _erkannt = true;
        Karten = L("Looking for graphics cards ...", "Sucht Grafikkarten ...");
        _namen = await Task.Run(Grafikkarten.Namen);
        if (_haupt.Sitzung.Werkzeuge.HandBrake is { } exe)
            try
            {
                var hb = await HandBrake.OeffneAsync(exe);
                (_nvenc, _vcn, _handbrakeGelesen) = (hb.Suche(EncoderVorgabe.Nvidia), hb.Suche(EncoderVorgabe.Amd), true);
            }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { }
        Encoder = !_handbrakeGelesen ? L("Whether HandBrake can use the card shows only once HandBrake is installed.", "Ob HandBrake die Karte nutzen kann, zeigt sich erst, wenn HandBrake installiert ist.") : "";
        if (!IstEingerichtet)
        {
            var vorschlag = _nvenc is not null ? "Nvidia" : _vcn is not null ? "Amd"
                : _handbrakeGelesen ? "" : _namen.Select(Grafikkarten.Hersteller).FirstOrDefault(h => h is not null);
            if (vorschlag is not null) Karte = vorschlag;
        }
        // Erst jetzt, damit alles auf einmal erscheint.
        Karten = _namen.Count == 0 ? L("Windows reports no graphics card.", "Windows meldet keine Grafikkarte.")
            : L("Windows reports: ", "Windows meldet: ") + string.Join(", ", _namen);
        MeldeKarte();
        OnPropertyChanged(nameof(Suche));
    }

    // --- Qualität -------------------------------------------------------------------------

    public string Stufe { get => E.Stufe; set { if (value is { Length: > 0 }) E.Stufe = value; OnPropertyChanged(); } }

    /// <summary>Die Stufen stehen fest im Code. Ihre Namen bleiben deutsch, sie sind Schlüssel in Einstellungen und Dateien.</summary>
    public KeyValuePair<string, string>[] Stufen { get; }

    /// <summary>Liegen auf D1 schon gemeinsame Einstellungen, gelten sie nach dem Speichern auch hier.</summary>
    [ObservableProperty] private string _vorhandene = "";

    private async Task LiesVorhandeneAsync()
    {
        var kopie = new AppEinstellungen { DieserRechner = new() { PfadD1 = R.PfadD1 } };
        var g = await Task.Run(() => { try { return Einstellungsspeicher.Vorhandene(kopie); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } });
        Vorhandene = g is null || R.PfadD1 == _haupt.Sitzung.Gespeichert().DieserRechner.PfadD1 ? ""
            : L($"This library already has shared settings from another computer (level {g.Stufe}). They apply here as well, what you choose on this page is not taken over.",
                $"Für diese Bibliothek gibt es schon gemeinsame Einstellungen von einem anderen Rechner (Stufe {g.Stufe}). Sie gelten auch hier, was du auf dieser Seite wählst, wird nicht übernommen.");
    }

    // --- Fertig ---------------------------------------------------------------------------

    public string Zusammenfassung
    {
        get
        {
            var nurEine = E.NurKonvertieren;
            var zeilen = new List<string>
            {
                E.IstGewaehlt ? nurEine ? L("Convert a library: ", "Bibliothek konvertieren: ") + Leer(R.PfadD1) : L("Compare two libraries: ", "Zwei Bibliotheken abgleichen: ") + $"D1 {Leer(R.PfadD1)}, D2 {Leer(R.PfadD2)}"
                    : L("Mode: not chosen yet", "Betriebsart: noch nicht gewählt"),
                L("Tools: ", "Werkzeuge: ") + (E.Werkzeuge.Where(w => w.Fehlt).Select(w => w.Paket.Name).ToArray() is { Length: > 0 } f ? L("missing ", "es fehlt ") + string.Join(", ", f) : L("all there", "alle da")),
                (HatKarte ? $"{KartenWahl.First(k => k.Key == Karte).Value}, " + L($"{GpuPlaetze} at the same time", $"{GpuPlaetze} gleichzeitig") : L("No graphics card", "Keine Grafikkarte"))
                    + ", CPU " + (CpuPlaetze == 0 ? L("does not convert", "konvertiert nicht") : L($"{CpuPlaetze} at the same time", $"{CpuPlaetze} gleichzeitig")),
                L("Quality level ", "Qualitätsstufe ") + Stufe,
            };
            return string.Join("\n", zeilen);
        }
    }

    private static string Leer(string pfad) => pfad.Trim().Length > 0 ? pfad : L("(missing)", "(fehlt)");

    /// <summary>Speichert und liest ein. Prüfung und Speichern übernimmt <see cref="EinstellungenViewModel"/>.</summary>
    [RelayCommand]
    private async Task FertigAsync()
    {
        // Dolby Vision und HDR10+ über die CPU brauchen einen Platz dort. Mit Grafikkarte nimmt die CPU dann nur diese Dateien.
        if (E.Gemeinsam.DynamischesHdr == DynamischesHdr.UeberCpu && R.CpuPlaetze == 0)
        {
            if (R.GpuPlaetze > 0) E.CpuNurDynamischesHdr = true;
            else R.CpuPlaetze = 1;
        }
        if (E.Fehlt is { Length: > 0 } fehlt)
        {
            _haupt.Meldung = E.Meldung = fehlt;
            return;
        }
        // Erst wechseln, dann speichern: Die Bibliothek baut sich so sichtbar neu auf.
        _haupt.AktiveAnsicht = Ansicht.Bibliothek;
        await E.SpeichernCommand.ExecuteAsync(null);
        if (!_haupt.IstEingerichtet)
        {
            // Gespeichert, aber ohne ffprobe lässt sich nichts einlesen. Sonst war die Bibliothek nicht erreichbar, das steht unten in der Leiste.
            var gespeichert = _haupt.Sitzung.Einstellungen.DieserRechner.IstEingerichtet;
            var meldung = gespeichert ? L("Saved. Without FFmpeg nothing can be scanned, please install it first.", "Gespeichert. Ohne FFmpeg lässt sich nichts einlesen, bitte zuerst installieren.") : _haupt.Meldung;
            _haupt.AktiveAnsicht = Ansicht.Einrichten;
            (Schritt, E.Meldung) = (gespeichert ? Einrichtungsschritt.Werkzeuge : Einrichtungsschritt.Bibliotheken, meldung);
            return;
        }
        if (_haupt.AbgleichenCommand.CanExecute(null)) await _haupt.AbgleichenCommand.ExecuteAsync(null);
    }
}
