# Shader decoding

Use `ANDCData.cginc` with `Gpu` for standard or Compact packets. `Portable` supports standard packets only. `Cpu` can select modes that a shader cannot decode. For dedicated AND1/AND2 poses, use [the other include](#dedicated-pose-format).

## Bind the layout and packet {#bind-the-layout-and-packet}

Append this one-shot test to [`ChannelLoopback.Start`](quickstart.md#run-a-round-trip) after the CPU result, using the original ramp. Run it in the Unity Editor with a graphics device that supports floating-point render textures. It reads the same `packet` at offset zero.

```csharp
var material = new Material(Shader.Find("ANDC/Read Field"));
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

System.Buffer.BlockCopy(packet, 0, upload, 0, size);
texture.LoadRawTextureData(upload);
texture.Apply(false, false);
material.SetInteger("_PacketBytes", size);
material.SetInteger("_Field", 1);
var target = RenderTexture.GetTemporary(64, 1, 0, RenderTextureFormat.ARGBFloat,
    RenderTextureReadWrite.Linear);
var pixels = new Texture2D(64, 1, TextureFormat.RGBAFloat, false, true);
var previous = RenderTexture.active;
try
{
    Graphics.Blit(null, target, material);
    RenderTexture.active = target;
    pixels.ReadPixels(new Rect(0, 0, 64, 1), 0, 0);
    float gpuPeak = 0f;
    for (int i = 0; i < 64; i++)
        gpuPeak = Mathf.Max(gpuPeak, Mathf.Abs(pixels.GetPixel(i, 0).r - levels[i]));
    Debug.Log($"GPU peak error {gpuPeak:F6}");
}
finally
{
    RenderTexture.active = previous;
    RenderTexture.ReleaseTemporary(target);
    Destroy(pixels);
    Destroy(texture);
    Destroy(layout);
    Destroy(material);
}
```

On D3D11 the result was `GPU peak error 0.001867`. Pixel 0 reads zero, pixel 63 reads one. If every pixel is zero, check that field 1 is present and that the byte count is `size`, not the array capacity. For received data, first set `_Field` to −1 and blit to a 1 × 1 target. A red value of 1 means the packet passed the header and CRC checks. Set `_Field` back to 1 and blit again to the 64 × 1 target.

For streaming, reuse the material, layout and textures. Upload the new bytes in linear RGBA order without mipmaps, and pass the unpadded length. Only the sample shader can infer a standard packet's length with `_PacketBytes = 0`. Do not call `ReadPixels` per frame just to use the result in another shader. In a Player, reference the shader from a serialized material so it is included in the build.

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

Set `material` to a material using **ANDC/Decode Pose**. `hipsPosition` and `hipsRotation` are the Hips transform's local values. `rotations` is the `Quaternion[]` from [the rig example](poses.md#use-the-stream-directly).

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

For received bytes, verify integrity and length before padding. Reject a missing validity flag, non-finite components or quaternions with four zero components before replacing a good pose. On teardown, release and destroy `output` and destroy `input`. The model owns the weights. [HLSL functions](hlsl.md#pose)
