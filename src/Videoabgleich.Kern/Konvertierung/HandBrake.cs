using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Sync;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Kern.Konvertierung;

public enum Laufausgang { Gelungen, ZuGross, Gescheitert }
public sealed record Laufergebnis(Laufausgang Ausgang, long Groesse, TimeSpan Dauer, string Fehler)
{
    /// <summary>Der Größenwächter hat HandBrake vor dem Ende beendet.</summary>
    public bool Vorzeitig { get; init; }
}

/// <summary>Startet HandBrakeCLI und meldet den Fortschritt.</summary>
public sealed partial class HandBrake(string exe, string version, string hilfetext)
{
    public string Version { get; } = version;
    public EncoderFund? Suche(EncoderVorgabe v) => v.Suche(hilfetext);

    public static async Task<HandBrake> OeffneAsync(string exe)
    {
        var version = await Prozess.StarteAsync(exe, ["--version"]);
        var hilfe = await Prozess.StarteAsync(exe, ["--help"]);
        var zeile = (version.Ausgabe + "\n" + version.Fehler).Split('\n').FirstOrDefault(z => Versionszeile().IsMatch(z))?.Trim() ?? "unbekannt";
        return new(exe, zeile, hilfe.Ausgabe + "\n" + hilfe.Fehler);
    }

    /// <param name="protokoll">Erhält Aufruf und Meldungen von HandBrake, ohne die Fortschrittszeilen.</param>
    /// <param name="mindestersparnisProzent">Darüber wird das Ergebnis verworfen, siehe <see cref="Ergebnisregeln.Groessengrenze(long, double)"/>.</param>
    public async Task<Laufergebnis> KonvertiereAsync(string eingabe, string ausgabe, EncoderWahl wahl, Videodatei quelle,
        GemeinsameEinstellungen regeln, double mindestersparnisProzent, Action<string> protokoll, Action<Arbeitsstand> stand, CancellationToken abbruch)
    {
        var grenze = Ergebnisregeln.Groessengrenze(quelle.Groesse, mindestersparnisProzent);
        var uhr = Stopwatch.StartNew();
        using var log = new StringWriter();
        try
        {
            var (code, zuGross) = await LaufAsync(true);
            if (!zuGross && Ergebnisregeln.OhneZusatzWiederholen(code, Groesse(), wahl, uhr.Elapsed))
            {
                log.WriteLine($"\nFirst attempt failed (exit {code}). Retrying without extra options.");
                (code, zuGross) = await LaufAsync(false);
            }
            var groesse = Groesse();
            if (zuGross || (Ergebnisregeln.Gelungen(code, groesse) && Ergebnisregeln.ZuWenigErsparnis(quelle.Groesse, groesse, mindestersparnisProzent)))
                return new(Laufausgang.ZuGross, groesse, uhr.Elapsed, "") { Vorzeitig = zuGross };
            if (Ergebnisregeln.Gelungen(code, groesse)) return new(Laufausgang.Gelungen, groesse, uhr.Elapsed, "");
            var letzte = log.ToString().Split('\n').Select(z => z.Trim()).LastOrDefault(z => z.Contains("error", StringComparison.OrdinalIgnoreCase));
            return new(Laufausgang.Gescheitert, groesse, uhr.Elapsed, L($"HandBrake exit {code}{(letzte is null ? "" : ": " + letzte)}", $"HandBrake Exit {code}{(letzte is null ? "" : ": " + letzte)}"));
        }
        finally
        {
            log.WriteLine($"\nDauer: {uhr.Elapsed:hh\\:mm\\:ss}, Ergebnis: {Groesse():N0} Byte");
            protokoll(log.ToString());
        }

        long Groesse() => new FileInfo(ausgabe) is { Exists: true } f ? f.Length : 0;

        async Task<(int Code, bool ZuGross)> LaufAsync(bool mitZusatz)
        {
            var argumente = HandBrakeAufruf.Argumente(eingabe, ausgabe, wahl, quelle.Info!, regeln, mitZusatz);
            log.WriteLine($"{quelle.RelativerPfad}\n{exe} {string.Join(' ', argumente.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}\n");
            using var zuGross = new CancellationTokenSource();
            using var ende = CancellationTokenSource.CreateLinkedTokenSource(abbruch, zuGross.Token);
            var geprueft = uhr.Elapsed;
            try
            {
                var r = await Prozess.StarteAsync(exe, argumente, ende.Token, z =>
                {
                    if (Fortschritt(z) is not { } s) return;
                    stand(s);
                    // Ist das Ergebnis schon vor dem Ende zu groß, spart der Rest des Laufs nichts mehr.
                    if (grenze <= 0 || uhr.Elapsed - geprueft < TimeSpan.FromSeconds(5)) return;
                    geprueft = uhr.Elapsed;
                    if (Groesse() > grenze) zuGross.Cancel();
                });
                log.WriteLine(r.Fehler);
                return (r.Exitcode, false);
            }
            catch (OperationCanceledException) when (!abbruch.IsCancellationRequested)
            {
                log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Cancelled: already above the limit of {grenze:N0} bytes."));
                return (-1, true);
            }
        }
    }

    /// <summary>"Encoding: task 1 of 1, 45.67 % (120.34 fps, avg 110.00 fps, ETA 00h12m34s)"</summary>
    public static Arbeitsstand? Fortschritt(string zeile) => Prozent().Match(zeile) is not { Success: true } p ? null
        : new(L("encoding", "encodiert"), double.Parse(p.Groups[1].Value, CultureInfo.InvariantCulture),
            Bilder().Match(zeile) is { Success: true } b ? $"{double.Parse(b.Groups[1].Value, CultureInfo.InvariantCulture):0} fps" : "",
            Rest().Match(zeile) is { Success: true } r ? $"{int.Parse(r.Groups[1].Value)}:{r.Groups[2].Value}:{r.Groups[3].Value}" : "");

    [GeneratedRegex(@"HandBrake \d")] private static partial Regex Versionszeile();
    [GeneratedRegex(@"Encoding:.*?([\d.]+)\s*%")] private static partial Regex Prozent();
    [GeneratedRegex(@"avg\s+([\d.]+)\s*fps")] private static partial Regex Bilder();
    [GeneratedRegex(@"ETA\s+(\d+)h(\d+)m(\d+)s")] private static partial Regex Rest();
}
