using System.Windows;
using System.Windows.Controls;
using Videoabgleich.App.ViewModels;

namespace Videoabgleich.App.Ansichten;

public partial class WarteschlangeAnsicht : UserControl
{
    public WarteschlangeAnsicht()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not WarteschlangeViewModel w) return;
            Setze();
            w.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(w.MehrereRechner)) Setze(); };
            // Spalten gehören nicht zum Elementbaum, eine Bindung wirkt dort nicht.
            void Setze() => SpalteRechner.Visibility = w.MehrereRechner ? Visibility.Visible : Visibility.Collapsed;
        };
    }
}
