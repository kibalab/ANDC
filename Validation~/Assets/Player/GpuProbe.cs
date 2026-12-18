using System;
using System.Linq;
using K13A.ANDC;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class GpuProbe
{
    public static void Verify() => Run(Shader.Find("ANDC/Read Field"));

    public static void Run(Shader shader)
    {
        if (!shader || !shader.isSupported) throw new Exception("Unsupported GPU reader");
        foreach (var target in new[] { DecoderTarget.Gpu, DecoderTarget.Portable })
        {
            var fields = Enumerable.Range(1, 15).Select(i => new ANDCField("k" + i, (FieldType)i, 256)).ToArray();
            for (int i = 2; i <= 5; i++)
            {
                var f = fields[i];
                f.policy = CompressionPolicy.ErrorBounded;
                f.minimum = -2;
                f.maximum = 2;
                f.tolerance = i == 5 ? 0.3f : 0.002f;
                fields[i] = f;
                fields[i + 8] = new ANDCField(f.key + "a", f.type + 8, 256)
                {
                    policy = f.policy, minimum = f.minimum, maximum = f.maximum, tolerance = f.tolerance
                };
            }
            var schema = new ANDCSchema(target, fields);
            var src = new ANDCFrame(schema);
            var dst = new ANDCFrame(schema);
            var codec = new ANDCStream(schema);
            var material = new Material(shader);
            var layout = ANDCShaderLayout.Create(schema);
            material.SetTexture("_ANDCSchema", layout);
            var bytes = new byte[(schema.MaxPacketSize + 3) & ~3];
            var tex = new Texture2D(bytes.Length / 4, 1, TextureFormat.RGBA32, false, true);
            material.SetTexture("_ANDCPacket", tex);
            var rt = RenderTexture.GetTemporary(256, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Vector4[] Read(int field)
            {
                material.SetInteger("_Field", field);
                Graphics.Blit(null, rt, material);
                var request = AsyncGPUReadback.Request(rt, 0);
                request.WaitForCompletion();
                if (request.hasError) throw new Exception("ANDC GPU readback");
                return request.GetData<Vector4>().ToArray();
            }
            var indices = Enumerable.Range(0, 97);
            src.TrySet(0, true);
            src.TrySet(1, -18891);
            src.TrySet(2, -0.92f);
            src.TrySet(3, Vector2.left);
            src.TrySet(4, Vector3.forward);
            src.TrySet(5, Quaternion.Euler(10, 20, 30));
            src.TrySetString(6, "a\uD83D\uDC41\uFE0F\u65E5");
            src.TrySetArray(7, indices.Select(i => (byte)(i % 3)).ToArray());
            src.TrySetArray(8, indices.Select(i => i % 3 == 0).ToArray());
            src.TrySetArray(9, indices.Select(i => i - 51).ToArray());
            src.TrySetArray(10, indices.Select(i => Mathf.Sin(i)).ToArray());
            src.TrySetArray(11, indices.Select(i => i == 70 || i == 12 ? Vector2.one : Vector2.zero).ToArray());
            src.TrySetArray(12, indices.Select(i => Vector3.up * 3.25f).ToArray());
            src.TrySetArray(13, indices.Select(i => Quaternion.Euler(i * 11, i * 4, i * 53)).ToArray());
            src.TrySetStrings(14, new[] { "", "abc", "\uD55C\u65E5" });
            int samples = 0;
            for (int k = 0; k < 3; k++)
            {
                if (k == 1)
                {
                    src.Remove(0);
                    src.Remove(7);
                    src.TrySet(2, 222f);
                    src.TrySetArray(12, indices.Select(i => new Vector3(i, -i, 123)).ToArray());
                }
                if (k == 2)
                {
                    src.Remove(2);
                    src.TrySetArray(12, indices.Select(i => new Vector3(Mathf.Sin(i), 0.2f, -1.8f)).ToArray());
                    src.TrySetArray(11, indices.Select(i => new Vector2(Mathf.Sin(i), Mathf.Cos(i))).ToArray());
                }
                if (!codec.TryEncode(src, bytes, out int size) || !codec.TryDecode(bytes, size, dst))
                    throw new Exception("ANDC GPU packet");
                tex.LoadRawTextureData(bytes);
                tex.Apply(false);
                if (Read(-1)[0].x != 1) throw new Exception("GPU CRC");
                for (int i = 0; i < fields.Length; i++)
                {
                    Vector4[] result = Read(i);
                    if (k == 0 && !src.Has(i)) throw new Exception("Missing probe input " + i);
                    var b = dst.Bytes(i);
                    int type = i >= 8 ? i - 8 : i;
                    int stride = type >= 1 && type <= 5 ? 4 * Math.Max(1, type - 1) : 1;
                    for (int j = 0; j < result.Length; j++)
                    {
                        Vector4 expected = default;
                        int pos = stride * j;
                        if (pos < b.Length)
                        {
                            if (stride == 1) expected.x = b[pos];
                            else if (type == 1) expected.x = BitConverter.ToInt32(b.Slice(pos, 4));
                            else
                                for (int a = 0; a < stride / 4; a++)
                                    expected[a] = BitConverter.ToSingle(b.Slice(pos + a * 4, 4));
                            samples++;
                        }
                        if (!((result[j] - expected).magnitude < 0.00001f))
                            throw new Exception($"Field {i} [{j}] case {k}: {result[j]} expected {expected}");
                    }
                }
                bytes[size - 1] ^= 1;
                tex.LoadRawTextureData(bytes);
                tex.Apply(false);
                if (Read(-1)[0].x != 0) throw new Exception("Accepted damaged checksum");
                bytes[14] = (byte)((bytes[14] & 0xc0) | 12);
                BoundedProbe.Seal(bytes, size);
                tex.LoadRawTextureData(bytes);
                tex.Apply(false);
                if (codec.TryDecode(bytes, size, dst) || Read(-1)[0].x != 0)
                    throw new Exception("Accepted reduced precision on a non-adjustable schema");
            }
            var adjustable = new ANDCSchema(target, new ANDCField("value", FieldType.Float32)
            {
                policy = CompressionPolicy.FixedBudget, bits = 16
            });
            var budgetLayout = ANDCShaderLayout.Create(adjustable);
            material.SetTexture("_ANDCSchema", budgetLayout);
            var budgetCodec = new ANDCStream(adjustable);
            var budgetFrame = new ANDCFrame(adjustable);
            if (!budgetFrame.TrySet(0, 0.75f) ||
                !budgetCodec.TryEncode(budgetFrame, bytes, 0, adjustable.MinPacketSize, out int length) ||
                (bytes[14] & 63) >= 16 || !budgetCodec.TryDecode(bytes, length, budgetFrame) ||
                !budgetFrame.TryGet(0, out float decoded))
                throw new Exception("Expected a reduced precision packet");
            tex.LoadRawTextureData(bytes);
            tex.Apply(false);
            if (Read(-1)[0].x != 1 || Math.Abs(Read(0)[0].x - decoded) > 1e-6f)
                throw new Exception("Rejected valid reduced precision packet");
            Object.DestroyImmediate(budgetLayout);
            RenderTexture.ReleaseTemporary(rt);
            Object.DestroyImmediate(layout);
            Object.DestroyImmediate(tex);
            Object.DestroyImmediate(material);
            Debug.Log($"ANDC GPU PASS target={target} elements={samples}");
        }
    }
}
