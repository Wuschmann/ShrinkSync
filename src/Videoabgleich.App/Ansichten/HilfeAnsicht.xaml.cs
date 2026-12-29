using System.Windows.Controls;
using System.Windows.Threading;
using Videoabgleich.App.ViewModels;

namespace Videoabgleich.App.Ansichten;

public partial class HilfeAnsicht : UserControl
{
    public HilfeAnsicht()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            // Erst nach dem Aufbau der Seite, vorher gibt es nichts, wohin man blättern könnte.
            if (DataContext is HilfeViewModel vm) vm.UeberGewuenscht += () => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Rolle.ScrollToEnd());
        };
    }
}
