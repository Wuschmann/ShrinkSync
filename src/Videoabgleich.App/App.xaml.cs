using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Markup;
using Videoabgleich.App.ViewModels;
using Videoabgleich.Kern;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Sync;

namespace Videoabgleich.App;

public partial class App : Application
{
    private Mutex? _einzeln;
    private Sitzung? _sitzung;
    private bool _abgestuerzt;

    /// <summary>Die Sprache muss feststehen, bevor App.xaml geladen wird, dort stehen schon Texte.</summary>
    public App()
    {
        if (!Uebersetzung.Gewaehlt) Uebersetzung.Waehle(Einstellungsspeicher.LiesSprache(Einstellungsdatei(Environment.GetCommandLineArgs())));
    }

    private static string? Wert(string[] args, string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;

    /// <summary>--einstellungen &lt;Datei&gt;: eigenes Profil, zum Beispiel für Testdaten</summary>
    private static string Einstellungsdatei(string[] args) => Path.GetFullPath(Wert(args, "--einstellungen") ?? Einstellungsspeicher.Standarddatei);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = Uebersetzung.Kultur;
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(Uebersetzung.Kultur.IetfLanguageTag)));

        string? Wert(string name) => App.Wert(e.Args, name);

        // --thema hell | dunkel, sonst gilt die Windows-Einstellung
        if (Wert("--thema") is { } thema)
#pragma warning disable WPF0001 // ThemeMode ist noch als Vorschau gekennzeichnet
            ThemeMode = thema == "dunkel" ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001

        var datei = Einstellungsdatei(e.Args);
        var protokolle = Path.Combine(Path.GetDirectoryName(datei)!, Sitzung.Protokollordner);
        DispatcherUnhandledException += (_, x) => { x.Handled = true; Stuerze(protokolle, x.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Stuerze(protokolle, x.ExceptionObject as Exception ?? new InvalidOperationException($"{x.ExceptionObject}"));
        // Zwei Fenster mit demselben Profil würden sich gegenseitig die Entscheidungen überschreiben.
        _einzeln = new(true, Programm.Name + "_" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(datei.ToLowerInvariant()))), out var neu);
        if (!neu)
        {
            Hinweis(L($"{Programm.Name} is already running.", $"{Programm.Name} läuft schon."));
            return;
        }
        new Hauptfenster(new HauptViewModel(_sitzung = new Sitzung(datei))).Show();
    }

    /// <summary>Hält den Grund fest und beendet die App. Weiterarbeiten wäre ein Risiko: Niemand weiß, was noch stimmt.</summary>
    private void Stuerze(string protokolle, Exception fehler)
    {
        if (Interlocked.Exchange(ref _abgestuerzt, true)) return;
        var bericht = Protokoll.SchreibeAbsturz(protokolle, fehler);
        // Sonst liefe HandBrake ohne die App weiter. Nicht im Oberflächenthread, der könnte sich selbst blockieren.
        if (_sitzung is { } s)
            try { Task.Run(s.BeendeAsync).Wait(TimeSpan.FromSeconds(10)); }
            catch (AggregateException) { }
        MessageBox.Show(L($"{Programm.Name} ran into an unexpected error and will close.\n\n{fehler.Message}\n\n", $"{Programm.Name} ist auf einen unerwarteten Fehler gestoßen und wird beendet.\n\n{fehler.Message}\n\n") +
            L("Waiting conversions stay in the list. Queue copies again after the restart.", "Wartende Konvertierungen bleiben in der Liste. Kopien stellst du nach dem Neustart neu ein.") +
            (bericht is null ? "" : L($"\n\nThe details are in\n{bericht}", $"\n\nDie Einzelheiten stehen in\n{bericht}")), Programm.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        Environment.Exit(1);
    }

    private void Hinweis(string text)
    {
        MessageBox.Show(text, Programm.Name, MessageBoxButton.OK, MessageBoxImage.Information);
        Shutdown();
    }
}
