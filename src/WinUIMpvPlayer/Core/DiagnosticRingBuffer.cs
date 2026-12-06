namespace WinUIMpvPlayer.Core;

public sealed record DiagnosticEntry(
    DateTimeOffset Timestamp,
    string Category,
    string Level,
    string Message)
{
    public string FormatLine() =>
        $"[{Timestamp.ToLocalTime():HH:mm:ss.fff}] [{Level}] [{Category}] {Message}";
}

/// <summary>
/// Thread-safe, fixed-capacity in-memory flight recorder for UI actions, GPU events,
/// and libmpv log messages. Zero disk IO during normal playback; dumped automatically on crash
/// or when exporting a diagnostic bundle in Hidden Debug Mode.
/// </summary>
public sealed class DiagnosticRingBuffer
{
    private readonly object _sync = new();
    private readonly DiagnosticEntry[] _buffer;
    private int _head;
    private int _count;

    public DiagnosticRingBuffer(int capacity = 200)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new DiagnosticEntry[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count
    {
        get { lock (_sync) return _count; }
    }

    public void Add(string category, string level, string message)
    {
        var entry = new DiagnosticEntry(DateTimeOffset.UtcNow, category, level, message);
        lock (_sync)
        {
            _buffer[_head] = entry;
            _head = (_head + 1) % _buffer.Length;
            if (_count < _buffer.Length)
            {
                _count++;
            }
        }
    }

    public IReadOnlyList<DiagnosticEntry> GetSnapshot(int? maxItems = null)
    {
        lock (_sync)
        {
            int take = maxItems.HasValue ? Math.Min(maxItems.Value, _count) : _count;
            var result = new DiagnosticEntry[take];
            int startOffset = _count - take;
            int oldestIdx = (_head - _count + _buffer.Length) % _buffer.Length;

            for (int i = 0; i < take; i++)
            {
                result[i] = _buffer[(oldestIdx + startOffset + i) % _buffer.Length];
            }
            return result;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            Array.Clear(_buffer);
            _head = 0;
            _count = 0;
        }
    }
}
