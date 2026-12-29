using System.Windows;
using Videoabgleich.App.ViewModels;

namespace Videoabgleich.App;

public partial class Vorschaufenster : Window
{
    public Vorschaufenster(Vorschau v)
    {
        InitializeComponent();
        DataContext = v;
        Kopf.Text = v.Zeilen.Count == 0 ? v.Titel : L($"{v.Titel}: {Anzeige.Anzahl(v.Zeilen.Count, "file", "files")}", $"{v.Titel}: {Anzeige.Anzahl(v.Zeilen.Count, "Datei", "Dateien")}");
        if (v.Zeilen.Count == 0)
        {
            Dateien.Visibility = Visibility.Collapsed;
            (Width, SizeToContent, ResizeMode) = (520, SizeToContent.Height, ResizeMode.NoResize);
        }
        // Bei Unumkehrbarem löst die Eingabetaste das Zurück aus, nicht das Löschen.
        if (v.Gefahr) Nein.IsDefault = true;
        else
        {
            Ja.IsDefault = true;
            Ja.SetResourceReference(StyleProperty, "AccentButtonStyle");
        }
    }

    private void Bestaetigt(object sender, RoutedEventArgs e) => DialogResult = true;
}
