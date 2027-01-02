# How a packet is built

The schema fixes the meaning of each slot. The encoder chooses the representation of the current values, and the decoder uses the recorded mode. It never needs the previous update or the training set.

## Standard packets {#standard}

```mermaid
flowchart TD
    Source["ANDCFrame"] --> Encode{"TryEncode"}
    Limit["Budget"] --> Encode
    Encode -->|false| Skip["Skip"]
    Encode -->|true| Packet["Packet"]
    Packet --> Decode{"TryDecode"}
    Decode -->|true| Replace["Replace"]
    Decode -->|false| Keep["Keep last"]
```

Both streams use the same `ANDCSchema` definition and any weights it references. `ANDCStream.TryEncode` must fit the byte budget. Only a successful `ANDCStream.TryDecode` replaces the destination `ANDCFrame`.

1. **Collect.** A frame holds raw values and a presence bit for each field. Changing the source array after a setter returns does not change the frame.
2. **Plan.** Fixed fields share a layout. For each variable field the encoder looks for an exact representation, such as one repeated value. It compares eligible predictions including their correction bytes with exact and packed sizes. It can still choose packing or an exact block without using a model. See [decision order](compression.md#how-a-standard-block-is-chosen).
3. **Fit.** The budget includes the header and checksum. Only `FixedBudget` fields can lose precision to fit. If the update cannot fit, the encoder returns false instead of silently dropping a field or weakening a bound.
4. **Read.** C# validates in scratch storage before replacing the destination frame. A shader instead opens a view, [checks the CRC](hlsl.md) and fetches selected values on demand. The CRC detects corruption, not the identity of the sender.

## Which format? {#formats}

| Format | Use it for | What limits the error? |
| --- | --- | --- |
| Standard | Optional fields, mixed types and variable lengths | Policy per field |
| Compact/1 | Fixed shape with limited corrections | The correction count limits size, **not peak error** |
| Compact/2 | Fixed shape with a hard error limit | Verify reconstruction; pay for exceptions or reject the update |
| AND1 / AND2 | Dedicated rig decoder | Model and correction settings; separate layout |

A model file and a packet are different objects. An AND2 model can also supply weights for Compact poses. Choose the reader by the [packet format](packets.md), not the file extension.
