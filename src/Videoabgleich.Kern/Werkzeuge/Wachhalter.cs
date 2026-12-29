using System.Runtime.InteropServices;

namespace Videoabgleich.Kern.Werkzeuge;

/// <summary>Hält Windows wach, solange gearbeitet wird. Der Bildschirm darf trotzdem ausgehen.
/// Gilt für den Thread, der es setzt, und endet spätestens mit der App.</summary>
public static partial class Wachhalter
{
    private const uint Dauerhaft = 0x80000000, SystemNoetig = 0x00000001;

    /// <summary>Immer vom selben Thread aufrufen, sonst bleibt der alte Zustand stehen.</summary>
    public static void Setze(bool wach)
    {
        if (OperatingSystem.IsWindows()) SetThreadExecutionState(wach ? Dauerhaft | SystemNoetig : Dauerhaft);
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint zustand);
}
