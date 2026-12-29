using CommunityToolkit.Mvvm.ComponentModel;

namespace Videoabgleich.App.ViewModels;

/// <summary>Ordner im Baum. Zahlen und Auswahl gelten einschließlich aller Unterordner.</summary>
public sealed partial class OrdnerKnoten(string name, string pfad, OrdnerKnoten? eltern) : ObservableObject
{
    private int _waehlbar, _gewaehlt, _kandidaten;

    [ObservableProperty] private bool _istOffen;

    public string Name { get; } = name;
    public string Pfad { get; } = pfad;
    public OrdnerKnoten? Eltern { get; } = eltern;
    public double Einzug { get; } = eltern?.Eltern is null ? 0 : eltern.Einzug + 16;
    public Dictionary<string, OrdnerKnoten> Kinder { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Klappbar => Kinder.Count > 0 && Eltern is not null;
    public List<EintragZeile> Zeilen { get; } = [];

    public long BytesD1 { get; private set; }
    public long BytesD2 { get; private set; }
    public long Ersparnis { get; private set; }
    public long Gespart { get; private set; }
    public int Konvertiert { get; private set; }
    /// <summary>Geprüft und bewusst nicht konvertiert: spart zu wenig, Dolby Vision oder HDR10+.</summary>
    public int Geprueft { get; private set; }
    public int Offen { get; private set; }
    public int Eingereiht { get; private set; }
    public int Entscheidungen { get; private set; }

    public string DateienText => Anzeige.Zahl(Zeilen.Count);
    public string GroesseD1 => Anzeige.Groesse(BytesD1);
    public string GroesseD2 => Anzeige.Groesse(BytesD2);
    public string ErsparnisText => Ersparnis > 0 ? Anzeige.Groesse(Ersparnis) : _kandidaten > 0 ? "–" : "";
    public string? ErsparnisErklaerung => Ersparnis > 0 || _kandidaten == 0 ? null
        : L("No saving can be estimated for the files to convert here. The run shows whether they save anything.",
            "Für die Dateien zum Konvertieren lässt sich hier keine Ersparnis schätzen. Der Lauf zeigt, ob sie etwas sparen.");
    public string GespartText => Anzeige.Groesse(Gespart);
    public string FertigText => Zahl(Konvertiert + Geprueft);
    public string? FertigErklaerung => Konvertiert + Geprueft == 0 ? null
        : L($"{Anzeige.Zahl(Konvertiert)} converted, {Anzeige.Zahl(Geprueft)} checked and deliberately not converted", $"{Anzeige.Zahl(Konvertiert)} konvertiert, {Anzeige.Zahl(Geprueft)} geprüft und bewusst nicht konvertiert");
    public string OffenText => Zahl(Offen);
    public string EingereihtText => Zahl(Eingereiht);
    public string EntscheidungenText => Zahl(Entscheidungen);
    private static string Zahl(int n) => n == 0 ? "" : Anzeige.Zahl(n);

    public bool Waehlbar => _waehlbar > 0;

    /// <summary>true = alles, null = teilweise.</summary>
    public bool? Auswahl
    {
        get => _gewaehlt == 0 ? false : _gewaehlt == _waehlbar ? true : null;
        // Ein Klick auf eine Teilauswahl liefert false, gemeint ist dann "alles".
        set => AuswahlGewuenscht?.Invoke(this, value == true || Auswahl is null);
    }

    /// <summary>Setzt die Auswahl aller Zeilen des Ordners.</summary>
    public Action<OrdnerKnoten, bool>? AuswahlGewuenscht { get; init; }

    public void ZaehleAuswahl(int aenderung)
    {
        _gewaehlt += aenderung;
        OnPropertyChanged(nameof(Auswahl));
    }

    public void Berechne()
    {
        BytesD1 = BytesD2 = Ersparnis = Gespart = 0;
        Konvertiert = Geprueft = Offen = Eingereiht = Entscheidungen = _waehlbar = _gewaehlt = _kandidaten = 0;
        foreach (var z in Zeilen)
        {
            BytesD1 += z.BytesD1;
            BytesD2 += z.BytesD2;
            Gespart += z.Gespart;
            if (z.Eingereiht) Eingereiht++;
            else
            {
                Ersparnis += z.Ersparnis ?? 0;
                if (z.IstKonvertierung) _kandidaten++;
            }
            if (z.Waehlbar) _waehlbar++;
            if (z.Ausgewaehlt) _gewaehlt++;
            if (z.IstKonvertierung) Offen++;
            else if (z.Gruppe == Gruppe.Entscheidung) Entscheidungen++;
            else if (z.Eintrag.Konvertierte is not null) Konvertiert++;
            else if (z.Geprueft) Geprueft++;
        }
        OnPropertyChanged(string.Empty);
    }
}
