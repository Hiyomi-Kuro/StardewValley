using System.Collections.Generic;

namespace Phase21.WorldReady;

/// <summary>
/// Decodes the fixed target-bridge ring into ordered <see cref="DiagnosticEvent"/> values and
/// assigns anonymous identity keys. This is the exact code shared by the device reader and the
/// synthetic host test; only the source fields are different (reflection on device, direct arrays
/// in the test).
///
/// <para>The reader is single-consumer. It holds a fixed-capacity table of strong references
/// (255 entries) and never evicts, wraps or reuses a key within one run. Keeping the reference
/// alive prevents an address/reference reuse from being mistaken for a fresh attempt; a full
/// table returns key 0 and increments <see cref="IdentityExhausted"/> rather than recycling.
/// It reports a sequence gap/overwrite as <see cref="Dropped"/> instead of silently skipping it.
/// The device reader takes its snapshot while holding the target bridge's <c>SyncRoot</c>
/// monitor; host tests pass direct arrays and remain single-consumer.</para>
/// </summary>
public sealed class DiagnosticRingReader
{
    public const int MaxIdentities = 255;

    private readonly long[] _ring;
    private readonly object?[] _identities;
    private readonly object[] _identityObjects = new object[MaxIdentities];
    private readonly int[] _identityKeys = new int[MaxIdentities];
    private long _nextSequence;
    private int _identityCount;
    private int _identityExhausted;

    public DiagnosticRingReader(long[] ring, object?[] identities)
    {
        if (ring is null)
        {
            throw new ArgumentNullException(nameof(ring));
        }

        if (identities is null)
        {
            throw new ArgumentNullException(nameof(identities));
        }

        if (ring.Length == 0 || ring.Length != identities.Length)
        {
            throw new ArgumentException("ring and identities must have the same non-zero length");
        }

        _ring = ring;
        _identities = identities;
    }

    public int Capacity
    {
        get { return _ring.Length; }
    }

    public long NextSequence
    {
        get { return _nextSequence; }
    }

    public int Dropped { get; private set; }

    public int IdentityCount
    {
        get { return _identityCount; }
    }

    public int IdentityExhausted
    {
        get { return _identityExhausted; }
    }

    /// <summary>
    /// Reads every record published up to <paramref name="publishedSequence"/> exclusive.
    /// A caller that sees a concurrent writer may call again on the next tick; the reader never
    /// re-emits a sequence it already returned.
    /// </summary>
    public void Read(long publishedSequence, List<DiagnosticEvent> output)
    {
        if (output is null)
        {
            throw new ArgumentNullException(nameof(output));
        }

        if (publishedSequence <= _nextSequence)
        {
            return;
        }

        var available = publishedSequence - _nextSequence;
        if (available > _ring.Length)
        {
            var lost = available - _ring.Length;
            Dropped = lost > int.MaxValue - Dropped ? int.MaxValue : Dropped + (int)lost;
            _nextSequence = publishedSequence - _ring.Length;
        }

        for (; _nextSequence < publishedSequence; _nextSequence++)
        {
            var index = (int)(_nextSequence % _ring.Length);
            var word = _ring[index];
            var identityKey = IdentityKey(_identities[index]);
            output.Add(new DiagnosticEvent(
                _nextSequence,
                (int)(word & 0xF),
                (long)((ulong)word >> 32),
                (int)((word >> 4) & 0xFFFFF),
                (int)((word >> 24) & 0x3F),
                ((word >> 30) & 1) != 0,
                ((word >> 31) & 1) != 0,
                identityKey));
        }
    }

    /// <summary>Assigns monotonically increasing keys; a key is never reused in one run.</summary>
    public int IdentityKey(object? identity)
    {
        if (identity is null)
        {
            return 0;
        }

        for (var i = 0; i < _identityCount; i++)
        {
            if (ReferenceEquals(_identityObjects[i], identity))
            {
                return _identityKeys[i];
            }
        }

        if (_identityCount >= MaxIdentities)
        {
            _identityExhausted++;
            return 0;
        }

        _identityObjects[_identityCount] = identity;
        _identityKeys[_identityCount] = _identityCount + 1;
        _identityCount++;
        return _identityCount;
    }
}
