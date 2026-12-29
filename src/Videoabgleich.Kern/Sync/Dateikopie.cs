using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Videoabgleich.Kern.Sync;

/// <summary>Stand einer laufenden Arbeit, für Anzeige und Statusmeldung an die anderen Rechner.</summary>
public readonly record struct Arbeitsstand(string Phase, double Prozent, string Tempo = "", string Rest = "");

/// <summary>Ein Vorgang wurde nicht ausgeführt. Die Meldung ist für den Benutzer bestimmt.</summary>
public sealed class SyncFehler(string meldung, Exception? grund = null) : Exception(meldung, grund);

/// <summary>Löst sich von selbst, sobald der Benutzer Platz schafft. Als IOException wird deshalb gewartet statt aufgegeben.</summary>
public sealed class PlatzFehler(string meldung) : IOException(meldung);

public static partial class Dateikopie
{
    private const int Puffer = 8 * 1024 * 1024;
    /// <summary>Bleibt auf einem Ziel mindestens frei.</summary>
    private const long Reserve = 200L * 1024 * 1024;

    /// <summary>Kopiert nach <paramref name="ziel"/>, prüft die Größe und übernimmt das Änderungsdatum. Bricht der
    /// Vorgang ab, bleibt keine halbe Datei zurück. Umbenannt wird hier nicht.</summary>
    public static async Task KopiereAsync(string quelle, string ziel, Action<Arbeitsstand>? stand = null, string? phase = null,
        CancellationToken abbruch = default)
    {
        phase ??= L("copying", "kopiert");
        var fertig = false;
        try
        {
            long gesamt, kopiert = 0;
            await using (var ein = new FileStream(quelle, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                gesamt = ein.Length;
                PruefePlatz(ziel, gesamt);
                await using var aus = new FileStream(ziel, FileMode.Create, FileAccess.Write, FileShare.None, 0, FileOptions.Asynchronous);
                var uhr = Stopwatch.StartNew();
                var gemeldet = TimeSpan.Zero;
                // Zwei Puffer: Während der eine geschrieben wird, füllt sich schon der nächste.
                byte[] lesen = new byte[Puffer], schreiben = new byte[Puffer];
                stand?.Invoke(new(phase, 0));
                var n = await ein.ReadAsync(lesen, abbruch);
                while (n > 0)
                {
                    (lesen, schreiben) = (schreiben, lesen);
                    var naechster = ein.ReadAsync(lesen, abbruch).AsTask();
                    try { await aus.WriteAsync(schreiben.AsMemory(0, n), abbruch); }
                    catch { await Task.WhenAny(naechster); throw; }
                    kopiert += n;
                    n = await naechster;
                    if (uhr.Elapsed - gemeldet < TimeSpan.FromMilliseconds(400)) continue;
                    gemeldet = uhr.Elapsed;
                    var jeSek = kopiert / uhr.Elapsed.TotalSeconds;
                    stand?.Invoke(new(phase, gesamt > 0 ? 100.0 * kopiert / gesamt : 0, $"{jeSek / (1 << 20):N0} MB/s",
                        jeSek > 0 ? TimeSpan.FromSeconds((gesamt - kopiert) / jeSek).ToString(@"h\:mm\:ss") : ""));
                }
            }
            if (kopiert != gesamt || new FileInfo(ziel).Length != gesamt) throw new SyncFehler(L($"Copied incompletely: {kopiert} of {gesamt} bytes.", $"Unvollständig kopiert: {kopiert} von {gesamt} Byte."));
            File.SetLastWriteTimeUtc(ziel, File.GetLastWriteTimeUtc(quelle));
            fertig = true;
        }
        finally
        {
            if (!fertig) LoescheEigene(ziel);
        }
    }

    public static void PruefePlatz(string ziel, long bedarf)
    {
        if (Frei(Path.GetDirectoryName(ziel)!) is { } frei && frei < bedarf + Reserve)
            throw new PlatzFehler(L($"Not enough space on {Path.GetPathRoot(ziel)}: {Abgleich.Paarvergleich.Groesse(frei)} free, {Abgleich.Paarvergleich.Groesse(bedarf)} needed.",
                $"Zu wenig Platz auf {Path.GetPathRoot(ziel)}: {Abgleich.Paarvergleich.Groesse(frei)} frei, gebraucht werden {Abgleich.Paarvergleich.Groesse(bedarf)}."));
    }

    /// <summary>Freie Bytes, auch auf Netzfreigaben. null = nicht zu ermitteln.</summary>
    public static long? Frei(string ordner) => GetDiskFreeSpaceEx(ordner.TrimEnd('\\') + '\\', out var frei, out _, out _) ? (long)frei : null;

    /// <summary>Nur für unfertige Dateien, die die App selbst angelegt hat.</summary>
    internal static void LoescheEigene(string pfad)
    {
        // Gleich nach einem Abbruch hält der Virenscanner die Datei manchmal noch fest.
        for (var versuch = 1; versuch <= 10; versuch++)
            try { File.Delete(pfad); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceEx(string ordner, out ulong frei, out ulong gesamt, out ulong freiGesamt);
}
