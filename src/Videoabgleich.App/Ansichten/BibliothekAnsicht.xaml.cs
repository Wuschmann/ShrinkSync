using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Videoabgleich.App.ViewModels;

namespace Videoabgleich.App.Ansichten;

public partial class BibliothekAnsicht : UserControl
{
    public BibliothekAnsicht()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not BibliothekViewModel vm) return;
            Betriebsart.Beobachte(vm.Haupt, [OrdnerD1, OrdnerD2, DateiD1, DateiZeichen, DateiD2], [OrdnerGroesse, DateiStand, DateiZeichenEinzeln, DateiGroesse]);
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.ZeigtEingereihte)) OrdnerEingereiht.Visibility = vm.ZeigtEingereihte ? Visibility.Visible : Visibility.Collapsed;
            };
        };
    }

    private BibliothekViewModel Vm => (BibliothekViewModel)DataContext;

    private void OrdnerDoppelklick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is TextBlock { DataContext: OrdnerKnoten k }) Vm.KlappeCommand.Execute(k);
    }

    private void OrdnerTaste(object sender, KeyEventArgs e)
    {
        if (Vm.AktiverOrdner is not { } k) return;
        switch (e.Key)
        {
            case Key.Right when k is { Klappbar: true, IstOffen: false }:
            case Key.Left when k is { Klappbar: true, IstOffen: true }:
                Vm.KlappeCommand.Execute(k);
                break;
            case Key.Left when k.Eltern is { } eltern:
                Vm.AktiverOrdner = eltern;
                break;
            case Key.Space:
                k.Auswahl = k.Auswahl != true;
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void DateiTaste(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Vm.AktiveZeile is not { Waehlbar: true } z) return;
        z.Ausgewaehlt = !z.Ausgewaehlt;
        e.Handled = true;
    }
}
