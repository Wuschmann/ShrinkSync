namespace Videoabgleich.Kern.Sync;

/// <summary>Nur eine große Übertragung zur gleichen Zeit, mehrere nebeneinander bremsen sich gegenseitig aus.
/// Fertige Ergebnisse haben Vorrang vor neuen Quellen.</summary>
public sealed class Leitung
{
    private readonly Lock _sperre = new();
    private readonly LinkedList<TaskCompletionSource> _vorrang = new(), _normal = new();
    private bool _belegt;

    /// <returns>Gibt die Leitung beim Verwerfen wieder frei.</returns>
    public async Task<IDisposable> NimmAsync(bool vorrang, CancellationToken abbruch)
    {
        abbruch.ThrowIfCancellationRequested();
        LinkedListNode<TaskCompletionSource>? warten = null;
        lock (_sperre)
        {
            if (_belegt) warten = (vorrang ? _vorrang : _normal).AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            else _belegt = true;
        }
        if (warten is not null)
        {
            await using var _ = abbruch.Register(() =>
            {
                lock (_sperre)
                {
                    if (warten.List is null) return;
                    warten.List.Remove(warten);
                }
                warten.Value.TrySetCanceled(abbruch);
            });
            await warten.Value.Task;
        }
        return new Freigabe(this);
    }

    private void Gib()
    {
        lock (_sperre)
        {
            if ((_vorrang.First ?? _normal.First) is not { } naechster)
            {
                _belegt = false;
                return;
            }
            naechster.List!.Remove(naechster);
            naechster.Value.SetResult();
        }
    }

    private sealed class Freigabe(Leitung leitung) : IDisposable
    {
        private Leitung? _leitung = leitung;
        public void Dispose() => Interlocked.Exchange(ref _leitung, null)?.Gib();
    }
}
