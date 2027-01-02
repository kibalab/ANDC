# Streaming API

Use the [two-field schema](quickstart.md) for the following examples. Initialize the schema, streams, frames and packet buffers **once**. A stream owns mutable scratch space; give concurrent workers their own streams and frames.

## Plan a real-time stream {#stream-budget}

At 60 updates per second, a 93 B packet every update costs 5,580 B/s (44.64 kbit/s) before transport overhead. This is an example, not a fixed rate. For a live stream, divide the sum of actual packet lengths by the elapsed time and count setter failures separately from [encoder rejections](measurement.md). Set a per-packet limit if peak size matters.

## Write at an offset {#write-at-an-offset}

```csharp
using K13A.ANDC;

public sealed class ChannelWriter
{
    readonly ANDCFrame frame;
    readonly ANDCStream encoder;

    public ChannelWriter(ANDCSchema schema)
    {
        frame = new ANDCFrame(schema);
        encoder = new ANDCStream(schema);
    }

    public bool Write(int sequence, float[] levels, byte[] buffer,
                      int offset, int budget, out int length)
    {
        length = 0;
        frame.Clear();
        return frame.TrySet(0, sequence)
            && (levels == null || frame.TrySetArray(1, levels))
            && encoder.TryEncode(frame, buffer, offset, budget, out length);
    }
}
```

This writer treats `null` as absent and an empty array as present with zero elements. Clearing first prevents an omitted value from a previous update leaking into this one. A failed setter leaves the previous value in place; never ignore its result.

`budget` is the number of bytes available **starting at** `offset`. For a buffer with an 8 B application header, pass offset 8 and at most `buffer.Length - 8`. The return length excludes that header. Allocate `schema.MaxPacketSize` plus any prefix to allow the largest packet. `MinPacketSize` is a lower bound, not a recommended allocation.

| Result | What to do |
| --- | --- |
| `true` | Send only `length` bytes starting at `offset`. Retain the buffer until any asynchronous send completes. |
| `false` | Length is zero and the packet buffer has not changed. Do not enqueue its old contents. Check schema identity, capacity and budget. |

## Receive atomically {#receive-atomically}

Pass the **same local schema instance** to the stream and frame. Each process creates its own equivalent schema. This reader expects ordered delivery and keeps a private copy of the last supplied levels.

```csharp
using System;
using K13A.ANDC;

public sealed class ChannelReader
{
    readonly ANDCStream decoder;
    readonly ANDCFrame received;
    readonly float[] levels;
    int count;

    public int Sequence { get; private set; }
    public bool HasLevels { get; private set; }
    public ReadOnlySpan<float> Levels => levels.AsSpan(0, count);

    public ChannelReader(ANDCSchema schema)
    {
        decoder = new ANDCStream(schema);
        received = new ANDCFrame(schema);
        levels = new float[schema.FieldCapacity(1) / sizeof(float)];
    }

    public bool Read(byte[] buffer, int offset, int length)
    {
        if (!decoder.TryDecode(buffer, offset, length, received) ||
            !received.TryGet(0, out int id))
            return false;

        Sequence = id;
        HasLevels = received.TryGetArray<float>(1, out var current);
        if (HasLevels)
        {
            current.CopyTo(levels);
            count = current.Length;
        }
        return true;
    }
}
```

Put the classes in `ChannelWriter.cs` and `ChannelReader.cs`. Add this test at the end of [`ChannelLoopback.Start`](quickstart.md#run-a-round-trip), where `schema` is in scope.

```csharp
var writer = new ChannelWriter(schema);
var reader = new ChannelReader(schema);
var buffer = new byte[8 + schema.MaxPacketSize];
var updates = new float[][] { new[] { 0.5f }, null, System.Array.Empty<float>() };
for (int i = 0; i < updates.Length; i++)
{
    if (!writer.Write(i + 1, updates[i], buffer, 8, 100, out int length) ||
        !reader.Read(buffer, 8, length))
    {
        Debug.LogError($"Update {i + 1} failed");
        return;
    }
    Debug.Log($"{reader.Sequence}: {reader.HasLevels}, {reader.Levels.Length}");
}
```

Expect `1: True, 1`, `2: False, 1`, then `3: True, 0`. An absent field retains the reader's copy. An empty field clears it. A rejected packet leaves all public state unchanged. `TrySetArray` itself rejects null; omission is a choice in `ChannelWriter`.

Decoding checks the packet in scratch storage before swapping it into `received`. A failed decode leaves the last accepted frame intact. A successful decode **replaces** it, including the presence flags. To keep a missing field's previous value, maintain that state in the application.

A packet contains no implicit sequence or timestamp. If order matters, compare the decoded sequence with the last applied one before updating application state. For byte streams, delimit packets; Compact layouts have no embedded length.

## Access values without copying them out {#access-values-without-copying-them-out}

| Value | Write | Read |
| --- | --- | --- |
| Fixed value | `TrySet(i, value)` | `TryGet(i, out T value)` |
| Typed array | `TrySetArray(i, values)` | `TryGetArray<T>(i, out var view)` |
| Bytes | `TrySetBytes(i, bytes)` | `Bytes(i)` |
| Text | `TrySetString`, `TrySetStrings` | `GetString`, `GetStrings` |
| Presence | `Remove(i)` or `Clear()` | `Has(i)` |

Resolve `schema.IndexOf(key)` once; handle −1 before calling indexed accessors. Array setters copy into frame storage. Read spans point into that storage: consume or copy before the next decode, frame mutation or deferred callback. Text getters allocate; use `Bytes` to consume UTF-8 directly. A null string inside a string array becomes an empty string.

For `Color` use `TrySetColor` and `TryGetColor` on a four-element `Float32Array` (RGBA, no color conversion). For `Matrix4x4` use `TrySetMatrix` and `TryGetMatrix` with capacity 16 (column-major). The optional `tryTrs: true` on a lossless field writes ten values only if recomposition matches bit for bit on the sender. Leave it off for consumers expecting 16 lanes.
