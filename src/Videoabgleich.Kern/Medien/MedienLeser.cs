using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Kern.Medien;

/// <summary>Merkt sich ffprobe-Ergebnisse auf diesem Rechner. Unveränderte Dateien (Größe und
/// Datum) müssen beim nächsten Abgleich nicht mehr geöffnet werden.</summary>
public sealed class InfoSpeicher(string datei)
{
    /// <summary>Erhöhen, sobald sich die Auswertung ändert.</summary>
    public const int Version = 3;
    private sealed record Posten(long Groesse, DateTime GeaendertUtc, MedienInfo Info);
    private sealed record Inhalt(int Version, Dictionary<string, Posten> Posten);

    private readonly ConcurrentDictionary<string, Posten> _posten = Lade(datei);
    private volatile bool _geaendert;

    private static ConcurrentDictionary<string, Posten> Lade(string datei)
    {
        var inhalt = JsonDatei.Lies<Inhalt>(datei);
        static bool IstMkv(string pfad) => pfad.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase);
        return new(inhalt?.Version switch
        {
            Version => inhalt.Posten,
            // Fassung 2 las die HDR-Angaben aus dem Vorschaubild, wenn eines vor dem Film stand. In MKV kommt das nicht vor.
            2 => inhalt.Posten.Where(p => IstMkv(p.Key) || p.Value.Info.Video is not ({ IstHdr: true } or { HatDolbyVision: true })),
            // Fassung 1 kannte weder Drehung noch Aufnahmeangaben. Beides steht praktisch nur in MP4 und MOV, der Rest gilt weiter.
            1 => inhalt.Posten.Where(p => IstMkv(p.Key)),
            _ => [],
        }, StringComparer.OrdinalIgnoreCase);
    }

    public MedienInfo? Suche(string pfad, long groesse, DateTime geaendertUtc) =>
        _posten.TryGetValue(pfad, out var p) && p.Groesse == groesse && p.GeaendertUtc == geaendertUtc ? p.Info : null;

    public void Merke(string pfad, long groesse, DateTime geaendertUtc, MedienInfo info)
    {
        if (!info.Lesbar) return;
        _posten[pfad] = new(groesse, geaendertUtc, info);
        _geaendert = true;
    }

    public void Speichere()
    {
        if (!_geaendert) return;
        _geaendert = false;
        JsonDatei.Schreibe(datei, new Inhalt(Version, new(_posten)));
    }
}

/// <summary>Liest Dateien mit ffprobe, nur lesend.</summary>
public sealed partial class MedienLeser(string ffprobe, InfoSpeicher? speicher = null)
{
    private static readonly TimeSpan Zeitlimit = TimeSpan.FromSeconds(180);

    /// <summary>Die Spur mit dem Film, für ffmpeg und ffprobe. Das große V lässt Vorschaubilder aus: Drohnen legen sie als
    /// eigene Bildspur in die Datei, manche noch vor dem Film. Mit "v:0" wurde dann das Vorschaubild gemessen und verglichen.</summary>
    internal const string Filmspur = "V:0";

    /// <summary>Wirft nur bei Abbruch. Nicht lesbare Dateien tragen den Grund in <see cref="MedienInfo.Fehler"/>.</summary>
    public Task<MedienInfo> LiesAsync(string pfad, CancellationToken abbruch = default) => LiesAsync(pfad, true, abbruch);

    /// <summary>Öffnet die Datei auch dann, wenn sie schon bekannt ist.</summary>
    public Task<MedienInfo> LiesNeuAsync(string pfad, CancellationToken abbruch = default) => LiesAsync(pfad, false, abbruch);

    private async Task<MedienInfo> LiesAsync(string pfad, bool bekanntesGenuegt, CancellationToken abbruch)
    {
        try
        {
            var f = new FileInfo(pfad);
            if (bekanntesGenuegt && speicher?.Suche(pfad, f.Length, f.LastWriteTimeUtc) is { } bekannt) return bekannt;
            var info = await FrageAsync(pfad, abbruch);
            speicher?.Merke(pfad, f.Length, f.LastWriteTimeUtc, info);
            return info;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new() { Fehler = e.Message };
        }
    }

    public void SpeichereZwischenstand() => speicher?.Speichere();

    private async Task<MedienInfo> FrageAsync(string pfad, CancellationToken abbruch)
    {
        using var frist = CancellationTokenSource.CreateLinkedTokenSource(abbruch);
        frist.CancelAfter(Zeitlimit);
        try
        {
            var r = await Prozess.StarteAsync(ffprobe,
                ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", pfad], frist.Token);
            if (r.Exitcode != 0 || r.Ausgabe.Trim().Length <= 2)
            {
                var zeile = r.Fehler.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                return new() { Fehler = zeile is null ? $"ffprobe Exit {r.Exitcode}" : OhneHerkunft(zeile) };
            }
            var bild = "";
            if (FfprobeAuswertung.BrauchtErstesBild(r.Ausgabe))
            {
                var b = await Prozess.StarteAsync(ffprobe,
                    ["-v", "error", "-select_streams", Filmspur, "-read_intervals", "%+#1", "-show_frames", "-print_format", "json", pfad], frist.Token);
                if (b.Exitcode == 0) bild = b.Ausgabe;
            }
            return FfprobeAuswertung.Werte(r.Ausgabe, bild);
        }
        catch (OperationCanceledException) when (!abbruch.IsCancellationRequested)
        {
            return new() { Fehler = L("Time limit exceeded while reading", "Zeitlimit beim Lesen überschritten") };
        }
    }

    /// <summary>"[matroska @ 0x55d0...]" vor einer Meldung ist nur Rauschen.</summary>
    internal static string OhneHerkunft(string zeile) => Herkunft().Replace(zeile, "");

    [GeneratedRegex(@"^\[[^\]]*@\s*(0x)?[0-9a-fA-F]+\]\s*")]
    private static partial Regex Herkunft();
}
