using Videoabgleich.Kern.Abgleich;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Tests;

public class PaarvergleichTests
{
    /// <summary>HandBrake setzt "forced" bei jeder Default-Spur. Das ist nur eine Info, ein verlorenes "forced" eine Warnung.</summary>
    [Theory]
    [InlineData(true, false, true, Stufe.Info), InlineData(false, true, false, Stufe.Warnung), InlineData(true, true, true, null), InlineData(false, false, false, null)]
    public void NurVerlorenesForcedIstEineWarnung(bool standard, bool vorher, bool nachher, Stufe? erwartet)
    {
        Videodatei Datei(string name, bool forced) => new()
        {
            Seite = Seite.D1, Ordner = "", Name = name, Groesse = 1000,
            Info = new() { DauerSek = 10, Video = new() { Codec = "hevc", Breite = 1280, Hoehe = 720, Fps = 24, Bit = 10 }, Untertitel = [new("subrip", "ger", forced) { Titel = "forced", Default = standard }] },
        };
        var befunde = Paarvergleich.Vergleiche(Datei("a.mkv", vorher), Datei("a.mkv", nachher), true, new()).Befunde.Where(b => b.Bereich == "Untertitel").ToList();
        if (erwartet is null) Assert.Empty(befunde);
        else Assert.Equal(erwartet, Assert.Single(befunde).Stufe);
    }

    /// <summary>Tonlänge gegenüber dem Video. Im Original ist sie oft falsch angegeben, etwa bei AVI mit MP3-Ton. Passt sie im Ergebnis,
    /// ist der Ton nicht versetzt.</summary>
    [Theory]
    [InlineData(3000 - 2880.7, 3000 - 0.3, false)] // falsche Angabe im Original, das Ergebnis passt
    [InlineData(3000, 2990, true)]                  // im Ergebnis fehlen 10 s Ton
    [InlineData(3003, 2997, true)]                  // vorher 3 s zu lang, jetzt 3 s zu kurz
    [InlineData(2995, 2995, false)]                 // schon im Original 5 s kürzer, unverändert
    public void TonlaengeWarntNurWennDasErgebnisNichtPasst(double tonVorher, double tonNachher, bool warnt)
    {
        Videodatei Datei(string name, double ton) => new()
        {
            Seite = Seite.D1, Ordner = "", Name = name, Groesse = 1000,
            Info = new() { DauerSek = 3000, Video = new() { Codec = "hevc", Breite = 1280, Hoehe = 720, Fps = 24, Bit = 10, DauerSek = 3000 }, Audio = [new("ac3", "stereo", "ger", "", 2) { DauerSek = ton }] },
        };
        var befunde = Paarvergleich.Vergleiche(Datei("a.mkv", tonVorher), Datei("a.mkv", tonNachher), true, new()).Befunde.Where(b => b.Text.Contains("versetzt")).ToList();
        Assert.Equal(warnt, befunde.Count == 1);
    }
}
