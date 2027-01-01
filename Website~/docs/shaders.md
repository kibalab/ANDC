# Shader decoding

For standard or Compact data, use `DecoderTarget.Gpu` or `Portable` and `ANDCData.cginc`. A `Cpu` schema may contain sequential compression modes that the shader cannot read. Portable is standard-only.

## Bind the layout and packet {#bind-the-layout-and-packet}

Use the [quickstart](quickstart.md) schema and a material with the **ANDC/Read Field** shader. Create the textures once. Check that the computed width fits `SystemInfo.maxTextureSize`.

```csharp
var layout = ANDCShaderLayout.Create(schema);
int width = (schema.MaxPacketSize + 3) / 4;
var texture = new Texture2D(width, 1, TextureFormat.RGBA32, false, true)
{
    filterMode = FilterMode.Point,
    wrapMode = TextureWrapMode.Clamp
};
var upload = new byte[width * 4];
material.SetTexture("_ANDCSchema", layout);
material.SetTexture("_ANDCPacket", texture);
```

After a successful encode, upload the packet with its **actual** length. The first four bytes occupy the first pixel in RGBA order. Use linear color, no mipmaps and no texture compression. Padding fills the texture, not the packet.

```csharp
System.Buffer.BlockCopy(packet, 0, upload, 0, size);
texture.LoadRawTextureData(upload);
texture.Apply(false, false);
material.SetInteger("_PacketBytes", size);
material.SetInteger("_Field", 1);
```

Blit this material to a 64 × 1 floating-point render target. Pixel x reads element x of field 1; its red channel should approximate `x / 63`. `_PacketBytes = 0` is allowed only for the standard layout, whose header includes the length. Destroy runtime textures on teardown. Recreate the layout after changing a schema or model.

## Read one element in HLSL {#read-one-element-in-hlsl}

Place this inside an HLSL program. Pass the length of a previously validated packet and an element index to `ReadLevel`. A failed lookup is distinct from a valid zero.

```hlsl
#pragma target 4.0
#include "Packages/com.kibalab.andc/Shaders/ANDCData.cginc"

bool ReadLevel(uint byteCount, uint index, out float level)
{
    level = 0.0;
    ANDCView packet;
    ANDCFieldView field;
    float4 decoded;
    if (!ANDCTryOpen(uint2(0, 0), byteCount, packet)) return false;
    if (!ANDCTryField(packet, 1u, field)) return false;
    if (!ANDCTryRead(field, index, decoded)) return false;
    level = decoded.x;
    return true;
}
```

| Function | Contract |
| --- | --- |
| `ANDCTryOpen` | Checks layout identity, size and structural header constraints. Origin is a pixel coordinate. Does not check CRC. |
| `ANDCCheckCrc` | Scans the packet. Validate once before reuse, not once per vertex. The example shader's `_Field = -1` selects this check. |
| `ANDCTryField` | Finds a present field by zero-based schema index. Check the result before reading. |
| `ANDCTryRead` | Decodes one element as `float4`. Large integers can lose precision. |
| `ANDCTryReadBits` | Returns `uint4` lanes. Use for exact integers, float bits and UTF-8 bytes, not glyphs. |

For a custom packet buffer, define `ANDC_WORD(origin, word)` before including the file. Return one little-endian 32-bit word. Keep the layout texture bound. For expensive shared predictions, decode once into a reusable texture rather than evaluating the model for every vertex.

## Dedicated pose format {#dedicated-pose-format}

`ANDC/Decode Pose` and `ANDC.cginc` are for dedicated AND1/AND2 packets, not Compact. Bind `model.DecoderTexture` to `_ANDCWeights` and blit to a linear `ARGBFloat` target of width `model.JointCount + 2` and height one. Pixels 0 and 1 contain Hips position with a validity flag in w and Hips rotation; pixel 2 + i is local joint i. This yields local transforms, not deformed vertices.

Use the material with a **dedicated** `ANDCCodec`, not `CompactPose`. Prepare these buffers once for an imported `ANDCModel model`:

```csharp
var codec = new ANDCCodec(model);
var bytes = new byte[model.PacketSize];
var input = new Texture2D(bytes.Length / 4, 1, TextureFormat.RGBA32, false, true)
{
    filterMode = FilterMode.Point
};
var output = new RenderTexture(model.JointCount + 2, 1, 0,
    RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
output.filterMode = FilterMode.Point;
material.SetTexture("_ANDCWeights", model.DecoderTexture);
```

For each local sample, supply one rotation per `model.Joint(i)`, in order. The shader infers the byte count from the full row width. Keep the fixed-width buffer and zero unused correction slots.

```csharp
if (codec.TryEncode(hipsPosition, hipsRotation, rotations, bytes, out int used))
{
    System.Array.Clear(bytes, used, bytes.Length - used);
    input.LoadRawTextureData(bytes);
    input.Apply(false, false);
    Graphics.Blit(input, output, material);
}
```

For received bytes, verify integrity and length before padding. Reject a missing validity flag, non-finite components or zero rotations before replacing a good pose. On teardown, release and destroy `output` and destroy `input`. The model owns the weights. [HLSL functions](hlsl.md#pose)
