using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Videoabgleich.Kern.Bildvergleich;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.App;

/// <summary>Spielt zwei Fassungen im Gleichlauf ab. Angehalten zeigt es die volle Auflösung.</summary>
public partial class Vergleichsfenster : Window
{
    private sealed record Stelle(double Sek, string Grund)
    {
        public string Text => Anzeige.Dauer(Sek);
        public string Zeichen => Grund == "dunkel" ? "\uE708" : "\uE805";
    }

    private static readonly double[] Zoomwerte = [0, 1, 2, 4];

    private readonly Vergleichspaar _paar;
    private readonly CancellationTokenSource _ende = new();
    private Wiedergabe? _lauf;
    private double _sek;
    private double? _gewuenscht;
    private bool _laedt, _reglerFolgt;

    public Vergleichsfenster(Vergleichspaar paar, string titel)
    {
        _paar = paar;
        InitializeComponent();
        Title = L("Picture comparison: ", "Bildvergleich: ") + titel;
        (NameLinks.Text, AngabenLinks.Text) = Beschreibe(paar.Links, paar.InfoLinks);
        (NameLinks.ToolTip, NameRechts.ToolTip) = (paar.Links, paar.Rechts);
        (NameRechts.Text, AngabenRechts.Text) = Beschreibe(paar.Rechts, paar.InfoRechts);
        var (b, h) = paar.Groesse(int.MaxValue);
        Bild.Vollgroesse = new(b, h);
        Bild.Gezoomt += richtung => Zoomstufe.SelectedIndex = Math.Clamp(Zoomstufe.SelectedIndex + richtung, 0, Zoomwerte.Length - 1);
        (Regler.Maximum, Regler.LargeChange, Regler.SmallChange) = (paar.DauerSek, 10, 1);
        Dauer.Text = Anzeige.Dauer(paar.DauerSek);
        PreviewKeyDown += Taste;
        Loaded += (_, _) =>
        {
            // Nicht am Anfang beginnen, dort ist es meist schwarz.
            Springe(paar.DauerSek * 0.2);
            _ = SucheStellenAsync();
        };
        Closed += (_, _) =>
        {
            _ende.Cancel();
            Halte();
        };
    }

    private static (string, string) Beschreibe(string pfad, MedienInfo i)
    {
        var v = i.Video!;
        var mbit = i.DauerSek > 0 && new FileInfo(pfad) is { Exists: true } f ? $", {Anzeige.Groesse(f.Length)}, {(f.Length * 8 / i.DauerSek / 1e6).ToString("0.0", Kultur)} Mbit/s" : "";
        return (Path.GetFileName(pfad), $"{Anzeige.Codec(v.Codec)} {v.Breite}x{v.Hoehe}{(v.IstHdr ? L(", HDR converted", ", HDR umgerechnet") : "")}{mbit}");
    }

    private void OrdnerLinks(object sender, RoutedEventArgs e) => ViewModels.HauptViewModel.ZeigeImOrdner(_paar.Links);
    private void OrdnerRechts(object sender, RoutedEventArgs e) => ViewModels.HauptViewModel.ZeigeImOrdner(_paar.Rechts);

    // --- Standbild ------------------------------------------------------------------------

    private void Springe(double sek)
    {
        var lief = SpieltOderStartet;
        Halte();
        ZeigeZeit(Math.Clamp(sek, 0, _paar.DauerSek));
        if (lief) Spiele();
        else _ = LadeStandbildAsync();
    }

    private async Task LadeStandbildAsync()
    {
        _gewuenscht = _sek;
        // Beim Ziehen am Regler immer nur die letzte Stelle laden, nicht jede dazwischen.
        if (_laedt) return;
        _laedt = true;
        try
        {
            while (_gewuenscht is { } sek && !_ende.IsCancellationRequested)
            {
                _gewuenscht = null;
                using var strom = await Task.Run(() => _paar.SpieleAsync(sek, int.MaxValue, einzelbild: true, _ende.Token));
                var puffer = new byte[strom.Bildgroesse];
                var da = await strom.LiesBildAsync(puffer, _ende.Token);
                if (_lauf is not null) return;
                if (da) Bild.Zeige(puffer, strom.Breite, strom.Hoehe);
                Melde(da ? "" : L("There is no common picture at this point.", "An dieser Stelle gibt es kein gemeinsames Bild."));
            }
        }
        catch (OperationCanceledException) { /* Fenster geschlossen */ }
        catch (Exception e) when (e is IOException or Win32Exception) { Melde(e.Message); }
        finally { _laedt = false; }
    }

    private void Melde(string text)
    {
        Hinweistext.Text = text;
        Hinweis.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ZeigeZeit(double sek)
    {
        _sek = sek;
        Zeit.Text = Anzeige.Dauer(sek);
        _reglerFolgt = true;
        Regler.Value = sek;
        _reglerFolgt = false;
    }

    // --- Wiedergabe -----------------------------------------------------------------------

    /// <summary>ffmpeg liefert die Bilder in einen kleinen Vorrat, der Bildschirm holt sie im Takt ab.</summary>
    private sealed class Wiedergabe : IDisposable
    {
        private const int Vorrat = 4;
        private readonly CancellationTokenSource _abbruch = new();
        private readonly Channel<byte[]> _bilder = Channel.CreateUnbounded<byte[]>(), _leere = Channel.CreateUnbounded<byte[]>();
        private readonly Stopwatch _uhr = new();
        private long _nr;
        private double _ausgleich;

        public Wiedergabe(Vergleichsstrom strom, double ab, double fps)
        {
            (Strom, Ab, Fps) = (strom, ab, fps);
            for (var i = 0; i < Vorrat; i++) _leere.Writer.TryWrite(new byte[Strom.Bildgroesse]);
            _ = Task.Run(LiesAsync);
        }

        public double Ab { get; }
        public double Fps { get; }
        public Vergleichsstrom Strom { get; }
        public double Sek => Ab + Math.Max(0, _nr - 1) / Fps;
        /// <summary>null, solange noch Bilder kommen. Sonst leer oder der Fehlertext.</summary>
        public string? Ende { get; private set; }

        private async Task LiesAsync()
        {
            var ende = "";
            try
            {
                while (true)
                {
                    var b = await _leere.Reader.ReadAsync(_abbruch.Token);
                    if (!await Strom.LiesBildAsync(b, _abbruch.Token)) break;
                    _bilder.Writer.TryWrite(b);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { ende = e.Message; }
            _bilder.Writer.Complete();
            _ende = ende;
        }
        private volatile string? _ende;

        /// <summary>Gibt das nächste Bild zurück, wenn es an der Reihe ist. Danach <see cref="Zurueck"/> aufrufen.</summary>
        public byte[]? Naechstes()
        {
            if (_nr > 0 && (_uhr.Elapsed.TotalSeconds - _ausgleich) * Fps < _nr) return null;
            if (!_bilder.Reader.TryRead(out var b))
            {
                Ende = _ende;
                return null;
            }
            if (_nr == 0) _uhr.Start();
            // Kommt ein Bild zu spät, läuft der Film langsamer weiter, statt Bilder auszulassen: Verglichen wird das Bild.
            var verzug = _uhr.Elapsed.TotalSeconds - _ausgleich - _nr / Fps;
            if (verzug > 2 / Fps) _ausgleich += verzug;
            _nr++;
            return b;
        }

        public void Zurueck(byte[] b) => _leere.Writer.TryWrite(b);

        public void Dispose()
        {
            _abbruch.Cancel();
            Strom.Dispose();
        }
    }

    private async void Spiele()
    {
        Halte();
        if (_sek >= _paar.DauerSek - 0.5) ZeigeZeit(0);
        var (sek, hoehe) = (_sek, Math.Max(360, Bild.NoetigeHoehe));
        var start = _start = new object();
        Spielknopf.Tag = "\uE769";
        try
        {
            var strom = await Task.Run(() => _paar.SpieleAsync(sek, hoehe, abbruch: _ende.Token));
            // Inzwischen angehalten, gesprungen oder geschlossen?
            if (_start != start) { strom.Dispose(); return; }
            _lauf = new(strom, sek, _paar.Fps);
            _start = null;
            CompositionTarget.Rendering += Takt;
        }
        catch (OperationCanceledException) { /* Fenster geschlossen */ }
        catch (Exception e) when (e is IOException or Win32Exception)
        {
            if (_start != start) return;
            Halte();
            Melde(e.Message);
        }
    }

    /// <summary>Nicht null, solange die Wiedergabe anläuft. Bei schwankender Bildrate dauert das einen Moment.</summary>
    private object? _start;
    private bool SpieltOderStartet => _lauf is not null || _start is not null;

    private void Halte()
    {
        _start = null;
        Spielknopf.Tag = "\uE768";
        if (_lauf is null) return;
        CompositionTarget.Rendering -= Takt;
        _lauf.Dispose();
        _lauf = null;
        Spielknopf.Tag = "\uE768";
    }

    private void Takt(object? sender, EventArgs e)
    {
        if (_lauf is not { } l) return;
        if (l.Naechstes() is { } b)
        {
            Bild.Zeige(b, l.Strom.Breite, l.Strom.Hoehe);
            l.Zurueck(b);
            Melde("");
            ZeigeZeit(Math.Min(l.Sek, _paar.DauerSek));
        }
        else if (l.Ende is { } ende)
        {
            Halte();
            Melde(ende);
            if (ende.Length == 0) _ = LadeStandbildAsync();
        }
    }

    // --- Bedienung ------------------------------------------------------------------------

    private void SchalteUm()
    {
        if (!SpieltOderStartet) Spiele();
        else
        {
            Halte();
            _ = LadeStandbildAsync();
        }
    }

    private void Schritt(int bilder)
    {
        Halte();
        Springe(_sek + bilder / _paar.Fps);
    }

    private void Taste(object sender, KeyEventArgs e)
    {
        var weit = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Space: SchalteUm(); break;
            case Key.Left when weit: Springe(_sek - 10); break;
            case Key.Right when weit: Springe(_sek + 10); break;
            case Key.Left: Schritt(-1); break;
            case Key.Right: Schritt(1); break;
            case Key.Escape: Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Umschalten(object sender, RoutedEventArgs e) => SchalteUm();
    private void Zurueck10(object sender, RoutedEventArgs e) => Springe(_sek - 10);
    private void Vor10(object sender, RoutedEventArgs e) => Springe(_sek + 10);
    private void BildZurueck(object sender, RoutedEventArgs e) => Schritt(-1);
    private void BildVor(object sender, RoutedEventArgs e) => Schritt(1);
    private void StelleGewaehlt(object sender, RoutedEventArgs e) => Springe(((Stelle)((FrameworkElement)sender).DataContext).Sek);

    private void ReglerBewegt(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_reglerFolgt) Springe(e.NewValue);
    }

    private void DarstellungGewaehlt(object sender, SelectionChangedEventArgs e)
    {
        if (Bild is null) return;
        Bild.Nebeneinander = Darstellung.SelectedIndex == 1;
        if (SpieltOderStartet) Spiele();
    }

    private void ZoomGewaehlt(object sender, SelectionChangedEventArgs e)
    {
        if (Bild is null) return;
        Bild.Zoom = Zoomwerte[Math.Max(0, Zoomstufe.SelectedIndex)];
        // Die Wiedergabe liefert nur so viele Bildpunkte, wie zu sehen sind. Vergrößert braucht sie mehr.
        if (SpieltOderStartet) Spiele();
    }

    // --- Stellen und Messung --------------------------------------------------------------

    private async Task SucheStellenAsync()
    {
        try
        {
            var s = await Task.Run(() => _paar.StellenAsync(_ende.Token));
            Stellen.ItemsSource = s.Select(x => new Stelle(x.Sek, x.Grund)).ToArray();
            Stellentext.Text = s.Count > 0 ? L("Worth a look here:", "Hier lohnt der Blick:") : "";
        }
        catch (OperationCanceledException) { /* Fenster geschlossen */ }
        catch (Exception e) when (e is IOException or Win32Exception) { Stellentext.Text = ""; }
    }

    private async void Messen(object sender, RoutedEventArgs e)
    {
        Messknopf.IsEnabled = false;
        Messergebnis.ToolTip = null;
        var fortschritt = new Progress<double>(p => Messergebnis.Content = new Plakette(L($"measuring, {p:0} %", $"misst, {p:0} %"), Ton.Neutral));
        try
        {
            var punkte = await Task.Run(() => _paar.MissAsync(((IProgress<double>)fortschritt).Report, _ende.Token));
            // Progress meldet über die Nachrichtenschleife: erst nach der letzten Meldung das Ergebnis setzen.
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            if (punkte is null)
            {
                Messergebnis.Content = Anzeige.BildNichtMessbar;
                Messergebnis.ToolTip = Anzeige.BildNichtMessbarText;
                return;
            }
            var bild = Bildqualitaet.Aus(punkte);
            var plakette = Anzeige.Bild(bild);
            Messergebnis.Content = plakette with { Text = L($"{plakette.Text}, weakest point at {Anzeige.Dauer(punkte.MinBy(p => p.Vmaf)!.Sek)}", $"{plakette.Text}, schwächste Stelle bei {Anzeige.Dauer(punkte.MinBy(p => p.Vmaf)!.Sek)}") };
            Messergebnis.ToolTip = Anzeige.BildText(bild);
        }
        catch (OperationCanceledException) { /* Fenster geschlossen */ }
        catch (Exception x) when (x is IOException or Win32Exception) { Messergebnis.Content = new Plakette(L("Measurement failed", "Messung fehlgeschlagen"), Ton.Fehler); Melde(x.Message); }
        finally { Messknopf.IsEnabled = true; }
    }
}
