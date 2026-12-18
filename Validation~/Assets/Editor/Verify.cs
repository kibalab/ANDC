using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using K13A.ANDC;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class Verify
{
    private static void Check(bool pass, string name)
    {
        if (!pass) throw new InvalidOperationException("ANDC failure: " + name);
    }

    public static void Run()
    {
        Profiles();
        DataProbe.Run();
        GpuProbe.Run(Shader.Find("ANDC/Read Field"));
        var shader = Shader.Find("ANDC/Decode Pose");
        Check(shader && shader.isSupported, "decoder shader");
        var material = new Material(shader);
        ShaderUtil.CompilePass(material, 0, true);
        foreach (var error in ShaderUtil.GetShaderMessages(shader)) Debug.Log(error.message);
        Check(!ShaderUtil.ShaderHasError(shader), "shader compilation");
        var models = AssetDatabase.FindAssets("t:ANDCModel", new[] { "Assets/Generated" })
            .Select(id => AssetDatabase.LoadAssetAtPath<ANDCModel>(AssetDatabase.GUIDToAssetPath(id)))
            .OrderBy(m => m.PacketSize).ToArray();
        Check(models.Length > 0, "no trained models");
        foreach (var model in models)
        {
            RunModel(model, material, "test");
            if (File.Exists("Results/holdout.andcposes")) RunModel(model, material, "holdout");
        }
        Object.DestroyImmediate(material);
        Debug.Log("ANDC PASS: " + SystemInfo.graphicsDeviceType + " " + SystemInfo.graphicsDeviceName);
    }

    private sealed class FieldOwner : ScriptableObject
    {
        public ANDCField data = new ANDCField("samples", FieldType.Float32Array, 8)
        {
            policy = CompressionPolicy.ErrorBounded
        };
    }

    public static void Profiles()
    {
        var owner = ScriptableObject.CreateInstance<FieldOwner>();
        var profile = ScriptableObject.CreateInstance<ANDCProfile>();
        try
        {
            using var custom = new SerializedObject(owner);
            var data = custom.FindProperty("data");
            data.isExpanded = true;
            Check(EditorGUI.GetPropertyHeight(data, true) > EditorGUIUtility.singleLineHeight, "custom field owner");
            var model = AssetDatabase.LoadAssetAtPath<ANDCVectorModel>("Assets/Generated/Lights.andc");
            Check(model, "vector model fixture");
            using var settings = new SerializedObject(profile);
            var field = settings.FindProperty("fields").GetArrayElementAtIndex(0);
            var target = settings.FindProperty("target");
            field.FindPropertyRelative("type").intValue = (int)FieldType.Float32Array;
            field.FindPropertyRelative("capacity").intValue = model.InputBytes / sizeof(float);
            field.FindPropertyRelative("policy").intValue = (int)CompressionPolicy.ErrorBounded;
            field.FindPropertyRelative("metric").intValue = (int)ErrorMetric.Relative;
            field.FindPropertyRelative("model").objectReferenceValue = model;
            target.intValue = (int)DecoderTarget.Gpu;
            settings.ApplyModifiedPropertiesWithoutUndo();
            var original = profile.CreateSchema();
            foreach (bool expanded in new[] { false, true })
            {
                field.isExpanded = expanded;
                target.intValue = (int)DecoderTarget.Portable;
                settings.ApplyModifiedPropertiesWithoutUndo();
                EditorGUI.GetPropertyHeight(field, true);
                var portable = profile.CreateSchema()[0];
                Check(!portable.model && portable.metric == ErrorMetric.Component, "portable settings");
                target.intValue = (int)DecoderTarget.Gpu;
                settings.ApplyModifiedPropertiesWithoutUndo();
                Check(profile.CreateSchema().Fingerprint == original.Fingerprint, "profile round trip");
            }
            field.FindPropertyRelative("type").intValue = (int)FieldType.Int32;
            settings.ApplyModifiedPropertiesWithoutUndo();
            Check(profile.CreateSchema()[0].policy == CompressionPolicy.Lossless, "inactive policy");
            Check(field.FindPropertyRelative("model").objectReferenceValue == model, "retained model");
            Debug.Log("ANDC profiles PASS");
        }
        finally
        {
            Object.DestroyImmediate(profile);
            Object.DestroyImmediate(owner);
        }
    }

    private static float Angle(Quaternion a, Quaternion b)
    {
        Quaternion d = Quaternion.Inverse(a) * b;
        return 2f * Mathf.Rad2Deg * Mathf.Atan2(new Vector3(d.x, d.y, d.z).magnitude, Mathf.Abs(d.w));
    }

    private static void RunModel(ANDCModel model, Material mat, string dataset)
    {
        using var reader = new BinaryReader(File.OpenRead($"Results/{dataset}.andcposes"));
        Check(reader.ReadUInt32() == 0x50444e41 && reader.ReadInt32() == model.JointCount, "fixture layout");
        int n = model.JointCount;
        for (int i = 0; i < n; i++) Check(reader.ReadByte() == (int)model.Joint(i), "joint id");
        var encode = new ANDCCodec(model);
        var decode = new ANDCCodec(model);
        var pose = new Quaternion[n];
        var decoded = new Quaternion[n];
        var packet = new byte[model.PacketSize];
        var tex = new Texture2D(packet.Length / 4, 1, TextureFormat.RGBA32, false, true);
        var rt = RenderTexture.GetTemporary(n + 2, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        mat.SetTexture("_ANDCWeights", model.DecoderTexture);
        var errors = new List<float>();
        var rig = Object.Instantiate(Fixture.Rig).GetComponent<Animator>();
        rig.Rebind();
        var joints = Enumerable.Range(0, n).Select(i => rig.GetBoneTransform(model.Joint(i))).ToArray();
        var ends = new[] { HumanBodyBones.LeftHand, HumanBodyBones.RightHand, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot }
            .Select(rig.GetBoneTransform).ToArray();
        var points = new Vector3[ends.Length];
        var distances = new List<float>();
        var baseRotations = new Quaternion[n];
        var uncorrected = new byte[model.BasePacketSize];
        long totalBytes = 0;
        int minBytes = model.PacketSize, maxBytes = 0, corrections = 0;
        float uncorrectedMax = 0;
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
            Check(encode.TryEncode(pos, rot, pose, packet, out int length), "encode");
            Check(decode.TryDecode(packet, length, decoded, out var p, out var q), "decode");
            totalBytes += length;
            minBytes = Math.Min(minBytes, length);
            maxBytes = Math.Max(maxBytes, length);
            Array.Copy(packet, uncorrected, uncorrected.Length);
            if (model.FormatVersion == 2)
            {
                Check(length == model.BasePacketSize + packet[3] * 4, "adaptive length");
                corrections += packet[3];
                uncorrected[3] = 0;
            }
            Check(decode.TryDecode(uncorrected, baseRotations, out _, out _), "uncorrected decode");
            Check(p.Equals(pos) && Quaternion.Angle(q, rot) < 0.1f, "hips");
            for (int i = 0; i < n; i++) joints[i].localRotation = pose[i];
            for (int i = 0; i < ends.Length; i++) points[i] = ends[i].position;
            for (int i = 0; i < n; i++) joints[i].localRotation = decoded[i];
            for (int i = 0; i < ends.Length; i++) distances.Add(1000 * Vector3.Distance(ends[i].position, points[i]));
            for (int i = 0; i < n; i++)
            {
                float error = Angle(pose[i], decoded[i]);
                float original = Angle(pose[i], baseRotations[i]);
                Check(error <= original + 0.001f, "correction increased error");
                uncorrectedMax = Mathf.Max(uncorrectedMax, original);
                errors.Add(error);
            }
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
        invalid[ANDCCodec.PrefixSize] = 0;
        Check(!decode.TryDecode(invalid, decoded, out _, out _), "invalid latent");
        invalid = (byte[])packet.Clone();
        Array.Copy(BitConverter.GetBytes(float.NaN), 0, invalid, 12, 4);
        Check(!decode.TryDecode(invalid, decoded, out _, out _), "invalid position");
        Check(snapshot.SequenceEqual(decoded), "partial decode");
        Check(!encode.TryEncode(Vector3.zero, default, pose, packet), "invalid rotation");
        Check(decode.TryDecode(packet, decoded, out _, out _) && snapshot.SequenceEqual(decoded), "independent pose");
        if (model.MaxCorrections > 0 && dataset == "test")
            CheckCorrections(model, pose, tex, rt, mat);
        RunRig(model, pose, packet);
        Object.DestroyImmediate(rig.gameObject);
        RenderTexture.ReleaseTemporary(rt);
        Object.DestroyImmediate(tex);
        int rawBytes = sizeof(float) * (4 * (n + 1) + 3);
        double Saved(double bytes) => 100 * (1 - bytes / rawBytes);
        string label = $"{model.name} data={dataset}";
        Debug.Log($"ANDC size={label} raw={rawBytes} minBytes={minBytes} totalBytes={totalBytes} maxBytes={maxBytes} " +
            $"minSavedPct={Saved(maxBytes):F3} avgSavedPct={Saved((double)totalBytes / count):F3} maxSavedPct={Saved(minBytes):F3}");
        LogExceedance(label, "deg", errors, n, 1, 3, 5);
        LogExceedance(label, "mm", distances, ends.Length, 10, 30, 50);
        errors.Sort();
        distances.Sort();
        Debug.Log($"ANDC reach={model.name} data={dataset} mm={distances.Average():F2} p95={distances[(int)(distances.Count*0.95f)]:F2} max={distances.Last():F2}");
        Debug.Log($"ANDC model={model.name} data={dataset} joints={n} packet={packet.Length} frames={count} avgBytes={(double)totalBytes/count:F2} corrections={corrections} mean={errors.Average():F3} p95={errors[(int)(errors.Count*0.95f)]:F3} max={errors.Last():F3} baseMax={uncorrectedMax:F3} gpu={gpu} delta={worst:E3}");
    }

    private static void LogExceedance(string label, string unit, List<float> errors, int perFrame, params int[] limits)
    {
        int frames = errors.Count / perFrame;
        foreach (int limit in limits)
        {
            int exceeded = 0, affected = 0;
            int min = perFrame, max = 0;
            for (int start = 0; start < errors.Count; start += perFrame)
            {
                int hits = 0;
                for (int i = start; i < start + perFrame; i++)
                    if (errors[i] > limit) hits++;
                min = Math.Min(min, hits);
                max = Math.Max(max, hits);
                exceeded += hits;
                if (hits > 0) affected++;
            }
            Debug.Log($"ANDC exceed={label} limit={limit}{unit} samples={exceeded}/{errors.Count} " +
                $"minHits={min} maxHits={max} perFrame={perFrame} samplePct={100.0 * exceeded / errors.Count:F4} " +
                $"frames={affected}/{frames} framePct={100.0 * affected / frames:F4}");
        }
    }

    private static void CheckCorrections(ANDCModel model, Quaternion[] pose, Texture2D tex, RenderTexture rt, Material mat)
    {
        var codec = new ANDCCodec(model) { CorrectionThresholdDegrees = 0 };
        var packet = new byte[model.PacketSize];
        var output = new Quaternion[pose.Length];
        int start = model.BasePacketSize;
        void Reject(byte[] invalid, string label)
        {
            var snapshot = (Quaternion[])output.Clone();
            Check(!codec.TryDecode(invalid, output, out _, out _) && snapshot.SequenceEqual(output), label);
            Check(ReadGpu(tex, invalid, rt, mat).All(v => v == Vector4.zero), "GPU " + label);
        }
        Check(codec.TryEncode(Vector3.zero, Quaternion.identity, pose, packet, out int size)
            && size == model.PacketSize, "full correction list");
        Check(codec.TryDecode(packet, output, out _, out _), "full packet");
        Check(!codec.TryDecode(packet, size - 4, output, out _, out _), "truncated correction");
        var bad = (byte[])packet.Clone();
        bad[3]++;
        Reject(bad, "too many corrections");
        bad = (byte[])packet.Clone();
        bad[start] = 63;
        Reject(bad, "invalid joint");
        bad = (byte[])packet.Clone();
        bad[start + 2] = 0;
        Reject(bad, "invalid coefficient");
        if (model.MaxCorrections > 1)
        {
            bad = (byte[])packet.Clone();
            bad[start + 4] = bad[start];
            Reject(bad, "duplicate correction");
        }
        codec.CorrectionThresholdDegrees = 180;
        Check(codec.TryEncode(Vector3.zero, Quaternion.identity, pose, packet, out size)
            && size == start && packet[3] == 0, "no corrections");
        var compact = packet.Take(size).ToArray();
        Check(codec.TryDecode(packet, output, out _, out _), "padded CPU packet");
        var expected = (Quaternion[])output.Clone();
        Check(codec.TryDecode(compact, output, out _, out _) && expected.SequenceEqual(output), "compact CPU packet");
        var small = new Texture2D(size / 4, 1, TextureFormat.RGBA32, false, true);
        var full = ReadGpu(tex, packet, rt, mat);
        Check(full[0].w == 1 && full.SequenceEqual(ReadGpu(small, compact, rt, mat)), "compact GPU packet");
        Object.DestroyImmediate(small);
        packet[start] = 1;
        Reject(packet, "nonzero tail");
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

    private static void RunRig(ANDCModel model, Quaternion[] joints, byte[] packet)
    {
        var a = Object.Instantiate(Fixture.Rig).AddComponent<ANDCHumanoid>();
        var b = Object.Instantiate(Fixture.Rig).AddComponent<ANDCHumanoid>();
        a.Model = b.Model = model;
        var source = a.GetComponent<Animator>();
        var target = b.GetComponent<Animator>();
        source.Rebind();
        target.Rebind();
        Check(a.Bind() && b.Bind(), "binding");
        for (int i = 0; i < joints.Length; i++) source.GetBoneTransform(model.Joint(i)).localRotation = joints[i];
        source.GetBoneTransform(HumanBodyBones.Hips).localPosition = new Vector3(1, 2, 3);
        Check(a.TryEncode(packet) && b.TryApply(packet), "animator loopback");
        Check(new ANDCCodec(model).TryDecode(packet, joints, out var pos, out _), "rig decode");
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
