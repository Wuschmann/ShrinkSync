using System.Windows.Markup;

namespace Videoabgleich.App;

/// <summary>Text in XAML, Englisch zuerst: {app:L 'Delete', 'Löschen'}. Ausgewertet beim Laden, die Sprache steht dann schon fest.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LExtension(string en, string de) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider dienste) => L(en, de);
}
