using System.Windows;
using System.Windows.Controls;
using Videoabgleich.App.ViewModels;

namespace Videoabgleich.App;

/// <summary>Tabellenspalten je nach Zahl der Bibliotheken. Spalten gehören nicht zum Elementbaum und lassen sich
/// deshalb nicht wie andere Elemente über eine Bindung ausblenden.</summary>
public static class Betriebsart
{
    public static void Beobachte(HauptViewModel? haupt, DataGridColumn[] nurZwei, DataGridColumn[] nurEine)
    {
        if (haupt is null) return;
        Setze();
        haupt.PropertyChanged += (_, e) => { if (string.IsNullOrEmpty(e.PropertyName)) Setze(); };

        void Setze()
        {
            foreach (var s in nurZwei) s.Visibility = haupt.HatD2 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var s in nurEine) s.Visibility = haupt.HatD2 ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
