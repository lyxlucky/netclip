namespace NetClip.Core.Services;

public sealed record QueuedPasteItem(long EntryId, string Label);

/// <summary>
/// Thread-safe FIFO Sequential Paste Queue allowing users to enqueue multiple clips
/// and paste them one by one in order.
/// </summary>
public sealed class SequentialPasteQueue
{
    private readonly object _gate = new();
    private readonly Queue<QueuedPasteItem> _queue = new();

    public int RemainingCount
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count;
            }
        }
    }

    public bool IsActive => RemainingCount > 0;

    public int EnqueueRange(IEnumerable<QueuedPasteItem> items, bool replaceExisting = false)
    {
        lock (_gate)
        {
            if (replaceExisting)
            {
                _queue.Clear();
            }

            var added = 0;
            foreach (var item in items)
            {
                if (item.EntryId <= 0)
                {
                    continue;
                }

                _queue.Enqueue(item);
                added++;
            }

            return added;
        }
    }

    public QueuedPasteItem? PeekNext()
    {
        lock (_gate)
        {
            return _queue.Count > 0 ? _queue.Peek() : null;
        }
    }

    public QueuedPasteItem? DequeueNext()
    {
        lock (_gate)
        {
            return _queue.Count > 0 ? _queue.Dequeue() : null;
        }
    }

    public IReadOnlyList<QueuedPasteItem> Snapshot()
    {
        lock (_gate)
        {
            return _queue.ToArray();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _queue.Clear();
        }
    }
}
