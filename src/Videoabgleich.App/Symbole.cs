using System.Windows;
using System.Windows.Controls;
using Videoabgleich.App.ViewModels;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.App;

/// <param name="Zeichen">Zeichen aus Segoe Fluent Icons, auch in Segoe MDL2 Assets (Windows 10) enthalten</param>
public sealed record Symbol(string Zeichen, string Name, Ton Ton);

/// <summary>Die Bildsprache der App. Jedes Zeichen hat überall dieselbe Bedeutung.</summary>
public static class Symbole
{
    // Was mit einer Datei los ist
    public static readonly Symbol Original = new("\uE8B2", L("Original, not converted", "Original, nicht konvertiert"), Ton.Neutral);
    // Nicht dasselbe Zeichen wie L("Convert", "Konvertieren"): Bei grüner Akzentfarbe wären beide nicht zu unterscheiden.
    public static readonly Symbol Konvertiert = new("\uE930", L("Converted", "Konvertiert"), Ton.Gut);
    public static readonly Symbol Vermerkt = new("\uE8EC", L("Checked and noted, stays unconverted", "Geprüft und vermerkt, bleibt unkonvertiert"), Ton.Neutral);
    public static readonly Symbol Fehlt = new("\uE738", L("Missing on this side", "Fehlt auf dieser Seite"), Ton.Leise);
    public static readonly Symbol Gesperrt = new("\uE72E", L("Folder was not readable", "Ordner war nicht lesbar"), Ton.Fehler);

    // Was die App tun würde
    public static readonly Symbol Konvertieren = new("\uE73F", L("Convert", "Konvertieren"), Ton.Hinweis);
    public static readonly Symbol NachD2 = new("\uE72A", L("Copy to D2", "Nach D2 kopieren"), Ton.Hinweis);
    public static readonly Symbol NachD1 = new("\uE72B", L("Copy to D1", "Nach D1 kopieren"), Ton.Hinweis);
    public static readonly Symbol Ersetzen = new("\uE8AB", L("Replace original", "Original ersetzen"), Ton.Hinweis);
    public static readonly Symbol Verschieben = new("\uE8DE", L("Move on D2", "Auf D2 verschieben"), Ton.Hinweis);
    public static readonly Symbol Vermerken = new("\uE8EC", L("Note in the file", "In der Datei vermerken"), Ton.Hinweis);
    public static readonly Symbol Uebersprungen = new("\uE893", L("Skipped", "Übersprungen"), Ton.Leise);
    public static readonly Symbol Entscheiden = new("\uE9CE", L("Your decision needed", "Deine Entscheidung nötig"), Ton.Warnung);
    public static readonly Symbol Fertig = new("\uE73E", L("Nothing to do", "Nichts zu tun"), Ton.Gut);

    public static readonly Symbol Eingereiht = new("\uE823", L("In the queue", "In der Warteschlange"), Ton.Neutral);

    // Schritte des Ablaufs
    public static readonly Symbol Einlesen = new("\uE72C", L("Scan", "Einlesen"), Ton.Hinweis);
    public static readonly Symbol Sichern = new("\uE81C", L("Backups", "Sicherungen"), Ton.Hinweis);

    // Nur ein Hinweis, ohne Einfluss auf Stand und Plan
    public static readonly Symbol UntertitelFehlen = new("\uE7F0", L("Subtitles for an audio track are missing", "Untertitel zu einer Tonspur fehlen"), Ton.Leise);

    // Stufen eines Befunds
    public static readonly Symbol Info = new("\uE946", "Info", Ton.Neutral);
    public static readonly Symbol Warnung = new("\uE7BA", L("Warning", "Warnung"), Ton.Warnung);
    public static readonly Symbol Fehler = new("\uEA39", L("Error", "Fehler"), Ton.Fehler);

    public static Symbol Stufe(Stufe s) => s switch { Kern.Modell.Stufe.Fehler => Fehler, Kern.Modell.Stufe.Warnung => Warnung, _ => Info };

    public static Symbol Datei(Videodatei d) => d.IstKonvertiert ? Konvertiert : d.IstGeprueft ? Vermerkt : Original;

    public static Symbol Aktion(SyncAktion a, Einordnung e) => a switch
    {
        SyncAktion.Konvertieren => Konvertieren,
        SyncAktion.NachD1Kopieren => NachD1,
        SyncAktion.NachD2Kopieren => NachD2,
        SyncAktion.D1Ersetzen or SyncAktion.D2Ersetzen or SyncAktion.ErgebnisUebernehmen => Ersetzen with { Name = Anzeige.Aktion(a) },
        SyncAktion.BeideKopieren => Ersetzen with { Name = Anzeige.Aktion(a) },
        SyncAktion.AufD2Verschieben or SyncAktion.ErgebnisVerwerfen => Verschieben with { Name = Anzeige.Aktion(a) },
        SyncAktion.Vermerken or SyncAktion.Nachmarkieren => Vermerken with { Name = Anzeige.Aktion(a) },
        SyncAktion.Auslassen => Uebersprungen,
        SyncAktion.Entscheiden => Entscheiden,
        _ => e == Einordnung.Unbekannt ? Gesperrt : Fertig,
    };

    public static Symbol Gruppe(Gruppe g) => g switch
    {
        ViewModels.Gruppe.Konvertieren => Konvertieren,
        ViewModels.Gruppe.Kopieren => NachD2,
        ViewModels.Gruppe.Ersetzen => Ersetzen,
        ViewModels.Gruppe.Verschieben => Verschieben,
        ViewModels.Gruppe.Eingereiht => Eingereiht,
        ViewModels.Gruppe.Uebersprungen => Uebersprungen,
        ViewModels.Gruppe.Entscheidung => Entscheiden,
        ViewModels.Gruppe.Fertig => Fertig,
        ViewModels.Gruppe.Unbekannt => Gesperrt,
        _ => new("\uE8FD", L("All", "Alle"), Ton.Neutral),
    };

    public static KeyValuePair<string, Symbol[]>[] Zeichenerklaerung(bool nurEine) => nurEine ?
    [
        new(L("Column Status: what is there", "Spalte Stand: was daliegt"), [Original, Konvertiert, Vermerkt]),
        new(L("Next to it: what is planned", "Daneben: was geplant ist"), [Konvertieren, Ersetzen, Vermerken, Uebersprungen, Entscheiden, Fertig]),
        new(L("Folders and filters: job waiting or running", "Ordner und Filter: Auftrag wartet oder läuft"), [Eingereiht]),
        new(L("After the file name: just a hint", "Hinter dem Dateinamen: nur ein Hinweis"), [UntertitelFehlen, Fehler with { Name = L("Failed last time", "Zuletzt fehlgeschlagen") }]),
        new(L("Findings", "Befunde"), [Info, Warnung, Fehler]),
    ] :
    [
        new(L("Columns D1 and D2: what is there", "Spalten D1 und D2: was dort liegt"), [Original, Konvertiert, Vermerkt, Fehlt, Gesperrt]),
        new(L("In between: what is planned", "Dazwischen: was geplant ist"), [Konvertieren, NachD2, NachD1, Ersetzen, Verschieben, Vermerken, Uebersprungen, Entscheiden, Fertig]),
        new(L("Folders and filters: job waiting or running", "Ordner und Filter: Auftrag wartet oder läuft"), [Eingereiht]),
        new(L("After the file name: just a hint", "Hinter dem Dateinamen: nur ein Hinweis"), [UntertitelFehlen, Fehler with { Name = L("Failed last time", "Zuletzt fehlgeschlagen") }]),
        new(L("Findings", "Befunde"), [Info, Warnung, Fehler]),
    ];
}

/// <summary>Für XAML: aus der Stufe eines Befunds sein Symbol.</summary>
public sealed class Stufensymbol : System.Windows.Data.IValueConverter
{
    public static Stufensymbol Wandler { get; } = new();
    public object Convert(object wert, Type ziel, object? parameter, System.Globalization.CultureInfo kultur) => wert is Stufe s ? Symbole.Stufe(s) : DependencyProperty.UnsetValue;
    public object ConvertBack(object wert, Type ziel, object? parameter, System.Globalization.CultureInfo kultur) => throw new NotSupportedException();
}

/// <summary>Färbt Text und Flächen nach einem <see cref="App.Ton"/>, passend zum hellen oder dunklen Thema.</summary>
public static class Faerbung
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(Ton?), typeof(Faerbung), new(null,
        (d, e) => ((FrameworkElement)d).SetResourceReference(TextBlock.ForegroundProperty, (Ton?)e.NewValue switch
        {
            Ton.Gut => "SystemFillColorSuccessBrush",
            Ton.Hinweis => "AccentTextFillColorPrimaryBrush",
            Ton.Warnung => "SystemFillColorCautionBrush",
            Ton.Fehler => "SystemFillColorCriticalBrush",
            Ton.Leise => "TextFillColorTertiaryBrush",
            _ => "TextFillColorPrimaryBrush",
        })));
    public static Ton? GetText(DependencyObject d) => (Ton?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, Ton? t) => d.SetValue(TextProperty, t);

    public static readonly DependencyProperty FlaecheProperty = DependencyProperty.RegisterAttached("Flaeche", typeof(Ton?), typeof(Faerbung), new(null,
        (d, e) => ((FrameworkElement)d).SetResourceReference(Border.BackgroundProperty, (Ton?)e.NewValue switch
        {
            Ton.Gut => "SystemFillColorSuccessBackgroundBrush",
            Ton.Warnung => "SystemFillColorCautionBackgroundBrush",
            Ton.Fehler => "SystemFillColorCriticalBackgroundBrush",
            _ => "SystemFillColorNeutralBackgroundBrush",
        })));
    public static Ton? GetFlaeche(DependencyObject d) => (Ton?)d.GetValue(FlaecheProperty);
    public static void SetFlaeche(DependencyObject d, Ton? t) => d.SetValue(FlaecheProperty, t);
}
