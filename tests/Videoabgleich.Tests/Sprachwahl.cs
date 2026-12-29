using System.Runtime.CompilerServices;

namespace Videoabgleich.Tests;

internal static class Sprachwahl
{
    /// <summary>Die Tests prüfen die deutschen Texte der Oberfläche. Was in Dateien steht, ist ohnehin englisch.</summary>
    [ModuleInitializer]
    internal static void Deutsch() => Kern.Uebersetzung.Waehle("de");
}
