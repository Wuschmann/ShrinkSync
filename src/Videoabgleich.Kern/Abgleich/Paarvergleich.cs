using Videoabgleich.Kern.Medien;
using System.Globalization;
using Videoabgleich.Kern.Einstellungen;
using Videoabgleich.Kern.Konvertierung;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Kern.Abgleich;

public sealed record Vergleich(IReadOnlyList<Befund> Befunde, IReadOnlyList<Merkmal> Merkmale);

/// <summary>Vergleicht eine konvertierte Datei mit ihrem Original. Texte werden ohne Groß-/Kleinschreibung verglichen.</summary>
public static class Paarvergleich
{
    private const double FpsToleranzProzent = 0.5;
    private const double DarToleranzProzent = 1;
    private const double SpurLaengeToleranzSek = 2;
    private const double VersatzToleranzSek = 0.2;
    private const long Mindestgroesse = 64 * 1024;
    private static readonly string[] Verlustfrei = ["truehd", "flac", "mlp", "alac"];
    private static readonly string[] TextUntertitel = ["subrip", "srt", "ass", "ssa", "mov_text", "webvtt", "text"];

    private delegate void Zeile(string name, string alt, string neu, bool abweichend = false);

    /// <param name="neuLinks">Die konvertierte Datei steht in der linken Spalte.</param>
    public static Vergleich Vergleiche(Videodatei original, Videodatei neu, bool neuLinks, GemeinsameEinstellungen regeln)
    {
        var befunde = new List<Befund>();
        var merkmale = new List<Merkmal>();
        Pruefe(original, neu, regeln, (s, bereich, text) => befunde.Add(new(s, bereich, text)), (name, alt, jetzt, abw) =>
            merkmale.Add(neuLinks ? new(name, jetzt, alt, abw) : new(name, alt, jetzt, abw)));
        return new([.. befunde.OrderByDescending(b => b.Stufe)], merkmale);
    }

    private static void Pruefe(Videodatei q, Videodatei z, GemeinsameEinstellungen regeln, Action<Stufe, string, string> b, Zeile w)
    {
        var qi = q.Info ?? new() { Fehler = L("not read", "nicht gelesen") };
        var zi = z.Info ?? new() { Fehler = L("not read", "nicht gelesen") };
        w(L("File", "Datei"), q.Name, z.Name);
        w(L("Size", "Größe"), Groesse(q.Groesse), Groesse(z.Groesse), z.Groesse >= q.Groesse);

        if (!zi.Lesbar) { b(Stufe.Fehler, L("File", "Datei"), L($"Converted file not readable: {zi.Fehler}", $"Konvertierte Datei nicht lesbar: {zi.Fehler}")); return; }
        if (z.Groesse < Mindestgroesse) b(Stufe.Fehler, L("File", "Datei"), L($"Converted file is only {z.Groesse:N0} bytes.", $"Konvertierte Datei nur {z.Groesse:N0} Byte groß."));
        if (zi.Video is not { } zv) { b(Stufe.Fehler, "Video", L("Converted file has no video track.", "Konvertierte Datei ohne Videospur.")); return; }
        if (!Gleich(zv.Codec, "hevc")) b(Stufe.Fehler, "Video", L($"Codec of the converted file is {zv.Codec}, not HEVC.", $"Codec der konvertierten Datei ist {zv.Codec}, nicht HEVC."));

        // --- Markierung ---
        var encoder = zi.Cv("CV_ENCODER").ToLowerInvariant();
        var ueberGpu = new[] { "nvenc", "vce", "qsv", "amf" }.Any(encoder.Contains);
        if (z.IstUngetaggt) b(Stufe.Warnung, L("Marking", "Markierung"), L("Suffix [ungetaggt] in the name: the marking is still missing.", "Zusatz [ungetaggt] im Namen: Die Markierung fehlt noch."));
        else if (!zi.CvTags.ContainsKey("CV_VERSION")) b(Stufe.Warnung, L("Marking", "Markierung"), L("No CV marking, the file could be converted again.", "Keine CV-Markierung, die Datei könnte erneut konvertiert werden."));
        else if (zi.Cv("CV_NACHTRAEGLICH").Length > 0) b(Stufe.Info, L("Marking", "Markierung"), L("Marked afterwards, settings of the time unknown.", "Nachträglich markiert, damalige Einstellungen unbekannt."));
        if (z.HatPruefzusatz)
            b(Stufe.Warnung, L("Duration", "Laufzeit"), L("Suffix [pruefen] in the name: ", "Zusatz [pruefen] im Namen: ") +
                (zi.Cv("CV_HINWEIS") is { Length: > 0 } h ? h : L("The converter reported a different duration.", "Der Konverter hat eine Laufzeitabweichung gemeldet.")));

        var markierung = Reihe(new[] { "CV_QUALITAET", "CV_ENCODER", "CV_PRESET", "CV_WERT", "CV_HANDBRAKE", "CV_RECHNER" }.Select(zi.Cv));
        if (markierung.Length == 0) markierung = zi.CvTags.Count > 0 ? L("CV_VERSION only", "nur CV_VERSION") : "-";

        if (!qi.Lesbar)
        {
            b(Stufe.Warnung, L("File", "Datei"), L($"Original not readable ({qi.Fehler}), only the converted file was checked.", $"Original nicht lesbar ({qi.Fehler}), nur die konvertierte Datei wurde geprüft."));
            w(L("Marking", "Markierung"), "-", markierung);
            return;
        }

        // --- Größe und Laufzeit ---
        if (z.Groesse >= q.Groesse) b(Stufe.Fehler, L("Size", "Größe"), L("Converted file is not smaller than the original.", "Konvertierte Datei ist nicht kleiner als das Original."));
        var laufAbw = qi.DauerSek > 0 && zi.DauerSek > 0 && Ergebnisregeln.LaufzeitWeichtAb(qi.DauerSek, zi.DauerSek, regeln);
        if (laufAbw) b(Stufe.Fehler, L("Duration", "Laufzeit"), L($"Duration {Dauer(qi.DauerSek)} → {Dauer(zi.DauerSek)} ({zi.DauerSek - qi.DauerSek:+0;-0} s).", $"Laufzeit {Dauer(qi.DauerSek)} → {Dauer(zi.DauerSek)} ({zi.DauerSek - qi.DauerSek:+0;-0} s)."));
        else if (zi.DauerSek <= 0) b(Stufe.Warnung, L("Duration", "Laufzeit"), L("Duration of the converted file cannot be determined.", "Laufzeit der konvertierten Datei nicht ermittelbar."));
        w(L("Duration", "Laufzeit"), Dauer(qi.DauerSek), Dauer(zi.DauerSek), laufAbw);

        // --- Spuren ---
        if (qi.Video is { } qv) Video(qv, zv, ueberGpu, b, w);
        else b(Stufe.Warnung, "Video", L("Original has no recognizable video track, no video comparison.", "Original ohne erkennbare Videospur, Videovergleich entfällt."));
        Audio(qi, zi, b, w);
        Untertitel(qi, zi, b, w);

        // --- Kapitel, Anhänge, Titel, Herkunft ---
        var kapitelAbw = qi.Kapitel > 0 && zi.Kapitel != qi.Kapitel;
        if (kapitelAbw) b(Stufe.Warnung, L("Chapters", "Kapitel"), L($"Chapters {qi.Kapitel} → {zi.Kapitel}.", $"Kapitel {qi.Kapitel} → {zi.Kapitel}."));
        w(L("Chapters", "Kapitel"), $"{qi.Kapitel}", $"{zi.Kapitel}", kapitelAbw);

        var anhangAbw = zi.Anhaenge.Count < qi.Anhaenge.Count;
        if (anhangAbw)
        {
            string[] fehlt = [.. qi.Anhaenge.Except(zi.Anhaenge, StringComparer.OrdinalIgnoreCase)];
            b(Stufe.Warnung, L("Attachments", "Anhänge"), L($"{qi.Anhaenge.Count - zi.Anhaenge.Count} of {qi.Anhaenge.Count} attachments missing: {Aufzaehlung(fehlt, 6)}.", $"{qi.Anhaenge.Count - zi.Anhaenge.Count} von {qi.Anhaenge.Count} Anhängen fehlen: {Aufzaehlung(fehlt, 6)}.") +
                (qi.Untertitel.Any(s => s.Codec.ToLowerInvariant() is "ass" or "ssa")
                    ? L(" ASS subtitles look different without the embedded fonts.", " ASS-Untertitel werden ohne die eingebetteten Schriften anders dargestellt.") : ""));
        }
        w(L("Attachments", "Anhänge"), Anhaenge(qi), Anhaenge(zi), anhangAbw);

        var titelAbw = qi.Titel.Length > 0 && !Gleich(qi.Titel, zi.Titel);
        if (titelAbw) b(Stufe.Info, "Container", L($"Title '{qi.Titel}' → '{zi.Titel}'.", $"Titel '{qi.Titel}' → '{zi.Titel}'."));
        w(L("Title", "Titel"), Oder(qi.Titel, "-"), Oder(zi.Titel, "-"), titelAbw);

        if (qi.IstEigeneAufnahme)
        {
            var aufnahmeAbw = !zi.IstEigeneAufnahme;
            if (aufnahmeAbw) b(Stufe.Warnung, L("Recording", "Aufnahme"), L("Location and device details are missing, probably the recording date too.", "Aufnahmeort und Geräteangaben fehlen, vermutlich auch das Aufnahmedatum."));
            w(L("Recording", "Aufnahme"), Aufnahme(qi), Aufnahme(zi), aufnahmeAbw);
        }

        var quelle = zi.Cv("CV_QUELLE");
        if (quelle.Length > 0 && !Gleich(quelle, q.Name)) b(Stufe.Warnung, L("Marking", "Markierung"), L($"CV_QUELLE names '{quelle}', but '{q.Name}' is assigned.", $"CV_QUELLE nennt '{quelle}', zugeordnet ist '{q.Name}'."));
        else if (quelle.Length > 0 && z.StammtVon(q) == false)
            b(Stufe.Warnung, L("Marking", "Markierung"), L($"Original has changed since the conversion (size {zi.Cv("CV_QUELLE_GROESSE")} → {q.Groesse} bytes).", $"Original hat sich seit der Konvertierung geändert (Größe {zi.Cv("CV_QUELLE_GROESSE")} → {q.Groesse} Byte)."));
        w(L("Marking", "Markierung"), "-", markierung);
    }

    private static string Aufnahme(MedienInfo i) => string.Join(", ", new[]
    {
        i.AufgenommenUtc?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "", i.IstEigeneAufnahme ? L("with location or device", "mit Ort oder Gerät") : L("without location and device", "ohne Ort und Gerät"),
    }.Where(t => t.Length > 0));

    private static void Video(VideoSpur q, VideoSpur z, bool ueberGpu, Action<Stufe, string, string> b, Zeile w)
    {
        w("Video", $"{q.Codec} ({q.Profil})", $"{z.Codec} ({z.Profil})");
        var aufAbw = q.Breite != z.Breite || q.Hoehe != z.Hoehe;
        if (aufAbw) b(Stufe.Fehler, "Video", L($"Resolution {q.Breite}x{q.Hoehe} → {z.Breite}x{z.Hoehe}.", $"Auflösung {q.Breite}x{q.Hoehe} → {z.Breite}x{z.Hoehe}."));
        w(L("Resolution", "Auflösung"), $"{q.Breite}x{q.Hoehe}", $"{z.Breite}x{z.Hoehe}", aufAbw);

        var (dq, dz) = (q.Seitenverhaeltnis, z.Seitenverhaeltnis);
        var darAbw = dq > 0 && dz > 0 && Math.Abs(dz - dq) / dq * 100 > DarToleranzProzent;
        if (darAbw) b(Stufe.Fehler, "Video", L($"Aspect ratio {dq:0.000} → {dz:0.000}.", $"Seitenverhältnis {dq:0.000} → {dz:0.000}."));
        w(L("Aspect ratio", "Seitenverhältnis"), $"{dq:0.00}", $"{dz:0.00}", darAbw);

        // Gleich, wenn irgendeine Angabe des Originals zu irgendeiner des Ergebnisses passt.
        double[] fq = [.. new[] { q.Fps, q.FpsNominell }.Where(f => f > 0)], fz = [.. new[] { z.Fps, z.FpsNominell }.Where(f => f > 0)];
        var fpsBekannt = fq.Length > 0 && fz.Length > 0;
        var fpsAbw = fpsBekannt && !fq.Any(a => fz.Any(c => Math.Abs(a - c) / a * 100 <= FpsToleranzProzent));
        if (fpsAbw) b(Stufe.Fehler, "Video", L($"Frame rate {Fps(q)} → {Fps(z)}.", $"Bildrate {Fps(q)} → {Fps(z)}."));
        else if (!fpsBekannt) b(Stufe.Warnung, "Video", L("Frame rate cannot be determined.", "Bildrate nicht ermittelbar."));
        w(L("Frame rate", "Bildrate"), Fps(q), Fps(z), fpsAbw);

        if (q.IstInterlaced) b(Stufe.Warnung, "Video", L($"Original is interlaced ({q.Feldordnung}), encoded without deinterlacing. Combing artifacts are possible.", $"Original hat Halbbilder ({q.Feldordnung}), ohne Deinterlacing encodiert. Kammartefakte sind möglich."));
        if (q.IstHdr && z.Bit < 10) b(Stufe.Fehler, "HDR", L($"HDR encoded in {z.Bit} bit, banding in gradients.", $"HDR in {z.Bit} Bit encodiert, Streifen in Verläufen."));
        else if (z.Bit > q.Bit) b(Stufe.Info, "Video", L($"Bit depth {q.Bit} → {z.Bit} bit.", $"Bittiefe {q.Bit} → {z.Bit} Bit."));
        w(L("Bit depth", "Bittiefe"), L($"{q.Bit} bit", $"{q.Bit} Bit"), L($"{z.Bit} bit", $"{z.Bit} Bit"), q.IstHdr && z.Bit < 10);

        var vorher = b;
        var farbAbw = false;
        void Farbe(Stufe s, string bereich, string text) { farbAbw = true; vorher(s, bereich, text); }
        if (q.IstHdr)
        {
            if (q.Transfer.Length > 0 && !Gleich(q.Transfer, z.Transfer))
                Farbe(Stufe.Fehler, "HDR", L($"Transfer function {q.Transfer} → {Oder(z.Transfer, "none")}: HDR lost or wrongly flagged.", $"Übertragungsfunktion {q.Transfer} → {Oder(z.Transfer, L("none", "keine"))}: HDR verloren oder falsch gekennzeichnet."));
            if (q.Farbraum.Length > 0 && !Gleich(q.Farbraum, z.Farbraum)) Farbe(Stufe.Fehler, "HDR", L($"Color space {q.Farbraum} → {Oder(z.Farbraum, "none")}.", $"Farbraum {q.Farbraum} → {Oder(z.Farbraum, "keiner")}."));
            if (q.Matrix.Length > 0 && z.Matrix.Length > 0 && !Gleich(q.Matrix, z.Matrix)) Farbe(Stufe.Warnung, "HDR", L($"Color matrix {q.Matrix} → {z.Matrix}.", $"Farbmatrix {q.Matrix} → {z.Matrix}."));
            if (q.HatMastering && !z.HatMastering) b(Stufe.Warnung, "HDR", L("HDR10 mastering metadata missing.", "HDR10-Mastering-Metadaten fehlen."));
            if (q.HatMaxCll && !z.HatMaxCll) b(Stufe.Warnung, "HDR", L("MaxCLL/MaxFALL missing.", "MaxCLL/MaxFALL fehlen."));
            // Wird trotzdem zur Entscheidung vorgelegt, siehe Eintrag.DynamischesHdrVerloren.
            if (q.HatDolbyVision && !z.HatDolbyVision)
            {
                if (q.DolbyVisionProfil == 5) b(Stufe.Fehler, "HDR", L("Dolby Vision profile 5 lost, without an HDR10 base the colors are wrong.", "Dolby Vision Profil 5 verloren, ohne HDR10-Basis stimmen die Farben nicht."));
                else if (ueberGpu) b(Stufe.Info, "HDR", L("Dolby Vision dropped (expected via the GPU). The HDR10 base remains.", "Dolby Vision entfallen (über die GPU erwartet). Die HDR10-Basis bleibt."));
                else b(Stufe.Warnung, "HDR", L("Dolby Vision dropped, although not encoded via the GPU.", "Dolby Vision entfallen, obwohl nicht über die GPU encodiert."));
            }
            if (q.Hdr10Plus && !z.Hdr10Plus)
                b(ueberGpu ? Stufe.Info : Stufe.Warnung, "HDR", L("HDR10+ dropped", "HDR10+ entfallen") + (ueberGpu ? L(" (expected via the GPU).", " (über die GPU erwartet).") : "."));
        }
        else if (z.IstHdr) Farbe(Stufe.Fehler, "HDR", L($"SDR original is flagged as HDR after the conversion ({z.Transfer}).", $"SDR-Original ist nach der Konvertierung als HDR gekennzeichnet ({z.Transfer})."));
        else if (q.Farbraum.Length > 0 && z.Farbraum.Length > 0 && !Gleich(q.Farbraum, z.Farbraum))
            Farbe(Stufe.Warnung, "Video", L($"Color space {q.Farbraum} → {z.Farbraum}.", $"Farbraum {q.Farbraum} → {z.Farbraum}."));
        w(L("Color", "Farbe"), Farben(q), Farben(z), farbAbw);
        var (hq, hz) = (Hdr(q), Hdr(z));
        w("HDR", hq, hz, hq != hz);
    }

    private static void Audio(MedienInfo qi, MedienInfo zi, Action<Stufe, string, string> b, Zeile w)
    {
        var (qa, za) = (qi.Audio, zi.Audio);
        if (za.Count < qa.Count)
            b(Stufe.Fehler, "Audio", L($"{qa.Count - za.Count} of {qa.Count} audio tracks missing. Original: {Sprachen(qa)}, converted: {Sprachen(za)}.", $"{qa.Count - za.Count} von {qa.Count} Tonspuren fehlen. Original: {Sprachen(qa)}, konvertiert: {Sprachen(za)}."));
        else if (za.Count > qa.Count) b(Stufe.Warnung, "Audio", L($"Audio tracks {qa.Count} → {za.Count}.", $"Tonspuren {qa.Count} → {za.Count}."));

        for (var i = 0; i < Math.Max(qa.Count, za.Count); i++)
        {
            var (a, n) = (qa.ElementAtOrDefault(i), za.ElementAtOrDefault(i));
            var nr = $"Audio {i + 1}";
            var abw = a is null || n is null;
            void Abweichung(Stufe s, string text) { abw = true; b(s, "Audio", $"{nr}: {text}"); }

            // Einzelvergleiche nur bei gleicher Spurzahl, sonst wäre nach einer fehlenden Spur
            // jeder weitere Vergleich um eins verschoben.
            if (a is not null && n is not null && qa.Count == za.Count)
            {
                if (!Gleich(a.Codec, n.Codec))
                    Abweichung(Stufe.Warnung, L($"re-encoded {a.Codec} → {n.Codec}", $"umcodiert {a.Codec} → {n.Codec}") +
                        (Verlustfrei.Contains(a.Codec, StringComparer.OrdinalIgnoreCase) || Beginnt(a.Codec, "pcm_") || Beginnt(a.Profil, "DTS-HD MA")
                            ? L(", lossless → lossy.", ", verlustfrei → verlustbehaftet.") : "."));
                else if (Beginnt(a.Profil, "DTS-HD") && !Beginnt(n.Profil, "DTS-HD")) Abweichung(Stufe.Warnung, L($"{a.Profil} reduced to the DTS core.", $"{a.Profil} auf den DTS-Kern reduziert."));
                if (a.Sprache.Length > 0 && n.Sprache.Length > 0 && !Sprache.Gleich(a.Sprache, n.Sprache))
                    Abweichung(Stufe.Fehler, L($"Language {a.Sprache} → {n.Sprache} (order swapped?).", $"Sprache {a.Sprache} → {n.Sprache} (Reihenfolge vertauscht?)."));
                else if (a.Sprache.Length > 0 && n.Sprache.Length == 0) Abweichung(Stufe.Warnung, L($"Language tag {a.Sprache} missing.", $"Sprachkennung {a.Sprache} fehlt."));
                if (a.Kanaele != n.Kanaele) Abweichung(Stufe.Warnung, L($"Channels {a.Kanaele} → {n.Kanaele}.", $"Kanäle {a.Kanaele} → {n.Kanaele}."));
                // Erwarteter Name wie im Konverter: Original, Komma durch Semikolon ersetzt.
                if (a.Titel.Trim().Replace(',', ';') is { Length: > 0 } erwartet && !Gleich(n.Titel, erwartet))
                    Abweichung(Stufe.Warnung, L($"Track name '{a.Titel}' → '{n.Titel}'.", $"Spurname '{a.Titel}' → '{n.Titel}'."));
                if (a.Forced != n.Forced) Abweichung(Stufe.Warnung, L($"Forced flag {JaNein(a.Forced)} → {JaNein(n.Forced)}.", $"Forced-Kennzeichen {JaNein(a.Forced)} → {JaNein(n.Forced)}."));
                if (a.Default != n.Default) b(Stufe.Info, "Audio", L($"{nr}: Default flag {JaNein(a.Default)} → {JaNein(n.Default)}.", $"{nr}: Default-Kennzeichen {JaNein(a.Default)} → {JaNein(n.Default)}."));

                // Synchronität, soweit aus den Metadaten ablesbar
                if (qi.Video is { } qv && zi.Video is { } zv)
                {
                    var (vorher, nachher) = (a.Start - qv.Start, n.Start - zv.Start);
                    if (Math.Abs(nachher - vorher) > VersatzToleranzSek)
                        b(Stufe.Info, "Audio", L($"{nr}: start offset to the video {vorher:0.00} s → {nachher:0.00} s. HandBrake evens out offsets, only important if you can hear it.", $"{nr}: Startversatz zum Video {vorher:0.00} s → {nachher:0.00} s. HandBrake gleicht Versätze aus, nur bei hörbarem Versatz wichtig."));
                    if (a.DauerSek > 0 && n.DauerSek > 0 && qv.DauerSek > 0 && zv.DauerSek > 0)
                    {
                        // Nur wenn das Ergebnis selbst nicht zum Video passt. Im Original ist die Länge oft falsch angegeben, etwa bei AVI mit
                        // MP3-Ton oder geschnittenen MKV, und das Ergebnis stimmt dann besser.
                        var (rq, rz) = (a.DauerSek - qv.DauerSek, n.DauerSek - zv.DauerSek);
                        if (Math.Abs(rz - rq) > SpurLaengeToleranzSek && Math.Abs(rz) > SpurLaengeToleranzSek)
                            Abweichung(Stufe.Warnung, L($"Length relative to the video {rq:+0.0;-0.0} s → {rz:+0.0;-0.0} s, the audio could be out of sync.", $"Länge gegenüber dem Video {rq:+0.0;-0.0} s → {rz:+0.0;-0.0} s, der Ton könnte versetzt sein."));
                    }
                }
            }
            w(nr, Ton(a), Ton(n), abw);
        }
    }

    private static void Untertitel(MedienInfo qi, MedienInfo zi, Action<Stufe, string, string> b, Zeile w)
    {
        var (qs, zs) = (qi.Untertitel, zi.Untertitel);
        if (zs.Count < qs.Count)
            b(Stufe.Fehler, L("Subtitles", "Untertitel"), L($"{qs.Count - zs.Count} of {qs.Count} subtitles missing. Original: {Spuren(qs)}, converted: {Spuren(zs)}.", $"{qs.Count - zs.Count} von {qs.Count} Untertiteln fehlen. Original: {Spuren(qs)}, konvertiert: {Spuren(zs)}."));
        else if (zs.Count > qs.Count) b(Stufe.Info, L("Subtitles", "Untertitel"), L($"Subtitles {qs.Count} → {zs.Count}, for example from closed captions in the video stream.", $"Untertitel {qs.Count} → {zs.Count}, zum Beispiel aus Closed Captions im Videostrom."));

        var nachAss = 0;
        for (var i = 0; i < Math.Max(qs.Count, zs.Count); i++)
        {
            var (a, n) = (qs.ElementAtOrDefault(i), zs.ElementAtOrDefault(i));
            var nr = L($"Subtitle {i + 1}", $"Untertitel {i + 1}");
            var abw = a is null || n is null;
            void Abweichung(string text) { abw = true; b(Stufe.Warnung, L("Subtitles", "Untertitel"), $"{nr}: {text}"); }

            if (a is not null && n is not null && qs.Count == zs.Count)
            {
                if (!Gleich(a.Codec, n.Codec))
                {
                    if (TextUntertitel.Contains(a.Codec, StringComparer.OrdinalIgnoreCase) && TextUntertitel.Contains(n.Codec, StringComparer.OrdinalIgnoreCase)) nachAss++;
                    else Abweichung(L($"Format {a.Codec} → {n.Codec}.", $"Format {a.Codec} → {n.Codec}."));
                }
                if (a.Sprache.Length > 0 && n.Sprache.Length > 0 && !Sprache.Gleich(a.Sprache, n.Sprache)) Abweichung(L($"Language {a.Sprache} → {n.Sprache} (order swapped?).", $"Sprache {a.Sprache} → {n.Sprache} (Reihenfolge vertauscht?)."));
                else if (a.Sprache.Length > 0 && n.Sprache.Length == 0) Abweichung(L($"Language tag {a.Sprache} missing.", $"Sprachkennung {a.Sprache} fehlt."));
                if (a.Forced && !n.Forced) Abweichung(L("Forced flag missing. Forced subtitles will not appear automatically.", "Forced-Kennzeichen fehlt. Erzwungene Untertitel erscheinen sonst nicht automatisch."));
                // Keine Warnung: HandBrake setzt es bei jeder Spur, die Default ist. Sie erschien also schon vorher.
                else if (n.Forced && !a.Forced) b(Stufe.Info, L("Subtitles", "Untertitel"), L($"{nr}: forced flag was added, HandBrake sets it on default subtitles.", $"{nr}: Forced-Kennzeichen kam dazu, HandBrake setzt es bei Default-Untertiteln."));
                if (a.Default != n.Default) b(Stufe.Info, L("Subtitles", "Untertitel"), L($"{nr}: Default flag {JaNein(a.Default)} → {JaNein(n.Default)}.", $"{nr}: Default-Kennzeichen {JaNein(a.Default)} → {JaNein(n.Default)}."));
                if (a.Titel.Length > 0 && !Gleich(a.Titel, n.Titel)) b(Stufe.Info, L("Subtitles", "Untertitel"), L($"{nr}: track name '{a.Titel}' → '{n.Titel}'.", $"{nr}: Spurname '{a.Titel}' → '{n.Titel}'."));
            }
            w(nr, Text(a), Text(n), abw);
        }
        if (nachAss > 0) b(Stufe.Info, L("Subtitles", "Untertitel"), L($"{nachAss} text track(s) changed format (HandBrake stores text subtitles as ASS).", $"{nachAss} Textspur(en) im Format geändert (HandBrake speichert Text-Untertitel als ASS)."));
    }

    // --- Darstellung ---

    private static bool Gleich(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static bool Beginnt(string text, string anfang) => text.StartsWith(anfang, StringComparison.OrdinalIgnoreCase);
    private static string Oder(string text, string sonst) => text.Length > 0 ? text : sonst;
    private static string JaNein(bool b) => b ? L("yes", "ja") : L("no", "nein");
    private static string Reihe(IEnumerable<string> teile, string trenner = " · ") => string.Join(trenner, teile.Where(t => t.Length > 0));
    private static string Sprachen(IEnumerable<AudioSpur> s) => Oder(Reihe(s.Select(a => Oder(a.Sprache, "?")), ", "), L("none", "keine"));
    private static string Spuren(IEnumerable<UntertitelSpur> s) => Oder(Reihe(s.Select(u => $"{Oder(u.Sprache, "?")} {u.Codec}"), ", "), L("none", "keine"));
    private static string Farben(VideoSpur v) => Reihe(new[] { v.Transfer, v.Farbraum, v.Matrix }.Select(t => Oder(t, "?")), " / ");
    private static string Hdr(VideoSpur v) => Oder(Reihe(
    [
        v.HatMastering ? "Mastering" : "", v.HatMaxCll ? "MaxCLL" : "", v.Hdr10Plus ? "HDR10+" : "",
        v.HatDolbyVision ? v.DolbyVisionProfil > 0 ? $"Dolby Vision P{v.DolbyVisionProfil}" : "Dolby Vision" : "",
    ], ", "), v.IstHdr ? L("yes, without metadata", "ja, ohne Metadaten") : L("no", "nein"));
    private static string Fps(VideoSpur v) => v.Fps <= 0 ? "-" : v.FpsNominell <= 0 || Math.Abs(v.Fps - v.FpsNominell) < 0.001
        ? $"{v.Fps:0.###}" : L($"{v.Fps:0.###} (nominal {v.FpsNominell:0.###})", $"{v.Fps:0.###} (nominell {v.FpsNominell:0.###})");
    private static string Ton(AudioSpur? a) => a is null ? "-" : Reihe(
    [
        a.Sprache, Gleich(a.Codec, "dts") ? Oder(a.Profil, a.Codec) : a.Codec, Oder(a.Layout, a.Kanaele > 0 ? L($"{a.Kanaele} ch.", $"{a.Kanaele} Kan.") : "?"),
        a.Titel.Length > 0 ? $"'{a.Titel}'" : "", a.Default ? "default" : "", a.Forced ? "forced" : "",
    ]);
    private static string Text(UntertitelSpur? u) => u is null ? "-" : Reihe(
        [u.Sprache, u.Codec, u.Titel.Length > 0 ? $"'{u.Titel}'" : "", u.Default ? "default" : "", u.Forced ? "forced" : ""]);
    private static string Anhaenge(MedienInfo i) => i.Anhaenge.Count == 0 ? L("none", "keine") : $"{i.Anhaenge.Count}: {Aufzaehlung(i.Anhaenge, 4)}";
    private static string Aufzaehlung(IReadOnlyCollection<string> l, int hoechstens) =>
        string.Join(", ", l.Take(hoechstens)) + (l.Count > hoechstens ? ", …" : "");

    public static string Groesse(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):N2} TB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):N1} GB",
        >= 10L << 20 => $"{bytes / (double)(1L << 20):N0} MB",
        _ => $"{bytes / (double)(1L << 20):N1} MB",
    };

    public static string Dauer(double sek) =>
        sek <= 0 ? "-" : TimeSpan.FromSeconds(sek) is var t ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : "";
}
