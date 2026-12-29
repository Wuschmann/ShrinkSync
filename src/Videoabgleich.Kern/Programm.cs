using System.Reflection;

namespace Videoabgleich.Kern;

/// <param name="Punkte">Was sich für den Benutzer geändert hat</param>
public sealed record Fassung(string Nummer, DateOnly Datum, string[] Punkte);

/// <summary>Name und Version, wie sie der Benutzer sieht. Im Quellcode heißt das Projekt Videoabgleich.
/// Die Nummer steht nur in Directory.Build.props.</summary>
public static class Programm
{
    /// <summary>So heißt auch der eigene Ordner in jeder Bibliothek und auf jedem Rechner.</summary>
    public const string Name = "ShrinkSync";
    public static string Untertitel => L("Shrink and sync videos", "Videos verkleinern und synchronisieren");
    public const string Autor = "P.Uschi";
    /// <summary>Hier gibt es neue Versionen. Die App öffnet die Seite nur im Browser, sie selbst fragt nirgends nach.</summary>
    public const string Seite = "https://github.com/Wuschmann/ShrinkSync";

    public static string Version { get; } = typeof(Programm).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    /// <summary>Bei jeder neuen Version ersetzen, ein Test vergleicht die Nummer.
    /// Bei jedem Aufruf neu, damit die Texte in der gewählten Sprache stehen.</summary>
    public static Fassung Neu => new("0.18.1", new(2026, 12, 29),
    [
        L("The window opens in Full HD size, on smaller or scaled screens as large as the screen allows. File and folder names get more room.",
            "Das Fenster öffnet in Full-HD-Größe, auf kleineren oder skalierten Bildschirmen so groß, wie der Bildschirm es zulässt. Datei- und Ordnernamen bekommen mehr Platz."),
        L("If no saving can be estimated for a file to convert, “saves about” shows “–” and the tooltip explains why.",
            "Lässt sich für eine Datei zum Konvertieren keine Ersparnis schätzen, steht unter „spart etwa“ ein „–“, und der Tooltip erklärt, warum."),
    ]);
}
