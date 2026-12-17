using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using K13A.TNMC;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class Verify
{
    private static void Check(bool pass, string name)
    {
        if (!pass) throw new InvalidOperationException("TNMC failure: " + name);
    }

    public static void Run()
    {
        var shader = Shader.Find("TNMC/Decode Pose");
        Check(shader && shader.isSupported, "decoder shader");
        var material = new Material(shader);
        ShaderUtil.CompilePass(material, 0, true);
        foreach (var error in ShaderUtil.GetShaderMessages(shader)) Debug.Log(error.message);
        Check(!ShaderUtil.ShaderHasError(shader), "shader compilation");
        var models = AssetDatabase.FindAssets("t:TNMCModel", new[] { "Assets/Generated" })
            .Select(id => AssetDatabase.LoadAssetAtPath<TNMCModel>(AssetDatabase.GUIDToAssetPath(id)))
            .OrderBy(m => m.PacketSize).ToArray();
        Check(models.Length > 0, "no trained models");
        foreach (var model in models) RunModel(model, material);
        Object.DestroyImmediate(material);
        Debug.Log("TNMC PASS: " + SystemInfo.graphicsDeviceType + " " + SystemInfo.graphicsDeviceName);
    }

    private static void RunModel(TNMCModel model, Material mat)
    {
        using var reader = new BinaryReader(File.OpenRead("Results/test.tnposes"));
        Check(reader.ReadUInt32() == 0x31504E54 && reader.ReadInt32() == model.JointCount, "fixture layout");
        int n = model.JointCount;
        for (int i = 0; i < n; i++) Check(reader.ReadByte() == (int)model.Joint(i), "joint id");
        var encode = new TNMCCodec(model);
        var decode = new TNMCCodec(model);
        var pose = new Quaternion[n];
        var decoded = new Quaternion[n];
        var packet = new byte[model.PacketSize];
        var tex = new Texture2D(packet.Length / 4, 1, TextureFormat.RGBA32, false, true);
        var rt = RenderTexture.GetTemporary(n + 2, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        mat.SetTexture("_TNMCWeights", model.DecoderTexture);
        var errors = new List<float>();
        int count = 0, gpu = 0;
        float worst = 0;
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            for (int i = 0; i < n; i++)
            {
                pose[i] = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }
            var pos = new Vector3(-2.125f, 1.375f, count * 0.125f);
            var rot = Quaternion.Euler(-89f, 180f + count, 23f);
            Check(encode.TryEncode(pos, rot, pose, packet), "encode");
            Check(decode.TryDecode(packet, decoded, out var p, out var q), "decode");
            Check(p.Equals(pos) && Quaternion.Angle(q, rot) < 0.1f, "hips");
            for (int i = 0; i < n; i++) errors.Add(Quaternion.Angle(pose[i], decoded[i]));
            if (count % 41 == 0)
            {
                var results = ReadGpu(tex, packet, rt, mat);
                Check(results[0].Equals(new Vector4(p.x, p.y, p.z, 1)), "GPU position");
                for (int i = 1; i < n + 2; i++)
                {
                    var v = results[i];
                    var source = i == 1 ? q : decoded[i - 2];
                    var expected = new Vector4(source.x, source.y, source.z, source.w);
                    worst = Mathf.Max(worst, Mathf.Min((v - expected).magnitude, (v + expected).magnitude));
                }
                gpu++;
            }
            count++;
        }
        Check(gpu > 0 && worst < 0.0001f, "GPU quaternion delta " + worst);
        var snapshot = (Quaternion[])decoded.Clone();
        var flipped = pose.Select(q => new Quaternion(-q.x, -q.y, -q.z, -q.w)).ToArray();
        var flippedPacket = new byte[model.PacketSize];
        var last = Quaternion.Euler(-89f, 179f + count, 23f);
        Check(encode.TryEncode(new Vector3(-2.125f, 1.375f, (count-1) * 0.125f),
            new Quaternion(-last.x, -last.y, -last.z, -last.w), flipped, flippedPacket)
            && packet.SequenceEqual(flippedPacket), "opposite quaternion signs");
        Check(!decode.TryDecode(new byte[packet.Length - 1], decoded, out _, out _), "truncated packet");
        var invalid = (byte[])packet.Clone();
        invalid[5] ^= 1;
        Check(!decode.TryDecode(invalid, decoded, out _, out _), "different model");
        Check(ReadGpu(tex, invalid, rt, mat).All(v => v == Vector4.zero), "GPU model mismatch");
        invalid = (byte[])packet.Clone();
        invalid[packet.Length - 1] = 0;
        Check(!decode.TryDecode(invalid, decoded, out _, out _), "invalid latent");
        invalid = (byte[])packet.Clone();
        Array.Copy(BitConverter.GetBytes(float.NaN), 0, invalid, 12, 4);
        Check(!decode.TryDecode(invalid, decoded, out _, out _), "invalid position");
        Check(snapshot.SequenceEqual(decoded), "partial decode");
        Check(!encode.TryEncode(Vector3.zero, default, pose, packet), "invalid rotation");
        Check(decode.TryDecode(packet, decoded, out _, out _) && snapshot.SequenceEqual(decoded), "independent pose");
        RunRig(model, pose, packet);
        RenderTexture.ReleaseTemporary(rt);
        Object.DestroyImmediate(tex);
        errors.Sort();
        Debug.Log($"TNMC model={model.name} joints={n} packet={packet.Length} frames={count} mean={errors.Average():F3} p95={errors[(int)(errors.Count*0.95f)]:F3} max={errors.Last():F3} gpu={gpu} delta={worst:E3}");
    }

    private static Vector4[] ReadGpu(Texture2D input, byte[] packet, RenderTexture rt, Material mat)
    {
        input.LoadRawTextureData(packet);
        input.Apply(false);
        Graphics.Blit(input, rt, mat);
        var request = AsyncGPUReadback.Request(rt, 0);
        request.WaitForCompletion();
        Check(!request.hasError, "readback");
        return request.GetData<Vector4>().ToArray();
    }

    private static void RunRig(TNMCModel model, Quaternion[] joints, byte[] packet)
    {
        var a = Object.Instantiate(Fixture.Rig).AddComponent<TNMCHumanoid>();
        var b = Object.Instantiate(Fixture.Rig).AddComponent<TNMCHumanoid>();
        a.Model = b.Model = model;
        var source = a.GetComponent<Animator>();
        var target = b.GetComponent<Animator>();
        source.Rebind();
        target.Rebind();
        Check(a.Bind() && b.Bind(), "binding");
        for (int i = 0; i < joints.Length; i++) source.GetBoneTransform(model.Joint(i)).localRotation = joints[i];
        source.GetBoneTransform(HumanBodyBones.Hips).localPosition = new Vector3(1, 2, 3);
        Check(a.TryEncode(packet) && b.TryApply(packet), "animator loopback");
        Check(new TNMCCodec(model).TryDecode(packet, joints, out var pos, out _), "rig decode");
        Check(target.GetBoneTransform(HumanBodyBones.Hips).localPosition == pos, "hips applied");
        for (int i = 0; i < joints.Length; i++)
            Check(Quaternion.Angle(joints[i], target.GetBoneTransform(model.Joint(i)).localRotation) < 0.1f, "bone applied");
        var hips = target.GetBoneTransform(HumanBodyBones.Hips);
        hips.localPosition = Vector3.zero;
        b.enabled = false;
        Check(!b.TryApply(packet) && hips.localPosition == Vector3.zero, "disabled receiver");
        b.enabled = true;
        packet[4] ^= 1;
        Check(!b.TryApply(packet) && hips.localPosition == Vector3.zero, "bad packet on rig");
        Object.DestroyImmediate(a.gameObject);
        Object.DestroyImmediate(b.gameObject);
    }
}
