using System.Collections;
using System.Numerics;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Immutable adaptive integer posting list. IDs are zero-based within one project.</summary>
internal sealed class PostingSet
{
    internal const byte Empty = 0, All = 1, Delta = 2, Runs = 3, Bitmap = 4;
    private static readonly PostingSet None = new(Empty, [], 0);
    internal byte Kind { get; }
    internal byte[] Data { get; }
    internal int Count { get; }

    private PostingSet(byte kind, byte[] data, int count) => (Kind, Data, Count) = (kind, data, count);
    internal static PostingSet Every(int universe) => new(All, [], universe);

    // Enumerate a stable, sorted, distinct sequence twice. Choose the smallest
    // encoding before allocating a payload, rather than building three buffers.
    internal static PostingSet Encode(int universe, IEnumerable<int> ids)
    {
        var count = 0;
        var deltaBytes = 0L;
        var runBytes = 0L;
        var last = -1;
        var runStart = -1;
        var previousRunEnd = -1;
        foreach (var id in ids)
        {
            if (id <= last || id >= universe) throw new InvalidDataException("Unsorted or invalid posting ID.");
            deltaBytes += Width(id - last);
            if (runStart < 0) runStart = id;
            else if (id != last + 1)
            {
                runBytes += Width(runStart - previousRunEnd) + Width(last - runStart + 1);
                previousRunEnd = last;
                runStart = id;
            }
            last = id;
            count++;
        }
        if (count == 0) return None;
        if (count == universe) return Every(universe);
        runBytes += Width(runStart - previousRunEnd) + Width(last - runStart + 1);
        var bitmapBytes = (universe + 7) / 8;
        if (bitmapBytes <= deltaBytes && bitmapBytes <= runBytes)
        {
            var data = new byte[bitmapBytes];
            foreach (var id in ids) data[id >> 3] |= (byte)(1 << (id & 7));
            return new(Bitmap, data, count);
        }
        var kind = deltaBytes <= runBytes ? Delta : Runs;
        var payload = new byte[checked((int)Math.Min(deltaBytes, runBytes))];
        var offset = 0;
        last = previousRunEnd = runStart = -1;
        foreach (var id in ids)
        {
            if (kind == Delta) Put(payload, ref offset, id - last);
            else if (runStart < 0) runStart = id;
            else if (id != last + 1)
            {
                Put(payload, ref offset, runStart - previousRunEnd);
                Put(payload, ref offset, last - runStart + 1);
                previousRunEnd = last;
                runStart = id;
            }
            last = id;
        }
        if (kind == Runs)
        {
            Put(payload, ref offset, runStart - previousRunEnd);
            Put(payload, ref offset, last - runStart + 1);
        }
        return new(kind, payload, count);
    }

    internal static PostingSet Decode(byte kind, byte[] data, int universe)
    {
        if (universe <= 0 || kind > Bitmap ||
            (kind is Empty or All ? data.Length != 0 : data.Length == 0 || data.Length > (universe + 7) / 8))
            throw new InvalidDataException("Invalid posting payload.");
        if (kind == Empty) return None;
        if (kind == All) return Every(universe);
        if (kind == Bitmap && (data.Length != (universe + 7) / 8 ||
            (universe % 8 != 0 && (data[^1] >> (universe % 8)) != 0)))
            throw new InvalidDataException("Invalid bitmap length or padding.");
        var posting = new PostingSet(kind, data, 0);
        // Validate and count runs in O(encoded bytes), not O(logical links).
        var count = 0;
        if (kind == Bitmap)
        {
            foreach (var bits in data) count += BitOperations.PopCount((uint)bits);
        }
        else
        {
            var previous = -1;
            var offset = 0;
            while (offset < data.Length)
            {
                var delta = Get(data, ref offset);
                if (delta <= 0 || delta > universe - previous - 1)
                    throw new InvalidDataException("Posting ID out of range.");
                var start = previous + delta;
                var length = kind == Runs ? Get(data, ref offset) : 1;
                if (length <= 0 || length > universe - start)
                    throw new InvalidDataException("Posting run out of range.");
                count += length;
                previous = start + length - 1;
            }
        }
        if (count <= 0 || count >= universe) throw new InvalidDataException("Noncanonical posting cardinality.");
        return new(kind, data, count);
    }

    internal IEnumerable<int> Ids(int universe)
    {
        if (Kind == All)
        {
            for (var i = 0; i < universe; i++) yield return i;
            yield break;
        }
        if (Kind == Bitmap)
        {
            for (var i = 0; i < Data.Length; i++)
            {
                uint bits = Data[i];
                while (bits != 0)
                {
                    yield return i * 8 + BitOperations.TrailingZeroCount(bits);
                    bits &= bits - 1;
                }
            }
            yield break;
        }
        var previous = -1;
        var offset = 0;
        while (offset < Data.Length)
        {
            var delta = Get(Data, ref offset);
            if (delta <= 0 || delta > universe - previous - 1)
                throw new InvalidDataException("Posting ID out of range.");
            var start = previous + delta;
            var length = Kind == Runs ? Get(Data, ref offset) : 1;
            if (length <= 0 || length > universe - start)
                throw new InvalidDataException("Posting run out of range.");
            for (var i = start; i < start + length; i++) yield return i;
            previous = start + length - 1;
        }
    }

    internal void UnionInto(BitArray selected)
    {
        if (Kind == All) { selected.SetAll(true); return; }
        foreach (var id in Ids(selected.Length)) selected[id] = true;
    }

    private static int Width(int value)
    {
        var width = 1;
        while ((value >>= 7) != 0) width++;
        return width;
    }

    private static void Put(byte[] data, ref int offset, int value)
    {
        while (value >= 128) { data[offset++] = (byte)(value | 128); value >>= 7; }
        data[offset++] = (byte)value;
    }

    private static int Get(byte[] data, ref int offset)
    {
        uint value = 0;
        for (var shift = 0; shift <= 28; shift += 7)
        {
            if (offset >= data.Length) throw new InvalidDataException("Truncated posting integer.");
            var next = data[offset++];
            if (shift == 28 && next > 7) throw new InvalidDataException("Posting integer overflow.");
            value |= (uint)(next & 127) << shift;
            if ((next & 128) == 0) return (int)value;
        }
        throw new InvalidDataException("Invalid posting integer.");
    }
}

/// <summary>Append increasing method IDs; promote dense lists before their backing array grows large.</summary>
internal sealed class PostingBuilder(int universe)
{
    private List<int>? _sparse = [];
    private byte[]? _dense;
    private int _last = -1;

    internal void Add(int id)
    {
        if (id < _last || id < 0 || id >= universe) throw new InvalidDataException("Invalid posting order.");
        if (id == _last) return;
        _last = id;
        if (_sparse is { } sparse)
        {
            if ((long)(sparse.Count + 1) * sizeof(int) <= (universe + 7) / 8)
            {
                sparse.Add(id);
                return;
            }
            _dense = new byte[(universe + 7) / 8];
            foreach (var old in sparse) _dense[old >> 3] |= (byte)(1 << (old & 7));
            _sparse = null;
        }
        var dense = _dense!;
        dense[id >> 3] |= (byte)(1 << (id & 7));
    }

    internal PostingSet Finish() => PostingSet.Encode(universe, Enumerate());

    private IEnumerable<int> Enumerate()
    {
        if (_sparse is { } sparse)
        {
            foreach (var id in sparse) yield return id;
            yield break;
        }
        var dense = _dense!;
        for (var i = 0; i < dense.Length; i++)
        {
            uint bits = dense[i];
            while (bits != 0)
            {
                yield return i * 8 + BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
            }
        }
    }
}
