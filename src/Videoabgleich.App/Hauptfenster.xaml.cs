using System.ComponentModel;
using System.Windows;
using Videoabgleich.App.ViewModels;

namespace Videoabgleich.App;

public partial class Hauptfenster : Window
{
    private readonly HauptViewModel _vm;
    private bool _beendet;

    public Hauptfenster(HauptViewModel vm)
    {
        InitializeComponent();
        // Full HD, auf kleineren oder skalierten Bildschirmen höchstens der freie Platz ohne Taskleiste.
        var frei = SystemParameters.WorkArea;
        Width = Math.Min(1920, frei.Width);
        Height = Math.Min(1080, frei.Height);
        DataContext = _vm = vm;
        vm.Dialog = v => new Vorschaufenster(v) { Owner = this }.ShowDialog() == true;
        vm.Vergleichsfenster = (paar, titel) => new Vergleichsfenster(paar, titel) { Owner = this }.Show();
        Navigation.SelectionChanged += (_, _) => vm.AktiveAnsicht = (Ansicht)Navigation.SelectedIndex;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.AktiveAnsicht)) ZeigeAnsicht(); };
        ZeigeAnsicht();
        Loaded += (_, _) => vm.ZeigeErsteAnsicht();
        Closing += BeimSchliessen;
    }

    private void ZeigeAnsicht()
    {
        Navigation.SelectedIndex = (int)_vm.AktiveAnsicht;
        // Dieselbe Reihenfolge wie in Ansicht und Seitenleiste.
        FrameworkElement[] ansichten = [Bibliothek, Entscheidungen, Warteschlange, Sicherungen, Einrichtung, Einstellungen, Hilfe];
        for (var i = 0; i < ansichten.Length; i++) ansichten[i].Visibility = i == Navigation.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BeimSchliessen(object? sender, CancelEventArgs e)
    {
        if (_beendet) return;
        e.Cancel = true;
        if (_vm.Sitzung.Arbeitet && !_vm.Bestaetigt(new(L("Quit", "Beenden"),
            L("Work is still in progress. Quitting cancels it. The originals stay unchanged, and started conversions keep waiting in the list.", "Es wird noch gearbeitet. Beim Beenden bricht die Arbeit ab. Die Originale bleiben unverändert, und angefangene Konvertierungen warten weiter in der Liste."), [], L("Cancel and quit", "Abbrechen und beenden")))) return;
        IsEnabled = false;
        _vm.Meldung = L("Cleaning up and quitting ...", "Räumt auf und beendet ...");
        await _vm.Sitzung.BeendeAsync();
        _beendet = true;
        // Nicht aus dem laufenden Closing heraus schließen, das lässt WPF nicht zu.
        _ = Dispatcher.BeginInvoke(Close);
    }
}
