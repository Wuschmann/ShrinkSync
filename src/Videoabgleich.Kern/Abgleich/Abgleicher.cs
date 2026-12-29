using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Abgleich;

/// <param name="Gesamt">0 = noch unbekannt</param>
public readonly record struct Fortschritt(string Text, int Fertig, int Gesamt);

/// <summary>Ordnet die Dateien beider Seiten einander zu und vergleicht sie. Nur lesend.</summary>
public sealed class Abgleicher(AppEinstellungen einstellungen, MedienLeser leser, Merkliste? merkliste = null)
{
    private readonly GemeinsameEinstellungen _regeln = einstellungen.Gemeinsam;
    private readonly Pfade _pfade = new(einstellungen);

    private sealed class Posten(Videodatei datei)
    {
        public Videodatei Datei = datei;
        public bool Vergeben;
        public readonly string Norm = Bestand.Vergleichsname(datei.Name);
        public string PfadNorm => Datei.Ordner.ToLowerInvariant() + '|' + Norm;
    }
    private sealed record Paar(Posten D1, Posten D2, Zuordnungsweg Weg);
    private sealed record Gruppe(List<Posten> D1, List<Posten> D2);

    /// <param name="verworfen">Vermerke unter Jobs\verworfen für die aktive Stufe. Der Prüfvermerk in der Datei gilt auch ohne.</param>
    public async Task<AbgleichErgebnis> WerteAusAsync(Bestand bestand, Verwurfliste? verworfen = null,
        IProgress<Fortschritt>? fortschritt = null, CancellationToken abbruch = default)
    {
        var (l1, l2, le) = bestand.Abbild();
        Posten[] d1 = [.. l1.Select(d => new Posten(d))], d2 = [.. l2.Select(d => new Posten(d))], ergebnisse = [.. le.Select(d => new Posten(d))];
        var (gesamt, fertig) = (d1.Length + ergebnisse.Length, 0);
        try
        {
            // Erst D1 ganz: Nur D1 verrät, was von D2 überhaupt gelesen werden muss. Gleiche Kopien
            // kosten so nur den Größenvergleich.
            await LiesAsync([.. d1, .. ergebnisse]);
            var (paare, gruppen) = Ordne(d1, d2);
            // Auch einseitige und mehrdeutige Dateien auf D2 lesen. Sonst bliebe
            // verborgen, ob dort schon eine konvertierte Datei liegt.
            Posten[] lesen = [.. paare.Where(p => p.D1.Datei.Vergleichsgroesse != p.D2.Datei.Groesse).Select(p => p.D2), .. d2.Where(p => !p.Vergeben)];
            gesamt += lesen.Length;
            await LiesAsync(lesen);
            UeberTag(gruppen, paare, g => g.D2, g => g.D1, (z, q) => new(q, z, Zuordnungsweg.Tag));
            return Baue(bestand, d1, d2, ergebnisse, paare, gruppen, verworfen);
        }
        finally
        {
            leser.SpeichereZwischenstand();
        }

        Task LiesAsync(Posten[] posten) => Parallel.ForEachAsync(posten,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, einstellungen.DieserRechner.FfprobeParallel), CancellationToken = abbruch },
            async (p, ct) =>
            {
                if (p.Datei.Info is null)
                {
                    p.Datei = p.Datei with { Info = await leser.LiesAsync(_pfade.Voll(p.Datei), ct) };
                    bestand.MerkeInfo(p.Datei);
                }
                fortschritt?.Report(new(L($"Reading {_pfade.Kurz(p.Datei.Seite, p.Datei.Name)}", $"Liest {_pfade.Kurz(p.Datei.Seite, p.Datei.Name)}"), Interlocked.Increment(ref fertig), gesamt));
            });
    }

    // --- Zuordnung ------------------------------------------------------------

    private (List<Paar>, List<Gruppe>) Ordne(Posten[] d1, Posten[] d2)
    {
        var paare = new List<Paar>();
        var gruppen = new List<Gruppe>();

        // Was der Benutzer bestätigt hat, geht vor.
        if (merkliste?.Paarungen is { Length: > 0 } paarungen)
        {
            var (n1, n2) = (NachPfad(d1), NachPfad(d2));
            foreach (var p in paarungen)
                if (n1.TryGetValue(p.D1, out var a) && n2.TryGetValue(p.D2, out var b) && !a.Vergeben && !b.Vergeben)
                    Verbinde(a, b, Zuordnungsweg.Benutzer);
        }
        foreach (var (feld, weg) in new (Func<Posten, string>, Zuordnungsweg)[] { (p => p.PfadNorm, Zuordnungsweg.Pfad), (p => p.Norm, Zuordnungsweg.Name) })
        {
            var rechts = d2.Where(p => !p.Vergeben).GroupBy(feld).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var g in d1.Where(p => !p.Vergeben).GroupBy(feld).ToList())
            {
                if (!rechts.TryGetValue(g.Key, out var b)) continue;
                var a = g.ToList();
                if (a.Count == 1 && b.Count == 1) Verbinde(a[0], b[0], weg);
                // Beim Pfad noch nicht aufgeben: Die zweite Stufe sieht denselben Namen ohnehin
                // wieder, mit allen Kandidaten.
                else if (weg == Zuordnungsweg.Name) gruppen.Add(new(a, b));
            }
        }
        UeberTag(gruppen, paare, g => g.D1, g => g.D2, (z, q) => new(z, q, Zuordnungsweg.Tag));
        return (paare, gruppen);

        void Verbinde(Posten a, Posten b, Zuordnungsweg weg)
        {
            a.Vergeben = b.Vergeben = true;
            paare.Add(new(a, b, weg));
        }
        static Dictionary<string, Posten> NachPfad(Posten[] l) => l.ToDictionary(p => p.Datei.RelativerPfad, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Mehrdeutige Namen über CV_QUELLE und CV_QUELLE_GROESSE auflösen.</summary>
    private static void UeberTag(List<Gruppe> gruppen, List<Paar> paare, Func<Gruppe, List<Posten>> konvertierte,
        Func<Gruppe, List<Posten>> originale, Func<Posten, Posten, Paar> paar)
    {
        foreach (var g in gruppen)
            foreach (var z in konvertierte(g).Where(p => !p.Vergeben && p.Datei.Info?.Cv("CV_QUELLE") is { Length: > 0 }))
            {
                var name = z.Datei.Info!.Cv("CV_QUELLE");
                var kandidaten = originale(g).Where(p => !p.Vergeben && p.Datei.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (kandidaten.Count > 1) kandidaten = [.. kandidaten.Where(p => z.Datei.StammtVon(p.Datei) != false)];
                if (kandidaten.Count != 1) continue;
                z.Vergeben = kandidaten[0].Vergeben = true;
                paare.Add(paar(z, kandidaten[0]));
            }
    }

    // --- Einordnung -------------------------------------------------------------

    private AbgleichErgebnis Baue(Bestand bestand, Posten[] d1, Posten[] d2, Posten[] ergebnisse, List<Paar> paare, List<Gruppe> gruppen,
        Verwurfliste? verworfen)
    {
        var fertige = new Ergebnissuche([.. ergebnisse.Select(p => p.Datei)], Pfade.Ergebnisordner);
        var liste = new List<Eintrag>();
        foreach (var p in paare) liste.Add(AusPaar(p.D1.Datei, p.D2.Datei, p.Weg));
        foreach (var g in gruppen)
        {
            Videodatei[] a = [.. g.D1.Where(p => !p.Vergeben).Select(p => p.Datei)], b = [.. g.D2.Where(p => !p.Vergeben).Select(p => p.Datei)];
            foreach (var p in g.D1.Concat(g.D2)) p.Vergeben = true;
            // Hat die Auflösung über CV_QUELLE nur eine Seite übrig gelassen, ist nichts mehr mehrdeutig.
            if (a.Length == 0 || b.Length == 0) foreach (var d in a.Concat(b)) liste.Add(Einseitig(d));
            else
                liste.Add(new()
                {
                    Einordnung = Einordnung.Mehrdeutig, D1 = a[0], D2 = b[0], Weg = Zuordnungsweg.Name, Kandidaten = [.. a, .. b],
                    Hinweis = L("Same name: ", "Gleicher Name: ") + string.Join("; ", a.Concat(b).Select(d => $"{d.Seite}: {d.RelativerPfad}")),
                });
        }
        foreach (var p in d1.Concat(d2).Where(p => !p.Vergeben)) liste.Add(Einseitig(p.Datei));

        foreach (var e in liste) e.Entscheidung = merkliste?.Suche(e.Kennung) ?? Entscheidung.Offen;
        return new(liste, [.. bestand.NichtLesbar.Select(n => $"{_pfade.Kurz(n.Seite, n.Ordner)} ({n.Grund})")], bestand.Eingelesen);

        Eintrag AusPaar(Videodatei a, Videodatei b, Zuordnungsweg weg)
        {
            var art = Ordne(a, b);
            var original = art == Einordnung.Identisch ? a : art == Einordnung.Konvertiert ? !b.IstKonvertiert ? b : a : null;
            if (original is not null && (fertige.Suche(original) ?? (art == Einordnung.Identisch ? fertige.Suche(b) : null)) is { } r &&
                r.Groesse != a.Groesse && r.Groesse != b.Groesse)
                return MitErgebnis(r, a, b, weg, original);

            var (gilt, frueher) = Versuche(original, original == a ? b : a);
            var vergleich = art == Einordnung.Konvertiert
                ? a.IstKonvertiert ? Paarvergleich.Vergleiche(b, a, true, _regeln) : Paarvergleich.Vergleiche(a, b, false, _regeln)
                // Gleiche Kopien wurden nur auf D1 gelesen, der Inhalt ist derselbe.
                : Paarvergleich.Vergleiche(b.Info is null ? b with { Info = a.Info } : b, a, true, _regeln);
            return new()
            {
                Einordnung = art, D1 = a, D2 = b, Weg = weg, ZuordnungUnsicher = weg == Zuordnungsweg.Name && !Gestuetzt(a, b),
                Befunde = art == Einordnung.Konvertiert ? vergleich.Befunde : [], Merkmale = vergleich.Merkmale,
                Versuch = gilt, FruehererVersuch = frueher,
                Hinweis = Anderswo(a, b) + art switch
                {
                    Einordnung.Unmarkiert => L($"HEVC and {100 - 100.0 * Math.Min(a.Groesse, b.Groesse) / Math.Max(a.Groesse, b.Groesse):0} % smaller, but without CV marking. Probably converted, not checked.", $"HEVC und {100 - 100.0 * Math.Min(a.Groesse, b.Groesse) / Math.Max(a.Groesse, b.Groesse):0} % kleiner, aber ohne CV-Markierung. Vermutlich konvertiert, nicht geprüft."),
                    Einordnung.Abweichend => L("Unmarked and of different size: another version or an incomplete copy?", "Unmarkiert und verschieden groß: andere Fassung oder unvollständige Kopie?") + Laufzeit(a, b),
                    Einordnung.ZweiFassungen => L("Both sides are converted, but different.", "Beide Seiten sind konvertiert, aber verschieden.") + Laufzeit(a, b),
                    _ => "",
                },
            };
        }

        // Zuerst der Vermerk in der Datei, er reist mit ihr. Ein überholter gilt nicht, dann ist die Datei wieder ein Kandidat.
        (Versuch? Gilt, Versuch? Frueher) Versuche(Videodatei? original, Videodatei? andere)
        {
            if (original is null) return (null, null);
            List<Versuch> alle = [.. new[] { Versuch.Aus(original), Versuch.Aus(andere) }.OfType<Versuch>(), .. verworfen?.Suche(original) ?? []];
            var gilt = alle.FirstOrDefault(v => v.Gilt(_regeln));
            return (gilt, gilt is null ? alle.FirstOrDefault() : null);
        }

        Eintrag MitErgebnis(Videodatei r, Videodatei? a, Videodatei? b, Zuordnungsweg weg, Videodatei original)
        {
            var v = Paarvergleich.Vergleiche(original, r, true, _regeln);
            return new()
            {
                Einordnung = Einordnung.Ergebnis, D1 = a, D2 = b, Ergebnis = r, Weg = weg, Befunde = v.Befunde, Merkmale = v.Merkmale, EineBibliothek = !_pfade.HatD2,
                Hinweis = L($"Converted and ready: {r.RelativerPfad}", $"Fertig konvertiert: {r.RelativerPfad}"),
            };
        }

        Eintrag Einseitig(Videodatei d)
        {
            var (a, b) = d.Seite == Seite.D1 ? (d, (Videodatei?)null) : (null, d);
            if (!d.IstKonvertiert && fertige.Suche(d) is { } r) return MitErgebnis(r, a, b, Zuordnungsweg.Ohne, d);
            var hinweis = d.Info is { Lesbar: false } i ? L($"Not readable: {i.Fehler}", $"Nicht lesbar: {i.Fehler}")
                : !d.IstKonvertiert ? L("Not converted.", "Nicht konvertiert.")
                : d.Info?.Cv("CV_QUELLE") is { Length: > 0 } q ? L($"Converted, from '{q}' according to CV_QUELLE.", $"Konvertiert, laut CV_QUELLE aus '{q}'.") : L("Converted.", "Konvertiert.");
            var (gilt, frueher) = d.IstKonvertiert ? (null, null) : Versuche(d, null);
            if (!_pfade.HatD2)
                return new()
                {
                    D1 = d, Einordnung = Einordnung.Einzeln, EineBibliothek = true, Hinweis = hinweis, Versuch = gilt, FruehererVersuch = frueher,
                    // Gegen sich selbst verglichen ergibt sich schlicht die Liste ihrer Eigenschaften.
                    Merkmale = d.Info is { Lesbar: true } ? [.. Paarvergleich.Vergleiche(d, d, true, _regeln).Merkmale.Select(m => m with { Rechts = "", Abweichend = false })] : [],
                };
            var andere = d.Seite == Seite.D1 ? Seite.D2 : Seite.D1;
            var versperrt = bestand.NichtLesbar.FirstOrDefault(n => n.Seite == andere && Bestand.IstUnter(d.Ordner, n.Ordner));
            return new()
            {
                D1 = a, D2 = b, Einordnung = versperrt is not null ? Einordnung.Unbekannt : a is null ? Einordnung.NurD2 : Einordnung.NurD1,
                Hinweis = versperrt is not null ? L($"The folder {versperrt.Ordner} on {andere} was not readable: {versperrt.Grund}", $"Der Ordner {versperrt.Ordner} auf {andere} war nicht lesbar: {versperrt.Grund}") : hinweis,
            };
        }
    }

    private static Einordnung Ordne(Videodatei a, Videodatei b)
    {
        // Gleiche Größe zuerst: Auch eine konvertierte Datei, die auf beiden Seiten liegt, ist dann
        // schlicht dieselbe Datei.
        if (a.Vergleichsgroesse == b.Vergleichsgroesse) return a.IstKonvertiert || b.IstKonvertiert ? Einordnung.Gleich : Einordnung.Identisch;
        // Die Markierung zählt auf beiden Seiten.
        if (a.IstKonvertiert || b.IstKonvertiert) return a.IstKonvertiert && b.IstKonvertiert ? Einordnung.ZweiFassungen : Einordnung.Konvertiert;
        var (klein, gross) = a.Groesse < b.Groesse ? (a, b) : (b, a);
        return IstHevc(klein) && (klein == a || !IstHevc(gross)) ? Einordnung.Unmarkiert : Einordnung.Abweichend;

        static bool IstHevc(Videodatei d) => d.Info?.Video?.Codec.Equals("hevc", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>Spricht außer dem Namen noch etwas dafür, dass beide zusammengehören? Sonst könnten zwei
    /// verschiedene "Folge 1" als dieselbe Datei gelten.</summary>
    private static bool Gestuetzt(Videodatei a, Videodatei b)
    {
        if (a.Vergleichsgroesse == b.Vergleichsgroesse) return true;
        if ((a.IstKonvertiert ? a.StammtVon(b) : b.IstKonvertiert ? b.StammtVon(a) : null) is { } laut) return laut;
        // Folgen einer Serie sind ähnlich lang, deshalb enger als die Laufzeittoleranz.
        return a.Info?.DauerSek is > 0 and var x && b.Info?.DauerSek is > 0 and var y && Math.Abs(x - y) <= 1;
    }

    private static string Anderswo(Videodatei a, Videodatei b) => a.Ordner.Equals(b.Ordner, StringComparison.OrdinalIgnoreCase) ? ""
        : L($"On D1 in '{Ordner(a)}', on D2 in '{Ordner(b)}'. ", $"Liegt auf D1 in '{Ordner(a)}', auf D2 in '{Ordner(b)}'. ");
    private static string Ordner(Videodatei d) => d.Ordner.Length == 0 ? L("(main folder)", "(Hauptordner)") : d.Ordner;

    private string Laufzeit(Videodatei a, Videodatei b) => a.Info?.DauerSek is > 0 and var x && b.Info?.DauerSek is > 0 and var y &&
        Math.Abs(x - y) > _regeln.LaufzeitToleranzSek ? L($" The duration differs by {Math.Abs(x - y):0} s.", $" Die Laufzeit weicht um {Math.Abs(x - y):0} s ab.") : "";

    /// <summary>Findet zu einem Original das fertige Ergebnis im Ergebnisordner, auch eines ohne Markierung.</summary>
    private sealed class Ergebnissuche(Videodatei[] ergebnisse, string konvertierordner)
    {
        private readonly ILookup<string, Videodatei> _nachQuelle = ergebnisse.Where(r => r.Info?.Cv("CV_QUELLE") is { Length: > 0 })
            .ToLookup(r => r.Info!.Cv("CV_QUELLE"), StringComparer.OrdinalIgnoreCase);
        private readonly ILookup<string, Videodatei> _nachPfad = ergebnisse.Where(r => r.IstKonvertiert)
            .ToLookup(r => Unter(r, konvertierordner) + '|' + Bestand.Vergleichsname(r.Name), StringComparer.OrdinalIgnoreCase);

        private string Unter(Videodatei r) => Unter(r, konvertierordner);
        private static string Unter(Videodatei r, string konvertierordner) => r.Ordner.Length > konvertierordner.Length ? r.Ordner[(konvertierordner.Length + 1)..] : "";

        public Videodatei? Suche(Videodatei original) =>
            _nachQuelle[original.Name].Where(r => r.StammtVon(original) == true)
                .OrderByDescending(r => Unter(r).Equals(original.Ordner, StringComparison.OrdinalIgnoreCase)).ThenByDescending(r => r.GeaendertUtc).FirstOrDefault()
            // Ohne Tags bleibt nur derselbe Platz in der Ordnerstruktur.
            ?? _nachPfad[original.Ordner + '|' + Bestand.Vergleichsname(original.Name)].FirstOrDefault(r => r.StammtVon(original) is null);
    }
}
