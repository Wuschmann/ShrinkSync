using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Videoabgleich.App.ViewModels;

namespace Videoabgleich.App.Ansichten;

public partial class EntscheidungenAnsicht : UserControl
{
    public EntscheidungenAnsicht()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is EntscheidungenViewModel alt) alt.PropertyChanged -= Geaendert;
            if (e.NewValue is EntscheidungenViewModel neu) neu.PropertyChanged += Geaendert;
            ZeigeMassnahme();
        };
    }

    /// <summary>Spalten gehören nicht zum Elementbaum und lassen sich nicht über eine Bindung ausblenden.</summary>
    private void Geaendert(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(EntscheidungenViewModel.ZeigtEntschiedene)) ZeigeMassnahme();
    }

    private void ZeigeMassnahme() =>
        Massnahme.Visibility = (DataContext as EntscheidungenViewModel)?.ZeigtEntschiedene == true ? Visibility.Visible : Visibility.Collapsed;

    private void AuswahlGeaendert(object sender, SelectionChangedEventArgs e) =>
        (DataContext as EntscheidungenViewModel)?.SetzeMarkierte(Faelle.SelectedItems.Cast<EintragZeile>());
}
