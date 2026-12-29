using System.Windows.Controls;
using Videoabgleich.App.ViewModels;

namespace Videoabgleich.App.Ansichten;

public partial class SicherungenAnsicht : UserControl
{
    public SicherungenAnsicht()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Betriebsart.Beobachte((DataContext as SicherungenViewModel)?.Haupt, [SpalteSeite], []);
    }

    private void AuswahlGeaendert(object sender, SelectionChangedEventArgs e) => (DataContext as SicherungenViewModel)?.SetzeMarkierte(Liste.SelectedItems);
}
