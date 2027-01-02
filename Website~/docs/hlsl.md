# HLSL API

## ANDCData.cginc {#data}

For standard and Compact packets use shader model 4.0 or later. Create the layout once with `ANDCShaderLayout.Create(schema)`. The caller owns the returned texture. See [material setup](shaders.md#bind-the-layout-and-packet).

```hlsl
#include "Packages/com.kibalab.andc/Shaders/ANDCData.cginc"
```

```text
bool ANDCTryOpen(uint2 origin, uint bytes, out ANDCView v);
bool ANDCCheckCrc(ANDCView v);
bool ANDCTryField(ANDCView v, uint field, out ANDCFieldView f);
bool ANDCTryReadBits(ANDCFieldView f, uint element, out uint4 result);
bool ANDCTryRead(ANDCFieldView f, uint element, out float4 value);
```

These are signatures for reference. Include the file; do not redeclare them. Check the Boolean before using any output.

| Function | Input and result |
| --- | --- |
| `ANDCTryOpen` | Pixel origin, actual byte length without texture padding. Checks header and layout, not CRC. `v.count` counts schema slots. |
| `ANDCCheckCrc` | Check the opened packet before publishing any results. Reuse only while those bytes are unchanged. |
| `ANDCTryField` | Zero-based schema index, not a hash. Absent is not a zero value. Check `f.count` before indexing. |
| `ANDCTryReadBits` | Element index, not byte offset. Returns reconstructed bits. Use `asint(result.x)` for an exact signed Int32. |
| `ANDCTryRead` | Use element 0 for a scalar. Floats use x, vectors use their components, rotations use xyzw. Conversion to float can round large integer IDs. |

Override `ANDC_WORD(origin, word)` before the include to supply one little-endian `uint` per four bytes. The input bytes and layout must remain stable throughout the pass.

For [multiple predictors](models.md#model-selection), pass the combined GPU schema to `Create`, not `Candidate(0)`. Rebuild the layout texture whenever the candidate set changes. `ANDCTryOpen` selects a layout by the packet fingerprint. An unknown fingerprint fails; do not retry it as the primary model. Update the include and rebuild shaders before sending [control 28](packets.md#numeric-corrections).

For a 93 B packet at the start of the first texture row, pass `uint2(0, 0), 93u`. Reserve 24 RGBA pixels. `ANDCTryOpen` reads the byte count you supply; passing zero is not the sample material's automatic length mode. The default word loader advances along x only.

## ANDC.cginc {#pose}

```hlsl
#include "Packages/com.kibalab.andc/Shaders/ANDC.cginc"
```

```text
bool ANDCMatches(uint bytes);
bool ANDCReadRoot(out float3 position, out float4 rotation);
bool ANDCReadJoint(uint index, out uint boneId, out float4 rotation);
```

For dedicated AND1/AND2 packets, call `ANDCMatches` first. It checks format, model identity, size and structure, not a payload CRC. Read the Hips transform, then pass **model joint indices** to `ANDCReadJoint`. The returned `boneId` is the mapped Humanoid ID, not the index. A custom `ANDC_LOAD4(i)` must supply four byte values (0…255), not one packed word. [Pose texture example](shaders.md#dedicated-pose-format)

On failure, discard the result of that read. The identity rotation `(0,0,0,1)` is valid; `(0,0,0,0)` is not.
