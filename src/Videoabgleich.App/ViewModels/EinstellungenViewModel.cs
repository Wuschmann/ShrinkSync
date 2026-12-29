using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.App.ViewModels;

/// <param name="KannInstallieren">winget ist da. Sonst bleibt nur die Downloadseite.</param>
public sealed record WerkzeugZeile(Werkzeugpaket Paket, string? Fundort, bool KannInstallieren)
{
    public Symbol Symbol => Fundort is null ? Symbole.Fehler : Symbole.Fertig;
    public bool Fehlt => Fundort is null;
    public string Text => Fundort ?? (KannInstallieren ? L("Missing on this computer.", "Fehlt auf diesem Rechner.") : L("Missing. Automatic installation is not possible here because winget is missing. Please get it from the download page and then search again.", "Fehlt. Automatisch installieren geht hier nicht, weil winget fehlt. Bitte von der Downloadseite holen und dann erneut suchen."));
}

/// <summary>Bearbeitet eine Kopie der Einstellungen. Erst "Speichern" macht sie gültig.</summary>
public sealed partial class EinstellungenViewModel : ObservableObject
{
    private readonly HauptViewModel _haupt;
    private AppEinstellungen _kopie;
    /// <summary>Gewählte Betriebsart, null = beim ersten Start noch keine. Gespeichert wird nur der leere Pfad D2.</summary>
    private bool? _nurEine;

    public EinstellungenViewModel(HauptViewModel haupt)
    {
        _haupt = haupt;
        _kopie = Kopie();
        _nurEine = Gespeichert;
    }

    private bool? Gespeichert => _haupt.Sitzung.Gespeichert() is var e && e.DieserRechner.IstEingerichtet ? !new Pfade(e).HatD2 : null;

    public bool NurKonvertieren { get => _nurEine == true; set { if (value) SetzeBetriebsart(true); } }
    public bool AuchAbgleichen { get => _nurEine == false; set { if (value) SetzeBetriebsart(false); } }
    public bool IstGewaehlt => _nurEine is not null;
    public bool OhneBetriebsart => _nurEine is null;
    public string TitelD1 => NurKonvertieren ? L("Library", "Bibliothek") : L("D1, sets the folder structure", "D1, gibt die Ordnerstruktur vor");
    public string TitelD2 => L("D2, is matched to D1", "D2, wird an D1 angeglichen");
    public string EinrichtenText => NurKonvertieren ? L("Save and scan", "Speichern und einlesen") : L("Save and compare", "Speichern und abgleichen");
    public string ArbeitsordnerTitel => L("Work folders directly under ", "Arbeitsordner direkt unter ") + (NurKonvertieren ? L("the library", "der Bibliothek") : L("D1 or D2", "D1 oder D2"));

    private void SetzeBetriebsart(bool nurEine)
    {
        _nurEine = nurEine;
        foreach (var n in new[] { nameof(NurKonvertieren), nameof(AuchAbgleichen), nameof(IstGewaehlt), nameof(OhneBetriebsart), nameof(TitelD1), nameof(EinrichtenText), nameof(ArbeitsordnerTitel) }) OnPropertyChanged(n);
        PruefeNeu();
    }

    public string PfadD1 { get => DieserRechner.PfadD1; set { DieserRechner.PfadD1 = value; OnPropertyChanged(); PruefeNeu(); } }
    public string PfadD2 { get => DieserRechner.PfadD2; set { DieserRechner.PfadD2 = value; OnPropertyChanged(); PruefeNeu(); } }

    public int GpuPlaetze
    {
        get => DieserRechner.GpuPlaetze;
        set
        {
            DieserRechner.GpuPlaetze = value;
            // Ohne Grafikkarte bliebe sonst alles außer Dolby Vision und HDR10+ liegen.
            if (value <= 0) CpuNurDynamischesHdr = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HatGpuPlaetze));
        }
    }
    public bool HatGpuPlaetze => GpuPlaetze > 0;

    /// <summary>Die CPU ist für Dolby Vision und HDR10+ reserviert. Dann müssen diese Dateien auch über die CPU laufen.</summary>
    public bool CpuNurDynamischesHdr
    {
        get => DieserRechner.CpuNurDynamischesHdr;
        set
        {
            if (value == DieserRechner.CpuNurDynamischesHdr) return;
            DieserRechner.CpuNurDynamischesHdr = value;
            // x265 lastet mit einer 4K-Datei auch viele Kerne aus. Ändern lässt sich die Zahl trotzdem.
            if (value) (DieserRechner.CpuPlaetze, Gemeinsam.DynamischesHdr) = (1, DynamischesHdr.UeberCpu);
            foreach (var n in new[] { nameof(CpuNurDynamischesHdr), nameof(DynamischesHdrFrei), nameof(DieserRechner), nameof(Gemeinsam) }) OnPropertyChanged(n);
        }
    }
    public bool DynamischesHdrFrei => !CpuNurDynamischesHdr;

    /// <summary>Eine schon gezeigte Meldung gilt nach einer neuen Eingabe vielleicht nicht mehr.</summary>
    private void PruefeNeu()
    {
        if (Meldung.Length > 0) _haupt.Meldung = Meldung = Fehlt;
    }

    /// <summary>Vom gespeicherten Stand: Ohne angeschlossene D2 fehlte sonst ihr Pfad und ginge beim Speichern verloren.</summary>
    private AppEinstellungen Kopie() => JsonDatei.AusZeile<AppEinstellungen>(JsonDatei.Zeile(_haupt.Sitzung.Gespeichert()))!;

    public GemeinsameEinstellungen Gemeinsam => _kopie.Gemeinsam;
    public RechnerEinstellungen DieserRechner => _kopie.DieserRechner;
    public string[] Grafikkarten { get; } = ["Nvidia", "Amd"];

    public KeyValuePair<DynamischesHdr, string>[] DynamischesHdrWahl { get; } =
    [
        new(DynamischesHdr.Ueberspringen, L("Skip and note in the file", "Überspringen und in der Datei vermerken")),
        new(DynamischesHdr.UeberCpu, L("Via the CPU, very slow, is kept", "Über die CPU, sehr langsam, bleibt erhalten")),
        new(DynamischesHdr.UeberGpu, L("Via the GPU, is lost", "Über die GPU, geht verloren")),
    ];
    public KeyValuePair<string, string>[] UntertitelWahl { get; } =
    [
        new("", L("Always", "Immer")), new("ger", L("Except for German", "Außer bei Deutsch")), new("eng", L("Except for English", "Außer bei Englisch")), new("ger eng", L("Except for German and English", "Außer bei Deutsch und Englisch")),
    ];
    public KeyValuePair<string, string>[] SprachWahl { get; } = [new("", L("Same as Windows", "Wie Windows")), new("en", "English"), new("de", "Deutsch")];
    public KeyValuePair<HdrModus, string>[] HdrWahl { get; } =
    [
        new(HdrModus.Gpu, L("Via the graphics card, fast", "Über die Grafikkarte, schnell")), new(HdrModus.Cpu, L("Only via the CPU, slow", "Nur über die CPU, langsam")), new(HdrModus.Auslassen, L("Skip", "Überspringen")),
    ];

    public string Stufe
    {
        get => Gemeinsam.Stufe;
        set { Gemeinsam.Stufe = value; OnPropertyChanged(); OnPropertyChanged(nameof(StufenText)); }
    }

    /// <summary>Wofür die Stufe gedacht ist. Die Werte selbst stehen fest im Code.</summary>
    public string StufenText => Beschreibung(Gemeinsam.AktiveStufe.Name);

    public static string Beschreibung(string stufe) => stufe switch
    {
        "Transparent" => L("Indistinguishable from the original. Often saves little with good sources.", "Vom Original nicht zu unterscheiden. Spart bei guten Quellen oft wenig."),
        "Konservativ" => L("Distinguishable from the original only at high magnification and saves considerably more. Usually the best choice for everyday use.", "Nur bei starker Vergrößerung vom Original zu unterscheiden und spart deutlich mehr. Für den Alltag meist die beste Wahl."),
        "Sparsam" => L("Fine details such as skin or foliage become smoother. For recordings where not every detail matters.", "Feine Details wie Haut oder Laub werden glatter. Für Aufnahmen, bei denen es nicht auf jedes Detail ankommt."),
        "Aggressiv" => L("Visibly softer, banding is possible in dark areas. Only if space matters more than the picture.", "Sichtbar weicher, in dunklen Flächen sind Streifen möglich. Nur, wenn Platz wichtiger ist als das Bild."),
        _ => "",
    };

    public WerkzeugZeile[] Werkzeuge => [.. _haupt.Sitzung.Werkzeuge.Pakete.Select(p => new WerkzeugZeile(p.Paket, p.Fundort, _haupt.Sitzung.Winget is not null))];
    private Werkzeugpaket[] Fehlende => [.. _haupt.Sitzung.Werkzeuge.Pakete.Where(p => p.Fundort is null).Select(p => p.Paket)];
    public bool KannInstallieren => _haupt.Sitzung.Winget is not null && Fehlende.Length > 0;
    public HauptViewModel Haupt => _haupt;

    // Ordnernamen können Leerzeichen enthalten, deshalb einer je Zeile.
    public string Arbeitsordner
    {
        get => string.Join(Environment.NewLine, Gemeinsam.Arbeitsordner);
        set => Setze(Gemeinsam.Arbeitsordner, value, '\r', '\n');
    }
    public string Systemordner
    {
        get => string.Join(Environment.NewLine, Gemeinsam.Systemordner);
        set => Setze(Gemeinsam.Systemordner, value, '\r', '\n');
    }
    public string Dateiendungen
    {
        get => string.Join(" ", Gemeinsam.Dateiendungen);
        set => Setze(Gemeinsam.Dateiendungen, value, ' ', '\r', '\n');
    }

    [ObservableProperty] private string _meldung = "";

    private static void Setze(List<string> liste, string text, params char[] trenner)
    {
        liste.Clear();
        liste.AddRange(text.Split(trenner, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>Zeigt den gespeicherten Stand, nicht gespeicherte Eingaben verfallen.</summary>
    public void Oeffne()
    {
        _kopie = Kopie();
        _nurEine = Gespeichert;
        Meldung = "";
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void Waehle(string feld)
    {
        var bisher = feld switch { "D1" => DieserRechner.PfadD1, "D2" => DieserRechner.PfadD2, _ => DieserRechner.Zwischenspeicher };
        var d = new OpenFolderDialog { Title = feld is "D1" or "D2" ? NurKonvertieren ? L("Library folder", "Ordner der Bibliothek") : L($"Library folder {feld}", $"Ordner der Bibliothek {feld}") : L("Local cache", "Lokaler Zwischenspeicher"), InitialDirectory = bisher };
        if (d.ShowDialog() != true) return;
        if (feld == "D1") PfadD1 = d.FolderName;
        else if (feld == "D2") PfadD2 = d.FolderName;
        else { DieserRechner.Zwischenspeicher = d.FolderName; OnPropertyChanged(nameof(DieserRechner)); }
    }

    [RelayCommand]
    private void SucheWerkzeuge()
    {
        _haupt.Sitzung.SucheWerkzeuge();
        OnPropertyChanged(nameof(Werkzeuge));
        OnPropertyChanged(nameof(KannInstallieren));
        _haupt.EinstellungenGelten(false);
    }

    /// <summary>Installiert nach Rückfrage alles Fehlende. In der App selbst steckt keines der Programme.</summary>
    [RelayCommand]
    private Task InstallierenAsync() => _haupt.VersucheAsync(async () =>
    {
        if (_haupt.Sitzung.Winget is not { } winget || Fehlende is not { Length: > 0 } pakete) return;
        if (!_haupt.Bestaetigt(new(L("Install tools", "Werkzeuge installieren"), L($"Download {string.Join(" and ", pakete.Select(p => p.Name))} from the internet with winget and install?\n" +
                "By installing, you accept the licenses of these programs. Windows may ask for permission.",
            $"{string.Join(" und ", pakete.Select(p => p.Name))} mit winget aus dem Internet laden und installieren?\n" +
                "Mit dem Installieren stimmst du den Lizenzen dieser Programme zu. Windows fragt dabei vielleicht nach der Erlaubnis."), [], L("Install", "Installieren")))) return;
        var codes = new Dictionary<Werkzeugpaket, int>();
        foreach (var p in pakete)
        {
            _haupt.Meldung = Meldung = L($"Installing {p.Name}, this can take a few minutes ...", $"Installiert {p.Name}, das kann einige Minuten dauern ...");
            codes[p] = (await p.InstalliereAsync(winget)).Exitcode;
        }
        SucheWerkzeuge();
        _haupt.Meldung = Meldung = Fehlende is { Length: > 0 } offen
            ? L($"Not installed: {string.Join(", ", offen.Select(p => $"{p.Name} (winget reports {(codes.TryGetValue(p, out var c) ? $"0x{c:X}" : "nothing")})"))}. Please get it from the download page.",
                $"Nicht installiert: {string.Join(", ", offen.Select(p => $"{p.Name} (winget meldet {(codes.TryGetValue(p, out var c) ? $"0x{c:X}" : "nichts")})"))}. Hol es bitte von der Downloadseite.")
            : L("All tools are there.", "Alle Werkzeuge sind da.");
    });

    /// <summary>Was für die gewählte Betriebsart noch fehlt, leer = nichts.</summary>
    public string Fehlt => _nurEine switch
    {
        null => L("First choose what you want to do.", "Wähle zuerst, was du tun möchtest."),
        true => DieserRechner.PfadD1.Trim().Length == 0 ? L("Please choose the library folder.", "Bitte den Ordner der Bibliothek wählen.") : "",
        _ => DieserRechner.PfadD1.Trim().Length == 0 || DieserRechner.PfadD2.Trim().Length == 0 ? L("To compare, please choose both folders.", "Zum Abgleichen bitte beide Ordner wählen.") : "",
    };

    [RelayCommand]
    private Task SpeichernAsync() => _haupt.VersucheAsync(() =>
    {
        if ((Meldung = Fehlt).Length > 0) return Task.CompletedTask;
        if (NurKonvertieren) DieserRechner.PfadD2 = "";
        // Unter 1 oder über 100 ergäben die Werte keinen Sinn.
        (Gemeinsam.MindestersparnisProzent, Gemeinsam.SicherungTage) = (Math.Clamp(Gemeinsam.MindestersparnisProzent, 0, 90), Math.Max(1, Gemeinsam.SicherungTage));
        var r = DieserRechner;
        (r.CpuPlaetze, r.GpuPlaetze, r.FfprobeParallel, r.ReserveGb) = (Math.Clamp(r.CpuPlaetze, 0, 16), Math.Clamp(r.GpuPlaetze, 0, 8), Math.Clamp(r.FfprobeParallel, 1, 16), Math.Max(0, r.ReserveGb));
        // Ohne CPU-Platz käme auch Dolby Vision nie an die Reihe. Die gemeinsame Einstellung kann ein anderer Rechner geändert haben.
        if (r.GpuPlaetze == 0) r.CpuNurDynamischesHdr = false;
        if (r.CpuNurDynamischesHdr) (r.CpuPlaetze, Gemeinsam.DynamischesHdr) = (Math.Max(1, r.CpuPlaetze), DynamischesHdr.UeberCpu);
        // Kann sich geändert haben, während diese Seite offen war.
        r.ErledigtAufgeraeumtBis = _haupt.Sitzung.Einstellungen.DieserRechner.ErledigtAufgeraeumtBis;
        var lief = _haupt.Sitzung.Konverter?.Laeuft == true;
        var andere = _haupt.Sitzung.Uebernimm(_kopie);
        Oeffne();
        Meldung = lief ? L("Saved. The number of slots applies immediately, the running converter takes over the other values at its next start.", "Gespeichert. Die Zahl der Plätze gilt sofort, die übrigen Werte übernimmt der laufende Konverter beim nächsten Start.") : L("Saved.", "Gespeichert.");
        _haupt.EinstellungenGelten(andere);
        return Task.CompletedTask;
    });
}
