using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Videoabgleich.App;

/// <summary>Zeigt beide Fassungen aus einem gemeinsamen Bild: übereinander mit verschiebbarem Trenner oder nebeneinander.
/// Zoom und Ausschnitt gelten immer für beide.</summary>
public sealed class Vergleichsbild : FrameworkElement
{
    private WriteableBitmap? _bild;
    private Size _voll;
    private double _trenner = 0.5, _zoom;
    private bool _nebeneinander, _ziehtTrenner;
    private Vector _versatz;
    private Point? _zug;

    public Vergleichsbild()
    {
        (ClipToBounds, Focusable) = (true, false);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    /// <summary>Größe einer Seite in voller Auflösung, in Bildpunkten. Danach richtet sich der Zoom, auch wenn die Wiedergabe kleiner läuft.</summary>
    public Size Vollgroesse { get => _voll; set { _voll = value; InvalidateVisual(); } }

    /// <summary>0 = passend, 1 = ein Bildpunkt des Films auf einen des Bildschirms</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            if (_zoom > 0 && value > 0) _versatz *= value / _zoom;
            else _versatz = default;
            _zoom = value;
            RenderOptions.SetBitmapScalingMode(this, value >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            InvalidateVisual();
        }
    }

    public bool Nebeneinander { get => _nebeneinander; set { _nebeneinander = value; InvalidateVisual(); } }

    /// <summary>Für die Wiedergabe: mehr Bildpunkte als hier zu sehen sind, braucht sie nicht zu liefern.</summary>
    public int NoetigeHoehe => (int)Math.Ceiling(Abbild().Height * VisualTreeHelper.GetDpi(this).DpiScaleY);

    public event Action<int>? Gezoomt;

    /// <param name="breite">Breite einer Seite</param>
    public void Zeige(byte[] puffer, int breite, int hoehe)
    {
        if (_bild is null || _bild.PixelWidth != 2 * breite || _bild.PixelHeight != hoehe)
        {
            _bild = new(2 * breite, hoehe, 96, 96, PixelFormats.Bgr32, null);
            InvalidateVisual();
        }
        _bild.WritePixels(new(0, 0, 2 * breite, hoehe), puffer, 2 * breite * 4, 0);
    }

    private Size Feld() => new(_nebeneinander ? Math.Max(1, (ActualWidth - 4) / 2) : ActualWidth, ActualHeight);

    private Size Abbild()
    {
        if (_voll.Width <= 0) return default;
        var feld = Feld();
        var dpi = VisualTreeHelper.GetDpi(this);
        var f = _zoom > 0 ? _zoom / dpi.DpiScaleX : Math.Min(feld.Width / _voll.Width, feld.Height / _voll.Height);
        return new(_voll.Width * f, _voll.Height * f);
    }

    private Rect Lage()
    {
        var (feld, b) = (Feld(), Abbild());
        var (rx, ry) = (Math.Max(0, (b.Width - feld.Width) / 2), Math.Max(0, (b.Height - feld.Height) / 2));
        _versatz = new(Math.Clamp(_versatz.X, -rx, rx), Math.Clamp(_versatz.Y, -ry, ry));
        // Auf ganze Bildpunkte legen, sonst wird 1:1 unscharf.
        var dpi = VisualTreeHelper.GetDpi(this);
        return new(Math.Round(((feld.Width - b.Width) / 2 + _versatz.X) * dpi.DpiScaleX) / dpi.DpiScaleX,
            Math.Round(((feld.Height - b.Height) / 2 + _versatz.Y) * dpi.DpiScaleY) / dpi.DpiScaleY, b.Width, b.Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Black, null, new(RenderSize));
        if (_bild is null || ActualWidth < 10 || _voll.Width <= 0) return;
        var (l, feld) = (Lage(), Feld());

        void Seite(Rect sichtbar, double x, bool rechts)
        {
            dc.PushClip(new RectangleGeometry(sichtbar));
            dc.PushClip(new RectangleGeometry(new(x, l.Y, l.Width, l.Height)));
            dc.DrawImage(_bild, new(rechts ? x - l.Width : x, l.Y, 2 * l.Width, l.Height));
            dc.Pop();
            dc.Pop();
        }

        if (_nebeneinander)
        {
            Seite(new(0, 0, feld.Width, feld.Height), l.X, false);
            Seite(new(feld.Width + 4, 0, feld.Width, feld.Height), feld.Width + 4 + l.X, true);
            return;
        }
        var t = TrennerX();
        Seite(new(0, 0, t, feld.Height), l.X, false);
        Seite(new(t, 0, Math.Max(0, feld.Width - t), feld.Height), l.X, true);
        dc.DrawRectangle(Brushes.White, null, new(t - 1, 0, 2, feld.Height));
        var mitte = new Point(t, feld.Height / 2);
        dc.DrawEllipse(Brushes.White, null, mitte, 15, 15);
        var pfeile = new FormattedText("\uE8AB", Kultur, FlowDirection.LeftToRight, new((FontFamily)FindResource("Symbolschrift"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            15, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(pfeile, new(mitte.X - pfeile.Width / 2, mitte.Y - pfeile.Height / 2));
    }

    private double TrennerX()
    {
        var l = Lage();
        var (von, bis) = (Math.Max(0, l.Left), Math.Min(ActualWidth, l.Right));
        return von + (bis - von) * _trenner;
    }

    // Passend: überall ziehen bewegt den Trenner. Vergrößert: am Trenner ziehen bewegt ihn, sonst den Ausschnitt.
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        _ziehtTrenner = !_nebeneinander && (_zoom == 0 || Math.Abs(p.X - TrennerX()) < 18);
        _zug = p;
        CaptureMouse();
        if (_ziehtTrenner) SetzeTrenner(p.X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        Cursor = !_nebeneinander && (_zoom == 0 || Math.Abs(p.X - TrennerX()) < 18) ? Cursors.SizeWE : _zoom > 0 ? Cursors.SizeAll : null;
        if (_zug is not { } von) return;
        if (_ziehtTrenner) SetzeTrenner(p.X);
        else if (_zoom > 0)
        {
            _versatz += p - von;
            _zug = p;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs e) => _zug = null;
    protected override void OnMouseWheel(MouseWheelEventArgs e) => Gezoomt?.Invoke(Math.Sign(e.Delta));
    protected override void OnRenderSizeChanged(SizeChangedInfo info) => InvalidateVisual();

    private void SetzeTrenner(double x)
    {
        var l = Lage();
        var (von, bis) = (Math.Max(0, l.Left), Math.Min(ActualWidth, l.Right));
        if (bis <= von) return;
        _trenner = Math.Clamp((x - von) / (bis - von), 0, 1);
        InvalidateVisual();
    }
}
