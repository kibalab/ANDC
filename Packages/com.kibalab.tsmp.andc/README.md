# ANDC for TSMP

This optional adapter sends one independent ANDC packet per TSMP
`RawBytes` field. It does not modify TSMP, replace its codecs, intercept
other behaviours, or alter RPC delivery. Use normal TSMP RPCs for events.
A packet contains a snapshot; there is no hidden history, retry or delivery
guarantee. Do not transmit the same fields again on another behaviour.

## Setup

1. Install TSMP Core and Luma4 (tested with 1.1.0), then
   `com.kibalab.andc` and this package from disk. The TSMP dependencies
   must already resolve. The native path does not require VRChat.
2. Use the TSMPController prefab and configure video as usual. Add
   **TSMP > Network > ANDC Stream** to a GameObject at both ends. Match
   Network ID. Enable Transmit on the sender and Receive on the receiver.
   The two buffers never alias. The field key is `andc.data`. Rebuild the
   bindings at both ends and update any cached variable hashes in shaders.
3. Pick a [data profile](../com.kibalab.andc/Documentation~/Data.md).
   Leave **Data Profile** empty for standard native C# packets. Select a
   Portable profile to read and write values in Udon. For Compact, assign
   the matching Compact profile on the receiver. The editor bakes a primitive layout at scene save,
   Play Mode and build. Keep the profile and its .meta in source control:
   the component records the asset GUID, not an object reference. Include it
   explicitly when transferring a scene between projects. A missing profile
   fails build validation. The model and profile objects are not required in Udon.
4. Stay within your actual TSMP payload capacity. Reserve room for TSMP
   framing, the variable header, RPCs and other active fields. Inspect
   the TSMP encoder's payload size after configuration. The independent
   65,535-byte ANDC buffer limit is **not** the transport budget.

## Unity C#

Reference `K13A.TSMP.ANDC`, `K13A.ANDC` and `K13A.TSMP.Core`.
Create one schema, stream and frame per endpoint. For example, start
with a profile containing a single Int32. After initializing, call
`TryPublish` when the state changes, before the TSMP encoder captures it.

```csharp
var schema = profile.CreateSchema();
var stream = new ANDCStream(schema);
var state = new ANDCFrame(schema);
if (!state.TrySet(0, 42) || !channel.TryPublish(stream, state, 128))
    Debug.LogWarning("ANDC publish failed");
```

On the receiver, call `TryRead(stream, state)` from an override of
`OnANDCPacket()` or when `receivedPackets` changes. If it returns true,
read `state.TryGet(0, out int value)`. `TryRead` does not consume the packet.
A failed publish retains the last outgoing packet. A failed read does not change
the destination. Packet buffer lengths are reused in an eight-entry cache;
a new size can still allocate. The underlying TSMP transport can allocate too.

`ANDCFrame.TrySetBytes` accepts a serialized TSMP value, not the surrounding
variable or network frame. The 15 type IDs and original byte representation
match TSMP Core 1.1.0. The bridge does not infer a schema or automatically
change the send schedule of existing fields.

## UdonSharp

The managed stream, model and profile APIs are not Udon externs. Use the
baked Portable path. The layout provides offsets into two flat buffers of
canonical TSMP value bytes. Try **Portable Cue** from the package Samples tab:

1. Create a Data Profile with Decoder Target Portable. Change its one
   field to Int32 with key `cue` and Lossless policy.
2. Use the sample `ANDCCue` component instead of the base ANDC Stream.
   Assign the profile, matching network IDs and opposite directions. With
   UdonSharp, ensure a program asset exists for the imported sample.
3. Change `cue` on the sender. The receiver updates `receivedCue`. The code
   publishes the current value every capture; TSMP's normal send settings still apply.
   One value demonstrates setup, not a space saving. Use larger groups for savings.

The sample uses a reusable int array and `System.Buffer.BlockCopy` to preserve
signed bit patterns. Check the length against the profile capacity **before**
writing a variable value.
All lengths are bytes, -1 means absent, zero means present and empty.
`BeginPortable` resets presence. `precisionCap` is the explicit cap (2..24)
for budgeted fields in Udon; it is not the managed byte-budget search.
Check `publishSucceeded` after calling `PublishPortable`. Read only present
fields and consume data before the next callback. Incoming packets are checked
before buffers swap. `invalidPackets` counts rejected envelopes or Portable
decode failures. Without a Portable profile the callback validates the envelope
and CRC only; use the native or shader decoder for the actual values.

Portable supports exact data and bounded numeric quantization, not model
inference. Its writer uses a byte palette for byte-oriented blocks and may
choose different valid block encodings than the native writer. For many
avatars or lights, prefer one native encoder and shader readers to running a
full compression loop for every object in Udon.

## TSMP shader channels

For ANDC Compact/1 or [Bounded Compact](../com.kibalab.andc/Documentation~/Data.md#bounded-compact),
use the Gpu target. Re-export the layout and re-bake the matching profile when
changing format, tolerances or weights. Reserve TSMP payload space for large
fallback packets, or cap the sender and handle rejected frames. Width selection
is signalled per packet; it needs no Udon inference. The bridge checks the baked schema ID,
length range and CRC before the callback, but does not run the neural
network in Udon. In a dynamically configured Unity C# receiver call
`channel.SetCompactEnvelope(schema)` first. Pass null to return to the
standard native envelope. Shader access uses the atlas directly, independent
of the CPU callback.

Enable a shader receive channel on the decoder. Assign the exported Gpu or
Portable layout to `_ANDCSchema`. Include this file **instead of** directly
including ANDCData. Use the actual TSMP variable hash of `andc.data` from
your binding, not a profile field index.

```hlsl
#include "Packages/com.kibalab.tsmp.andc/Shaders/TSMPANDC.cginc"
ANDCView packet;
ANDCFieldView field;
float4 value;
if (!TSMPTryOpenANDC(channel, networkId, variableHash, packet)) return 0;
if (!ANDCTryField(packet, fieldIndex, field)) return 0;
if (!ANDCTryRead(field, elementIndex, value)) return 0;
return value;
```

Validate `ANDCCheckCrc(packet)` once per frame if the application requires it.
TSMP header CRC is not a payload integrity check. The adapter reads the TSMP
atlas directly, including fields that are not word-aligned. Shader access does
not require an ANDC CPU decode.
