using System.Diagnostics;
using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Sync;

public enum Vorgangsstand { Wartet, Laeuft, Fertig, Fehler, Abgebrochen }

/// <summary>Eine Aktion in der Schlange dieses Rechners.</summary>
public sealed class Syncvorgang(Eintrag eintrag, AktionsPlan plan)
{
    public Eintrag Eintrag => eintrag;
    public AktionsPlan Plan => plan;
    public Vorgangsstand Stand { get; internal set; }
    public Arbeitsstand Arbeit { get; internal set; }
    public string Meldung { get; internal set; } = "";
    public DateTime Beendet { get; internal set; }
    internal CancellationTokenSource Abbruch { get; } = new();
}

/// <summary>Führt Sync-Aktionen nacheinander aus. Ein Fehler hält die übrigen nicht auf und bleibt sichtbar stehen.</summary>
public sealed class Syncschlange(Synchronisierer sync, Leitung leitung, Protokoll protokoll)
{
    private readonly Lock _sperre = new();
    private readonly List<Syncvorgang> _vorgaenge = [];
    private Task _lauf = Task.CompletedTask;

    /// <summary>Kommt aus einem Hintergrundthread.</summary>
    public event Action<Syncvorgang>? Beendet;

    public IReadOnlyList<Syncvorgang> Vorgaenge { get { lock (_sperre) return [.. _vorgaenge]; } }
    public bool Laeuft { get { lock (_sperre) return !_lauf.IsCompleted; } }

    /// <summary>Was schon ansteht, wird nicht doppelt aufgenommen.</summary>
    /// <returns>Anzahl der neuen Vorgänge</returns>
    public int StelleEin(IEnumerable<(Eintrag, AktionsPlan)> auswahl)
    {
        lock (_sperre)
        {
            var offen = _vorgaenge.Where(v => v.Stand is Vorgangsstand.Wartet or Vorgangsstand.Laeuft).Select(v => v.Eintrag.Kennung).ToHashSet();
            var neu = auswahl.Where(a => offen.Add(a.Item1.Kennung)).Select(a => new Syncvorgang(a.Item1, a.Item2)).ToList();
            _vorgaenge.AddRange(neu);
            if (neu.Count > 0 && _lauf.IsCompleted) _lauf = Task.Run(ArbeiteAbAsync);
            return neu.Count;
        }
    }

    public void BrichAb(Syncvorgang v)
    {
        lock (_sperre)
            if (v.Stand == Vorgangsstand.Wartet) v.Stand = Vorgangsstand.Abgebrochen;
        v.Abbruch.Cancel();
    }

    public async Task BrichAllesAbAsync()
    {
        foreach (var v in Vorgaenge.Where(v => v.Stand is Vorgangsstand.Wartet or Vorgangsstand.Laeuft)) BrichAb(v);
        await WarteAsync();
    }

    public Task WarteAsync() { lock (_sperre) return _lauf; }

    public void RaeumeAuf()
    {
        lock (_sperre) _vorgaenge.RemoveAll(v => v.Stand is Vorgangsstand.Fertig or Vorgangsstand.Fehler or Vorgangsstand.Abgebrochen);
    }

    private async Task ArbeiteAbAsync()
    {
        while (true)
        {
            Syncvorgang? v;
            lock (_sperre)
            {
                if ((v = _vorgaenge.FirstOrDefault(x => x.Stand == Vorgangsstand.Wartet)) is null)
                {
                    // Noch unter der Sperre, sonst ginge ein gerade eingestellter Vorgang verloren.
                    _lauf = Task.CompletedTask;
                    return;
                }
                v.Stand = Vorgangsstand.Laeuft;
            }
            var uhr = Stopwatch.StartNew();
            var ende = Vorgangsstand.Fertig;
            try
            {
                v.Arbeit = new(L("waiting for the connection", "wartet auf die Leitung"), 0);
                using var _ = await leitung.NimmAsync(false, v.Abbruch.Token);
                uhr.Restart();
                v.Arbeit = new("beginnt", 0);
                await sync.FuehreAusAsync(v.Eintrag, v.Plan, s => v.Arbeit = s, v.Abbruch.Token);
            }
            catch (OperationCanceledException) { ende = Vorgangsstand.Abgebrochen; }
            catch (Exception e) { (ende, v.Meldung) = (Vorgangsstand.Fehler, e.Message); }

            var bytes = v.Eintrag.Leitdatei.Groesse;
            protokoll.Schreibe(Protokoll.Wort(ende), Protokoll.Wort(v.Plan.Aktion), v.Eintrag.Leitdatei.RelativerPfad, bytes, uhr.Elapsed, v.Meldung);
            v.Beendet = DateTime.UtcNow;
            lock (_sperre) v.Stand = ende;
            Beendet?.Invoke(v);
        }
    }
}
