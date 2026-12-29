using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Videoabgleich.Kern.Werkzeuge;

public sealed record Werkzeug(string Exe, string WingetPaket, params string[] Orte)
{
    public static readonly Werkzeug HandBrake = new("HandBrakeCLI.exe", "HandBrake.HandBrake.CLI",
        @"%ProgramFiles%\HandBrake\HandBrakeCLI.exe", @"%ProgramFiles(x86)%\HandBrake\HandBrakeCLI.exe",
        @"%LOCALAPPDATA%\Programs\HandBrake\HandBrakeCLI.exe");
    public static readonly Werkzeug FFprobe = new("ffprobe.exe", "Gyan.FFmpeg", @"%ProgramFiles%\ffmpeg\bin\ffprobe.exe");
    /// <summary>Liegt beim Paket von Gyan im selben Ordner wie ffprobe.</summary>
    public static readonly Werkzeug FFmpeg = new("ffmpeg.exe", "Gyan.FFmpeg", @"%ProgramFiles%\ffmpeg\bin\ffmpeg.exe");
    public static readonly Werkzeug MkvPropEdit = new("mkvpropedit.exe", "MoritzBunkus.MKVToolNix",
        @"%ProgramFiles%\MKVToolNix\mkvpropedit.exe");
    /// <summary>Gehört zu Windows, fehlt aber auf manchen Rechnern.</summary>
    public static readonly Werkzeug Winget = new("winget.exe", "", @"%LOCALAPPDATA%\Microsoft\WindowsApps\winget.exe");

    /// <summary>Sucht in PATH, an üblichen Orten, zuletzt in der Ablage von winget.</summary>
    public string? Suche()
    {
        foreach (var ordner in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Path.Combine(ordner.Trim('"'), Exe) is var p && File.Exists(p)) return p;
        foreach (var ort in Orte)
            if (Environment.ExpandEnvironmentVariables(ort) is var p && File.Exists(p)) return p;

        if (WingetPaket.Length == 0) return null;
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet");
        if (Path.Combine(winget, "Links", Exe) is var link && File.Exists(link)) return link;
        var pakete = Path.Combine(winget, "Packages");
        return !Directory.Exists(pakete) ? null : Directory.EnumerateDirectories(pakete, WingetPaket + "*")
            .SelectMany(d => Directory.EnumerateFiles(d, Exe, SearchOption.AllDirectories)).FirstOrDefault();
    }
}

/// <summary>Was sich als Ganzes installieren lässt.</summary>
public sealed partial record Werkzeugpaket(string Name, string Zweck, string WingetId, string Download, string Projektseite)
{
    public static readonly Werkzeugpaket FFmpeg = new("FFmpeg", L("Read, check, compare", "Lesen, prüfen, vergleichen"), Werkzeug.FFmpeg.WingetPaket, "https://www.gyan.dev/ffmpeg/builds/", "https://ffmpeg.org");
    public static readonly Werkzeugpaket HandBrake = new("HandBrake", L("Convert", "Konvertieren"), Werkzeug.HandBrake.WingetPaket, "https://handbrake.fr/downloads2.php", "https://handbrake.fr");
    public static readonly Werkzeugpaket MkvToolNix = new("MKVToolNix", L("Write the marking into the file", "Markierung in die Datei schreiben"), Werkzeug.MkvPropEdit.WingetPaket, "https://mkvtoolnix.download/downloads.html", "https://mkvtoolnix.download");

    /// <returns>zum Beispiel "1.11.2", leer = nicht zu erkennen</returns>
    public async Task<string> VersionAsync(string exe)
    {
        // FFmpeg kennt nur einen Bindestrich, die anderen nur zwei.
        var e = await Prozess.StarteAsync(exe, [this == FFmpeg ? "-version" : "--version"]);
        return Versionsangabe().Match(e.Ausgabe + "\n" + e.Fehler).Groups[1].Value;
    }

    [GeneratedRegex(@"^(?:ffmpeg version|HandBrake|mkvpropedit) v?(\S+?)(?:-(?:full|essentials)_build\S*)?(?:\s|$)", RegexOptions.Multiline)]
    private static partial Regex Versionsangabe();

    /// <summary>Installiert über winget. Nur nach Rückfrage aufrufen. Ob es geklappt hat, zeigt erst eine neue Suche:
    /// winget meldet zum Beispiel auch dann einen Fehler, wenn das Paket schon da ist.</summary>
    public Task<ProzessErgebnis> InstalliereAsync(string winget) =>
        // Ohne --source fragte winget auch den Microsoft Store.
        Prozess.StarteAsync(winget, ["install", "--id", WingetId, "--exact", "--source", "winget", "--accept-package-agreements", "--accept-source-agreements"]);
}

/// <summary>Alle Werkzeuge dieses Rechners. null = nicht gefunden.</summary>
public sealed record Werkzeugkasten(string? HandBrake, string? FFprobe, string? FFmpeg, string? MkvPropEdit)
{
    public IReadOnlyList<(Werkzeugpaket Paket, string? Fundort)> Pakete =>
        [(Werkzeugpaket.FFmpeg, FFprobe is null ? null : FFmpeg), (Werkzeugpaket.HandBrake, HandBrake), (Werkzeugpaket.MkvToolNix, MkvPropEdit)];

    public static Werkzeugkasten Suche() =>
        new(Werkzeug.HandBrake.Suche(), Werkzeug.FFprobe.Suche(), Werkzeug.FFmpeg.Suche(), Werkzeug.MkvPropEdit.Suche());
}

public sealed record ProzessErgebnis(int Exitcode, string Ausgabe, string Fehler);

public static class Prozess
{
    /// <summary>Startet ein Programm ohne Fenster und wartet. Bei Abbruch wird es samt Kindprozessen beendet.</summary>
    /// <param name="zeile">Erhält die Standardausgabe zeilenweise, sobald sie ankommt. Sie fehlt dann im Ergebnis.
    /// Auch ein Wagenrücklauf beendet eine Zeile, so schreibt HandBrake seinen Fortschritt.</param>
    public static async Task<ProzessErgebnis> StarteAsync(string exe, IEnumerable<string> argumente, CancellationToken abbruch = default,
        Action<string>? zeile = null)
    {
        using var p = new Process
        {
            StartInfo = new(exe, argumente)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                // Ausdrücklich UTF-8, sonst gehen Umlaute in Tonspurnamen verloren.
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            },
        };
        p.Start();
        var ausgabe = zeile is null ? p.StandardOutput.ReadToEndAsync(CancellationToken.None) : ZeilenweiseAsync();
        var fehler = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await p.WaitForExitAsync(abbruch);
        }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            // Erst danach sind seine Dateien frei.
            await p.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        return new(p.ExitCode, await ausgabe, await fehler);

        async Task<string> ZeilenweiseAsync()
        {
            while (await p.StandardOutput.ReadLineAsync(CancellationToken.None) is { } z) zeile(z);
            return "";
        }
    }
}
