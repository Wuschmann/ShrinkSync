using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;
using Videoabgleich.Kern.Werkzeuge;

namespace Videoabgleich.Kern.Sync;

/// <summary>Führt geplante Aktionen aus. Regeln: Nichts wird gelöscht, Ersetztes kommt in die Sicherung. Vor jedem
/// Schritt wird geprüft, ob die Dateien noch so sind wie beim Abgleich. Kopiert wird nach "Name.part", umbenannt
/// erst, wenn alles stimmt.</summary>
public sealed class Synchronisierer(AppEinstellungen einstellungen, Bestand bestand, MedienLeser leser, CvSchreiber? schreiber, string rechner)
{
    /// <summary>Wird ausgetauscht, wenn die App neu einliest, während noch gearbeitet wird.</summary>
    public Bestand Bestand { get; set; } = bestand;
    private readonly Pfade _pfade = new(einstellungen);
    public Sicherung Sicherung { get; } = new(new(einstellungen), rechner);

    public async Task FuehreAusAsync(Eintrag e, AktionsPlan plan, Action<Arbeitsstand>? stand = null, CancellationToken abbruch = default)
    {
        foreach (var d in e.Kandidaten.Count > 0 ? e.Kandidaten : e.Beteiligte) PruefeUnveraendert(d);
        var (d1, d2) = (e.D1, e.D2);
        switch (plan.Aktion)
        {
            case SyncAktion.NachD2Kopieren: await KopiereAsync(d1!, Seite.D2); break;
            case SyncAktion.NachD1Kopieren: await KopiereAsync(d2!, Seite.D1); break;
            case SyncAktion.BeideKopieren:
                Videodatei[] alle = e.Kandidaten.Count > 0 ? [.. e.Kandidaten] : [d1!, d2!];
                foreach (var d in alle)
                {
                    var gegenueber = d.Seite == Seite.D1 ? Seite.D2 : Seite.D1;
                    if (!File.Exists(Path.Combine(_pfade.Wurzel(gegenueber), d.RelativerPfad))) await KopiereAsync(d, gegenueber);
                }
                break;
            case SyncAktion.D2Ersetzen:
                await SetzeEinAsync(_pfade.Voll(d1!), d1!, Seite.D2, d1!.Ordner, d1.Name, d2, false, stand, abbruch);
                break;
            case SyncAktion.D1Ersetzen:
                await SetzeEinAsync(_pfade.Voll(d2!), d2!, Seite.D1, d1!.Ordner, d2!.Name, d1, false, stand, abbruch);
                if (plan.MitVerschieben) Verschiebe(d2, d1.Ordner);
                break;
            case SyncAktion.AufD2Verschieben: Verschiebe(d2!, d1!.Ordner); break;
            case SyncAktion.Vermerken:
                await VermerkeAsync(d2 is null ? [d1!] : [d1!, d2], e.Versuch is { Vollstaendig: true } v ? v : null, stand);
                if (plan.MitVerschieben) Verschiebe(Aktuell(d2!), d1!.Ordner);
                break;
            case SyncAktion.ErgebnisUebernehmen:
                var r = e.Ergebnis!;
                if (r.IstUngetaggt) throw new SyncFehler(L("The marking in the file is still missing.", "Die Markierung in der Datei fehlt noch."));
                await UebernehmeAsync(_pfade.Voll(r), r with { Name = OhnePruefzusatz(r) }, e.Ordner, d1, d2, e.EineBibliothek, true, stand, abbruch);
                Bestand.Entferne(r);
                break;
            case SyncAktion.ErgebnisVerwerfen: Sichere(e.Ergebnis!); break;
            case SyncAktion.Nachmarkieren: await MarkiereNachAsync(Aktionsregeln.Unmarkierte(e)!); break;
            default: throw new SyncFehler(L($"There is nothing to sync here ({plan.Aktion}).", $"Hier gibt es nichts zu synchronisieren ({plan.Aktion})."));
        }

        Task KopiereAsync(Videodatei d, Seite ziel) => SetzeEinAsync(_pfade.Voll(d), d, ziel, d.Ordner, d.Name, null, false, stand, abbruch);
    }

    /// <summary>Ersetzt die Originale durch ein Ergebnis des Konverters.</summary>
    /// <param name="neu">Name, Größe und Angaben des Ergebnisses. Sein Ort steht in <paramref name="quelle"/>.</param>
    /// <param name="nurD1">Es gibt nur eine Bibliothek. Sonst kommt das Ergebnis auch dorthin, wo das Original fehlt.</param>
    /// <param name="verschieben">Die Quelle liegt schon auf D1 und wird dorthin umbenannt statt kopiert.</param>
    public async Task UebernehmeAsync(string quelle, Videodatei neu, string ordner, Videodatei? d1, Videodatei? d2, bool nurD1, bool verschieben,
        Action<Arbeitsstand>? stand, CancellationToken abbruch)
    {
        // Fehlte das Original beim Einstellen auf einer Seite, kann es inzwischen jemand dorthin kopiert haben. Bliebe es neben
        // dem Ergebnis liegen, gälte es beim nächsten Abgleich als neue Datei und käme auf die andere Seite zurück.
        if (!nurD1) (d1, d2) = (d1 ?? Gegenstueck(d2, Seite.D1), d2 ?? Gegenstueck(d1, Seite.D2));
        // Nach einer Netzstörung wird wiederholt. Was schon liegt, bleibt dann liegen.
        bool schonD1 = SchonDa(Seite.D1), schonD2 = nurD1 || SchonDa(Seite.D2);
        if (!schonD1) Pruefe(Seite.D1, d1);
        if (!schonD2) Pruefe(Seite.D2, d2);
        // Erst D2: Solange das fertige Ergebnis noch an seinem Ort liegt, lässt sich alles wiederholen.
        if (!schonD2) await SetzeEinAsync(quelle, neu, Seite.D2, ordner, neu.Name, d2, false, stand, abbruch);
        if (!schonD1) await SetzeEinAsync(quelle, neu, Seite.D1, ordner, neu.Name, d1, verschieben, stand, abbruch);

        void Pruefe(Seite s, Videodatei? alt)
        {
            if (alt is not null) PruefeUnveraendert(alt);
            PruefeZiel(s, ordner, neu.Name, alt);
        }
        bool SchonDa(Seite s) => new FileInfo(Path.Combine(_pfade.Wurzel(s), ordner, neu.Name)) is { Exists: true } f && f.Length == neu.Groesse;
    }

    /// <summary>Legt ein Ergebnis in den Ergebnisordner, wo es auf die Entscheidung des Benutzers wartet.</summary>
    /// <param name="neu">Trägt schon den Platz im Ergebnisordner.</param>
    public Task LegeBereitAsync(string quelle, Videodatei neu, bool verschieben, Action<Arbeitsstand>? stand, CancellationToken abbruch) =>
        SetzeEinAsync(quelle, neu, Seite.D1, neu.Ordner, neu.Name, null, verschieben, stand, abbruch);

    /// <summary>Die gleiche Datei am gleichen Platz der anderen Seite, falls sie inzwischen dorthin kopiert wurde.</summary>
    private Videodatei? Gegenstueck(Videodatei? original, Seite s) =>
        original is not null && new FileInfo(Path.Combine(_pfade.Wurzel(s), original.RelativerPfad)) is { Exists: true } f && f.Length == original.Groesse
            ? original with { Seite = s, GeaendertUtc = f.LastWriteTimeUtc } : null;

    /// <summary>Löscht eine Datei auf allen Seiten. Wie jede Änderung kommt sie in die Sicherung, mit ihr ein wartendes Ergebnis.
    /// Bliebe eine Seite stehen, käme die Datei beim nächsten Sync zurück. Deshalb geht nichts, solange eine Seite fehlt.</summary>
    /// <returns>Was jetzt in der Sicherung liegt</returns>
    public IReadOnlyList<Videodatei> Loesche(Eintrag e)
    {
        if (e.Kandidaten.Count > 0) throw new SyncFehler(L("The match is ambiguous. Please decide first which files belong together.", "Die Zuordnung ist mehrdeutig. Bitte erst entscheiden, welche Dateien zusammengehören."));
        foreach (var s in _pfade.Seiten)
            if (!Directory.Exists(_pfade.Wurzel(s))) throw new SyncFehler(L($"{(_pfade.HatD2 ? s : "The library")} cannot be reached, nothing was deleted.", $"{(_pfade.HatD2 ? s : "Die Bibliothek")} ist nicht erreichbar, gelöscht wurde nichts."));
        var (d1, d2) = (e.D1, e.D2);
        if (_pfade.HatD2) (d1, d2) = (d1 ?? Gegenstueck(d2, Seite.D1), d2 ?? Gegenstueck(d1, Seite.D2));
        List<Videodatei> alle = [.. new[] { d1, d2, e.Ergebnis }.OfType<Videodatei>()];
        if (alle.Count == 0) throw new SyncFehler(L("There is no file to delete here.", "Hier gibt es keine Datei zu löschen."));
        // Erst alle prüfen, dann sichern: Sonst bliebe bei einer geänderten Datei nur eine Seite übrig.
        foreach (var d in alle) PruefeUnveraendert(d);
        foreach (var d in alle) Sichere(d);
        return alle;
    }

    /// <summary>Verschiebt eine Datei ersatzlos in die Sicherung.</summary>
    public void Sichere(Videodatei d)
    {
        Sicherung.Lege(d, "");
        Bestand.Entferne(d);
    }

    /// <param name="alt">Wird ersetzt und vorher gesichert. null = es gibt dort noch nichts.</param>
    private async Task SetzeEinAsync(string quelle, Videodatei neu, Seite seite, string ordner, string name, Videodatei? alt, bool verschieben,
        Action<Arbeitsstand>? stand, CancellationToken abbruch)
    {
        PruefeZiel(seite, ordner, name, alt);
        var ziel = Path.Combine(_pfade.Wurzel(seite), ordner, name);
        Directory.CreateDirectory(Path.GetDirectoryName(ziel)!);
        var teil = quelle;
        if (!verschieben)
        {
            teil = ziel + ".part";
            await Dateikopie.KopiereAsync(quelle, teil, stand, _pfade.HatD2 ? L($"copying to {seite}", $"kopiert nach {seite}") : L("copying into the library", "kopiert in die Bibliothek"), abbruch);
        }
        string? gesichert = null;
        try
        {
            // Das Kopieren kann lange gedauert haben.
            PruefeZiel(seite, ordner, name, alt);
            if (alt is not null)
            {
                PruefeUnveraendert(alt);
                gesichert = Sicherung.Lege(alt, Path.Combine(ordner, name));
            }
            File.Move(teil, ziel);
        }
        catch
        {
            // Zurück auf Anfang: Das Original muss an seinem Platz liegen.
            if (gesichert is not null) File.Move(gesichert, _pfade.Voll(alt!));
            if (!verschieben) Dateikopie.LoescheEigene(teil);
            throw;
        }
        if (alt is not null) Bestand.Entferne(alt);
        var f = new FileInfo(ziel);
        Bestand.Setze(neu with { Seite = seite, Ordner = ordner, Name = name, Groesse = f.Length, GeaendertUtc = f.LastWriteTimeUtc });
    }

    private void Verschiebe(Videodatei d, string ordner)
    {
        if (d.Ordner.Equals(ordner, StringComparison.OrdinalIgnoreCase)) return;
        PruefeZiel(d.Seite, ordner, d.Name, d);
        var ziel = Path.Combine(_pfade.Wurzel(d.Seite), ordner, d.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(ziel)!);
        File.Move(_pfade.Voll(d), ziel);
        Bestand.Entferne(d);
        Bestand.Setze(d with { Ordner = ordner });
    }

    /// <param name="versuch">Vermerk für ein verworfenes Ergebnis, null = Dolby Vision oder HDR10+.</param>
    private async Task VermerkeAsync(Videodatei[] dateien, Versuch? versuch, Action<Arbeitsstand>? stand)
    {
        if (schreiber is null) throw new SyncFehler(L("MKVToolNix is missing, without mkvpropedit nothing can be noted.", "MKVToolNix fehlt, ohne mkvpropedit lässt sich nichts vermerken."));
        stand?.Invoke(new(L("noted", "vermerkt"), 0));
        // Beide Seiten müssen denselben Vermerk tragen, sonst gälten sie als verschieden. Hat eine ihn schon, gilt deren Inhalt.
        var vorlage = dateien.FirstOrDefault(d => versuch is null ? d.IstGeprueft : Versuch.Aus(d)?.Zeit == versuch.Zeit);
        var tags = vorlage is not null
            ? [.. vorlage.Info!.CvTags.Where(t => t.Key.StartsWith("CV_GEPRUEFT", StringComparison.OrdinalIgnoreCase)).Select(t => new KeyValuePair<string, string>(t.Key.ToUpperInvariant(), t.Value))]
            : versuch?.Tags() ?? CvMarkierung.Pruefvermerk(dateien.First(d => d.Info?.Video is not null), rechner, DateTime.UtcNow);
        // Ungelesen und gleich groß heißt: trägt schon denselben Vermerk wie die Vorlage.
        foreach (var d in dateien.Where(d => d.KannTagsTragen && d != vorlage && !(vorlage is not null && d.Info is null && d.Groesse == vorlage.Groesse)))
            await SchreibeAsync(d, tags, datumBehalten: true);
    }

    /// <summary>Vermerkt ein verworfenes Ergebnis in den Originalen, gleich nach dem Konvertieren. Nur MKV nimmt ihn auf.</summary>
    /// <returns>Leer = überall geschrieben, wo es ging. Sonst der Grund, dann plant der nächste Abgleich "Vermerken".</returns>
    public async Task<string> VermerkeAsync(Versuch versuch, IEnumerable<Videodatei?> originale)
    {
        var mkv = originale.OfType<Videodatei>().Where(d => d.KannTagsTragen).ToList();
        if (mkv.Count == 0) return "";
        if (schreiber is null) return L("MKVToolNix is missing.", "MKVToolNix fehlt.");
        var tags = versuch.Tags();
        var fehler = new List<string>();
        foreach (var d in mkv)
            try
            {
                PruefeUnveraendert(d);
                await SchreibeAsync(d, tags, datumBehalten: true);
            }
            catch (Exception e) when (e is SyncFehler or IOException or UnauthorizedAccessException) { fehler.Add(e.Message); }
        return string.Join(" ", fehler);
    }

    private async Task MarkiereNachAsync(Videodatei d)
    {
        if (schreiber is null) throw new SyncFehler(L("MKVToolNix is missing, without mkvpropedit nothing can be marked.", "MKVToolNix fehlt, ohne mkvpropedit lässt sich nichts markieren."));
        var neu = await SchreibeAsync(d, CvMarkierung.Nachtraeglich(DateTime.UtcNow));
        if (!d.IstUngetaggt) return;
        var name = d.Name.Replace(Namenszusatz.Ungetaggt, "", StringComparison.OrdinalIgnoreCase);
        PruefeZiel(d.Seite, d.Ordner, name, null);
        File.Move(_pfade.Voll(d), Path.Combine(_pfade.Wurzel(d.Seite), d.Ordner, name));
        Bestand.Entferne(neu);
        Bestand.Setze(neu with { Name = name });
    }

    /// <param name="datumBehalten">Ein Vermerk ändert nichts am Film, die Datei behält ihr Datum, auch in der Sortierung danach.</param>
    private async Task<Videodatei> SchreibeAsync(Videodatei d, IReadOnlyList<KeyValuePair<string, string>> tags, bool datumBehalten = false)
    {
        if (await schreiber!.SchreibeAsync(_pfade.Voll(d), tags) is { } fehler) throw new SyncFehler(_pfade.Kurz(d.Seite, fehler));
        if (datumBehalten && d.GeaendertUtc != default) File.SetLastWriteTimeUtc(_pfade.Voll(d), d.GeaendertUtc);
        var f = new FileInfo(_pfade.Voll(d));
        var neu = d with { Groesse = f.Length, GeaendertUtc = f.LastWriteTimeUtc, Info = await leser.LiesAsync(f.FullName) };
        Bestand.Setze(neu);
        return neu;
    }

    private Videodatei Aktuell(Videodatei d)
    {
        var (d1, d2, _) = Bestand.Abbild();
        return (d.Seite == Seite.D1 ? d1 : d2).First(x => x.RelativerPfad.Equals(d.RelativerPfad, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Nach der Durchsicht durch den Benutzer ist der Zusatz [pruefen] überflüssig, sofern die Tags die Datei ausweisen.</summary>
    private static string OhnePruefzusatz(Videodatei d) => d.Info?.CvTags.ContainsKey("CV_VERSION") == true
        ? d.Name.Replace(Namenszusatz.Pruefen, "", StringComparison.OrdinalIgnoreCase) : d.Name;

    private void PruefeZiel(Seite seite, string ordner, string name, Videodatei? alt)
    {
        var ziel = Path.Combine(_pfade.Wurzel(seite), ordner, name);
        if (File.Exists(ziel) && !(alt is not null && ziel.Equals(_pfade.Voll(alt), StringComparison.OrdinalIgnoreCase)))
            throw new SyncFehler(L($"Another file is already there: {_pfade.Kurz(seite, Path.Combine(ordner, name))}", $"Dort liegt schon eine andere Datei: {_pfade.Kurz(seite, Path.Combine(ordner, name))}"));
    }

    private void PruefeUnveraendert(Videodatei d)
    {
        var f = new FileInfo(_pfade.Voll(d));
        if (!f.Exists) throw new SyncFehler(L($"No longer there: {_pfade.Kurz(d)}", $"Nicht mehr vorhanden: {_pfade.Kurz(d)}"));
        if (f.Length != d.Groesse || Math.Abs((f.LastWriteTimeUtc - d.GeaendertUtc).TotalSeconds) > 2)
            throw new SyncFehler(L($"Has changed since it was read: {_pfade.Kurz(d)}", $"Hat sich seit dem Einlesen geändert: {_pfade.Kurz(d)}"));
    }
}
