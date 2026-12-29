using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Tests;

/// <summary>Baut eigene kleine Bibliotheken im Ordner für temporäre Dateien. Nie auf echte Bibliotheken richten.</summary>
public sealed class Testbibliothek : IDisposable
{
    public static readonly string Projekt = Projektordner();
    public static readonly string FFmpeg = Werkzeug.FFmpeg.Suche() ?? "";
    public string Ordner { get; } = Directory.CreateTempSubdirectory("videoabgleich_test_").FullName;
    public AppEinstellungen Einstellungen { get; }
    public Pfade Pfade { get; }
    public MedienLeser Leser { get; } = new(Werkzeug.FFprobe.Suche() ?? "");
    public CvSchreiber? Schreiber { get; } = CvSchreiber.Suche();

    /// <summary>Zwischenablage der Protokolle auf "diesem Rechner".</summary>
    public string LokaleProtokolle => Path.Combine(Ordner, "Protokoll");
    public Protokoll Protokoll(string rechner = "TEST") => new(Pfade, LokaleProtokolle, rechner);

    /// <param name="nurD1">Nur eine Bibliothek. Der Ordner D2 entsteht trotzdem, damit auffiele, wenn etwas hineingerät.</param>
    public Testbibliothek(AppEinstellungen? einstellungen = null, bool nurD1 = false)
    {
        Einstellungen = einstellungen ?? new();
        var r = Einstellungen.DieserRechner;
        (r.PfadD1, r.PfadD2, r.Zwischenspeicher) = (Path.Combine(Ordner, "D1"), nurD1 ? "" : Path.Combine(Ordner, "D2"), Path.Combine(Ordner, "Zwischenspeicher"));
        Pfade = new(Einstellungen);
        Directory.CreateDirectory(Pfade.D1);
        Directory.CreateDirectory(Path.Combine(Ordner, "D2"));
    }

    /// <summary>Echte kleine Videodatei. Verschiedene Nummern ergeben verschiedene Größen.</summary>
    public async Task<string> VideoAsync(Seite seite, string pfad, int nr = 1, double sek = 4, string groesse = "320x240", params string[] extra)
    {
        var ziel = Path.Combine(Pfade.Wurzel(seite), pfad);
        Directory.CreateDirectory(Path.GetDirectoryName(ziel)!);
        // "deu" mit Absicht: HandBrake macht daraus "ger", das darf kein Befund sein.
        var r = await Prozess.StarteAsync(FFmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=s={groesse}:r=24,hue=h={nr * 37},noise=alls=8:allf=t:all_seed={nr}",
            "-f", "lavfi", "-i", $"sine=f={200 + nr * 10}:r=48000,aformat=channel_layouts=stereo", "-t", sek.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "14", "-pix_fmt", "yuv420p", "-c:a", "ac3", "-metadata:s:a:0", "language=deu", "-metadata:s:a:0", "title=Deutsch", .. extra, ziel]);
        Assert.True(r.Exitcode == 0, r.Fehler);
        return ziel;
    }

    /// <summary>Wie ein Ergebnis des Konverters, mit CV-Tags.</summary>
    public async Task<string> KonvertierteAsync(string von, Seite seite, string pfad, int crf = 28, bool tags = true, params string[] extra)
    {
        var ziel = Path.Combine(Pfade.Wurzel(seite), pfad);
        Directory.CreateDirectory(Path.GetDirectoryName(ziel)!);
        string[] cv = !tags ? [] : ["-metadata", "CV_VERSION=1", "-metadata", $"CV_QUELLE={Path.GetFileName(von)}", "-metadata", $"CV_QUELLE_GROESSE={new FileInfo(von).Length}", "-metadata", "CV_ENCODER=x265_10bit"];
        var r = await Prozess.StarteAsync(FFmpeg, ["-v", "error", "-y", "-i", von, "-map", "0", "-c", "copy", "-c:v", "libx265", "-preset", "ultrafast", "-crf", $"{crf}",
            "-x265-params", "log-level=error", "-pix_fmt", "yuv420p10le", .. cv, .. extra, ziel]);
        Assert.True(r.Exitcode == 0, r.Fehler);
        return ziel;
    }

    public void Kopiere(string von, Seite seite, string pfad)
    {
        var ziel = Path.Combine(Pfade.Wurzel(seite), pfad);
        Directory.CreateDirectory(Path.GetDirectoryName(ziel)!);
        File.Copy(von, ziel);
    }

    public Bestand Lies() => Bestand.Lies(Pfade, Einstellungen.Gemeinsam);
    public async Task<IReadOnlyList<Eintrag>> GleicheAbAsync(Bestand b, Merkliste? m = null, Verwurfliste? verworfen = null) =>
        (await new Abgleicher(Einstellungen, Leser, m).WerteAusAsync(b, verworfen)).Eintraege;
    public Synchronisierer Sync(Bestand b) => new(Einstellungen, b, Leser, Schreiber, "TEST");
    public AktionsPlan Plan(Eintrag e) => Aktionsregeln.Bestimme(e, Einstellungen.Gemeinsam);

    /// <summary>Genau diese Dateien liegen da, die Reihenfolge ist egal.</summary>
    public void Enthaelt(string[] soll) => Assert.Equal(soll.Order(StringComparer.Ordinal), Dateien());

    /// <summary>Alle Dateien als "D1\Ordner\Name", ohne die Ablage des Konverters und die Protokolle.</summary>
    public string[] Dateien() => [.. Directory.EnumerateFiles(Ordner, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(Ordner, p))
        .Where(p => p.StartsWith('D') && !p.Contains(@"ShrinkSync\Jobs") && !p.Contains(@"ShrinkSync\Logs") && !p.EndsWith("sicherungen.jsonl")).Order(StringComparer.Ordinal)];

    /// <summary>Prüfsumme des Inhalts, um Kopien wiederzuerkennen.</summary>
    public static string Summe(string datei)
    {
        using var f = File.OpenRead(datei);
        return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(f));
    }

    public void Dispose() => Directory.Delete(Ordner, recursive: true);

    private static string Projektordner()
    {
        var o = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(o, "Videoabgleich.slnx"))) o = Path.GetDirectoryName(o)!;
        return o;
    }
}
