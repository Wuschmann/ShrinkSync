using System.Diagnostics;
using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Bildvergleich;

/// <summary>Original und konvertierte Datei, Bild für Bild nebeneinander. ffmpeg dekodiert beide in einem Lauf,
/// deshalb können sie nicht auseinanderlaufen.</summary>
public sealed class Vergleichspaar(string ffmpeg, string links, MedienInfo infoLinks, string rechts, MedienInfo infoRechts)
{
    private readonly VideoSpur _v = infoLinks.Video ?? throw new ArgumentException(L("Left side has no video track", "Links ohne Videospur"), nameof(infoLinks));

    public static async Task<Vergleichspaar> OeffneAsync(string ffmpeg, MedienLeser leser, string links, string rechts, CancellationToken abbruch = default)
    {
        var (a, b) = (await leser.LiesAsync(links, abbruch), await leser.LiesAsync(rechts, abbruch));
        foreach (var (i, pfad) in new[] { (a, links), (b, rechts) })
            if (i.Video is not { Breite: > 0, Fps: > 0 }) throw new IOException(L($"No readable picture in {Path.GetFileName(pfad)}{(i.Lesbar ? "" : ": " + i.Fehler)}", $"Kein lesbares Bild in {Path.GetFileName(pfad)}{(i.Lesbar ? "" : ": " + i.Fehler)}"));
        var paar = new Vergleichspaar(ffmpeg, links, a, rechts, b);
        await paar.OrdneZuAsync(abbruch);
        return paar;
    }

    private double _versatz, _phase;
    private readonly bool _schwankt = infoLinks.Video is { FpsNominell: > 0 } s && Math.Abs(s.Fps / s.FpsNominell - 1) > 0.01;

    /// <summary>Misst einmal, um wie viel die rechte Datei nachgeht. Eine Stelle mit Bewegung genügt, bei Standbildern wird
    /// weitergesucht. Zeigen beide nicht dasselbe, laufen sie nach ihren Zeitstempeln.</summary>
    private async Task OrdneZuAsync(CancellationToken abbruch)
    {
        Bildpaar? bestes = null;
        foreach (var anteil in new[] { 0.3, 0.5, 0.7 })
        {
            if (await Bildzuordnung.FindeAsync(ffmpeg, links, rechts, _v, infoRechts.Video!, DauerSek * anteil, abbruch) is { } p && p.Deutlichkeit > (bestes?.Deutlichkeit ?? 0)) bestes = p;
            if (bestes?.Deutlichkeit > 0.0005) break;
        }
        if (bestes is not null) (_versatz, _phase) = (bestes.Versatz, bestes.Original % (1 / Fps));
    }

    public string Links => links;
    public string Rechts => rechts;
    public MedienInfo InfoLinks => infoLinks;
    public MedienInfo InfoRechts => infoRechts;
    public double Fps => _v.Fps;
    /// <summary>Was beide Dateien abdecken.</summary>
    public double DauerSek => infoRechts.DauerSek > 0 ? Math.Min(infoLinks.DauerSek, infoRechts.DauerSek) : infoLinks.DauerSek;

    /// <summary>Anzeigegröße je Seite, höchstens <paramref name="hoechsteHoehe"/> hoch, mit quadratischen Bildpunkten.</summary>
    public (int Breite, int Hoehe) Groesse(int hoechsteHoehe)
    {
        var hoehe = Math.Min(_v.Hoehe, hoechsteHoehe);
        return ((int)Math.Round(hoehe * _v.Seitenverhaeltnis / 2) * 2, hoehe / 2 * 2);
    }

    /// <summary>Zeitpunkt mitten in einem Bild, damit beide Dateien dasselbe zeigen.</summary>
    public double Zeitpunkt(double sek) => Bildmessung.ZwischenBildern(Math.Clamp(sek, 0, Math.Max(0, DauerSek - 2 / Fps)), Fps, _phase);

    public async Task<Vergleichsstrom> SpieleAsync(double abSek, int hoechsteHoehe, bool einzelbild = false, CancellationToken abbruch = default)
    {
        var (breite, hoehe) = Groesse(hoechsteHoehe);
        var (v, n) = (_v, infoRechts.Video!);
        var start = Zeitpunkt(abSek);
        var (abRechts, raster) = (Math.Max(0, start + _versatz), Bildmessung.Bildraster(Fps));
        var (vorlaufLinks, vorlaufRechts) = (Vorlauf(links, start), Vorlauf(rechts, abRechts));
        string filterLinks = Ohne(vorlaufLinks) + raster, filterRechts = Ohne(vorlaufRechts) + raster;
        // HandBrake glättet eine schwankende Bildrate, der Versatz ist dann überall anders. Ab dem gemeinsamen Bild wird gezählt.
        if (_schwankt && await Bildzuordnung.FindeAsync(ffmpeg, links, rechts, v, n, start, abbruch) is { } paar)
        {
            var zaehle = $"settb=1/90000,setpts=N/{Bildmessung.Zahl(Fps)}/TB";
            (abRechts, vorlaufLinks, vorlaufRechts, filterLinks, filterRechts) = (paar.SprungNeu, 0, 0, zaehle, $"trim=start_frame={paar.BildNeu},{zaehle}");
        }
        string Seite(int nr, string filter, VideoSpur eine, VideoSpur andere) =>
            $"[{nr}:{MedienLeser.Filmspur}]{filter},{Bildmessung.Farbangaben(eine, andere)}{Farben(eine)}scale={breite}:{hoehe}:flags=bicubic,setsar=1,format=bgra";
        List<string> a = ["-hide_banner", "-nostdin", "-nostats", "-v", "error", "-ss", Bildmessung.Zahl(start - vorlaufLinks), "-i", links,
            "-ss", Bildmessung.Zahl(abRechts - vorlaufRechts), "-i", rechts,
            "-filter_complex", $"{Seite(0, filterLinks, v, n)}[a];{Seite(1, filterRechts, n, v)}[b];[a][b]hstack=inputs=2:shortest=1"];
        if (einzelbild) a.AddRange(["-frames:v", "1"]);
        // Sonst füllt ffmpeg bei schwankender Bildrate mit doppelten Bildern auf.
        a.AddRange(["-an", "-sn", "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "bgra", "-"]);
        return new(ffmpeg, a, breite, hoehe);
    }

    /// <summary>TS-Dateien haben kein Verzeichnis ihrer Bilder, ein Sprung landet dort zu spät. Deshalb etwas früher
    /// beginnen, aber nie ganz vorn: Dort zählt ffmpeg die Zeit anders.</summary>
    private static double Vorlauf(string datei, double start) =>
        Path.GetExtension(datei).ToLowerInvariant() is ".ts" or ".m2ts" or ".mts" ? Math.Min(start / 2, 3) : 0;
    private static string Ohne(double vorlauf) => vorlauf == 0 ? "" : $"trim=start={Bildmessung.Zahl(vorlauf)},setpts=PTS-{Bildmessung.Zahl(vorlauf)}/TB,";

    /// <summary>HDR für einen normalen Bildschirm umrechnen, auf beiden Seiten gleich. Sonst wirkt das Bild flau.</summary>
    private static string Farben(VideoSpur v) => v.Transfer is not ("smpte2084" or "arib-std-b67") ? "" :
        $"setparams=color_primaries=bt2020:color_trc={v.Transfer}:colorspace=bt2020nc,zscale=t=linear:npl=100,format=gbrpf32le," +
        "zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p,";

    public Task<IReadOnlyList<Messpunkt>?> MissAsync(Action<double> prozent, CancellationToken abbruch) =>
        Bildmessung.VmafAsync(ffmpeg, links, rechts, infoLinks, infoRechts, prozent, abbruch);

    public Task<IReadOnlyList<(double Sek, string Grund)>> StellenAsync(CancellationToken abbruch) =>
        Bildmessung.StellenAsync(ffmpeg, links, infoLinks with { DauerSek = DauerSek }, abbruch);
}

/// <summary>Laufende Wiedergabe. Jedes Bild enthält links das Original, rechts das Ergebnis, je 4 Byte BGRA.</summary>
public sealed class Vergleichsstrom : IDisposable
{
    private readonly Process _p;
    private readonly Task<string> _fehler;

    internal Vergleichsstrom(string ffmpeg, IEnumerable<string> argumente, int breite, int hoehe)
    {
        (Breite, Hoehe) = (breite, hoehe);
        _p = new() { StartInfo = new(ffmpeg, argumente) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
        _p.Start();
        _fehler = _p.StandardError.ReadToEndAsync();
    }

    /// <summary>Größe einer Seite</summary>
    public int Breite { get; }
    public int Hoehe { get; }
    public int Zeilenlaenge => 2 * Breite * 4;
    public int Bildgroesse => Zeilenlaenge * Hoehe;

    /// <returns>false am Ende des Films.</returns>
    /// <exception cref="IOException">ffmpeg konnte kein Bild liefern.</exception>
    public async Task<bool> LiesBildAsync(Memory<byte> puffer, CancellationToken abbruch)
    {
        if (await _p.StandardOutput.BaseStream.ReadAtLeastAsync(puffer[..Bildgroesse], Bildgroesse, throwOnEndOfStream: false, abbruch) == Bildgroesse) return true;
        var fehler = (await _fehler.WaitAsync(abbruch)).Trim();
        await _p.WaitForExitAsync(abbruch);
        return _p.ExitCode == 0 ? false : throw new IOException(fehler.Length > 0 ? fehler.Split('\n')[0] : $"ffmpeg Exit {_p.ExitCode}");
    }

    public void Dispose()
    {
        try
        {
            if (!_p.HasExited) _p.Kill(entireProcessTree: true);
            // Erst danach sind seine Dateien frei und lassen sich ersetzen. Dauert sonst nur Millisekunden.
            _p.WaitForExit(2000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* schon beendet */ }
        _p.Dispose();
    }
}
