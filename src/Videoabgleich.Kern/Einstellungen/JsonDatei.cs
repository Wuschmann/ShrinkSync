using System.Text.Json;
using System.Text.Json.Serialization;

namespace Videoabgleich.Kern.Einstellungen;

/// <summary>Liest und schreibt die eigenen JSON-Dateien der App.</summary>
public static class JsonDatei
{
    private static readonly JsonSerializerOptions Form = new()
    {
        WriteIndented = true, IgnoreReadOnlyProperties = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };
    private static readonly JsonSerializerOptions EineZeile = new(Form) { WriteIndented = false };

    /// <summary>null, wenn die Datei fehlt, gerade nicht lesbar oder beschädigt ist.</summary>
    public static T? Lies<T>(string pfad) where T : class
    {
        try
        {
            using var f = new FileStream(pfad, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(f, Form);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Über eine Nebendatei, damit nie eine halbe Datei zu lesen ist.</summary>
    public static void Schreibe<T>(string pfad, T wert)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(pfad)!);
        var neben = $"{pfad}.{Guid.NewGuid():N}.neu";
        try
        {
            File.WriteAllBytes(neben, Bytes(wert));
            File.Move(neben, pfad, overwrite: true);
        }
        catch
        {
            File.Delete(neben);
            throw;
        }
    }

    public static byte[] Bytes<T>(T wert) => JsonSerializer.SerializeToUtf8Bytes(wert, Form);
    public static string Zeile<T>(T wert) => JsonSerializer.Serialize(wert, EineZeile);
    public static T? AusZeile<T>(string zeile) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(zeile, EineZeile); }
        catch (JsonException) { return null; }
    }
}
