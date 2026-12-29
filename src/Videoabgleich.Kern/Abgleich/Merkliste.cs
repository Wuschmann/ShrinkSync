using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Abgleich;

/// <summary>Vom Benutzer bestätigtes Paar, Pfade relativ zur jeweiligen Bibliothek.</summary>
public sealed record Paarung(string D1, string D2);

/// <summary>Entscheidungen, die den nächsten Abgleich überdauern. Liegt auf diesem Rechner.</summary>
public sealed class Merkliste
{
    private sealed record Inhalt(Dictionary<string, Entscheidung> Entscheidungen, List<Paarung> Paarungen);

    private readonly Lock _sperre = new();
    private readonly string _datei;
    private readonly Inhalt _inhalt;

    public Merkliste(string datei)
    {
        _datei = datei;
        _inhalt = JsonDatei.Lies<Inhalt>(datei) is { Entscheidungen: not null, Paarungen: not null } i ? i : new([], []);
    }

    public Entscheidung Suche(string kennung) { lock (_sperre) return _inhalt.Entscheidungen.GetValueOrDefault(kennung); }
    public Paarung[] Paarungen { get { lock (_sperre) return [.. _inhalt.Paarungen]; } }

    public void Merke(IEnumerable<Eintrag> eintraege)
    {
        lock (_sperre)
        {
            foreach (var e in eintraege)
                if (e.Entscheidung == Entscheidung.Offen) _inhalt.Entscheidungen.Remove(e.Kennung);
                else _inhalt.Entscheidungen[e.Kennung] = e.Entscheidung;
            JsonDatei.Schreibe(_datei, _inhalt);
        }
    }

    public void Paare(Videodatei d1, Videodatei d2)
    {
        lock (_sperre)
        {
            Loese(d1.RelativerPfad, d2.RelativerPfad);
            _inhalt.Paarungen.Add(new(d1.RelativerPfad, d2.RelativerPfad));
            JsonDatei.Schreibe(_datei, _inhalt);
        }
    }

    public void Trenne(Eintrag e)
    {
        lock (_sperre)
        {
            Loese(e.D1?.RelativerPfad, e.D2?.RelativerPfad);
            JsonDatei.Schreibe(_datei, _inhalt);
        }
    }

    private void Loese(string? d1, string? d2) => _inhalt.Paarungen.RemoveAll(p =>
        p.D1.Equals(d1, StringComparison.OrdinalIgnoreCase) || p.D2.Equals(d2, StringComparison.OrdinalIgnoreCase));
}
