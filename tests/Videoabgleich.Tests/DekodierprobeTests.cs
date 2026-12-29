using Videoabgleich.Kern.Medien;
using Videoabgleich.Kern.Modell;

namespace Videoabgleich.Tests;

public sealed class DekodierprobeTests
{
    /// <summary>Was schon im Original kaputt ist, ist nicht beim Konvertieren entstanden. Vorher führte etwa ein abgeschnittenes
    /// letztes Tonpaket ("incomplete frame") bei vielen Filmen zu einer Entscheidung.</summary>
    [FactMitWerkzeugen]
    public async Task ZaehltNurWasImOriginalNichtVorkommt()
    {
        using var t = new Testbibliothek();
        var heil = await t.VideoAsync(Seite.D1, "Heil.mkv", 1, sek: 8);
        var kaputt = Path.Combine(t.Ordner, "Kaputt.mkv");
        var bytes = File.ReadAllBytes(heil);
        new Random(1).NextBytes(bytes.AsSpan(bytes.Length * 2 / 5, bytes.Length / 20));
        File.WriteAllBytes(kaputt, bytes);
        var kopie = Path.Combine(t.Ordner, "Kaputt auch im Original.mkv");
        File.Copy(kaputt, kopie);

        Assert.Empty(await Dekodierprobe.PruefeAsync(Testbibliothek.FFmpeg, heil, 8, 2));
        var allein = await Dekodierprobe.PruefeAsync(Testbibliothek.FFmpeg, kaputt, 8, 2);
        Assert.NotEmpty(allein);
        Assert.Equal(allein, await Dekodierprobe.PruefeAsync(Testbibliothek.FFmpeg, kaputt, 8, 2, original: (heil, 8)));
        Assert.Empty(await Dekodierprobe.PruefeAsync(Testbibliothek.FFmpeg, kaputt, 8, 2, original: (kopie, 8)));
    }
}
