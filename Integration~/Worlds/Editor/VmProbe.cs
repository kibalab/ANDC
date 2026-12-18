using System;
using System.Linq;
using K13A.TNMC;
using K13A.TSMP.TNMC;
using K13A.TSMP.TNMC.Editor;
using UdonSharpEditor;
using System.Reflection;
using UdonSharp;
using UdonSharp.Compiler;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.Udon;
using VRC.Udon.Common.Interfaces;
using VRC.Udon.Editor;

public static class VmProbe
{
    private const string Source = "Packages/com.kibalab.tsmp.tnmc/Runtime/TSMPNetworkTNMC.asset";
    private const string Cue = "Assets/TNMCCue.asset";
    private const string Key = "TNMC.VmProbe";
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        if (!AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(Cue))
        {
            var script = ScriptableObject.CreateInstance<UdonSharpProgramAsset>();
            script.sourceCsScript = AssetDatabase.LoadAssetAtPath<MonoScript>("Assets/TNMCCue.cs");
            AssetDatabase.CreateAsset(script, Cue);
        }
        Compile();
        bool proxyError = false;
        Application.LogCallback log = (msg, stack, type) =>
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) proxyError = true;
        };
        Application.logMessageReceived += log;
        var proxy = new GameObject("Profile Bake").AddUdonSharpComponent<TNMCCue>();
        var inspector = Editor.CreateEditor(proxy);
        var editorType = inspector.GetType();
        if (editorType.Name == "UdonSharpBehaviourOverrideEditor")
        {
            var registry = editorType.Assembly.GetType("UdonSharpEditor.UdonSharpCustomEditorManager", true);
            editorType = (Type)registry.GetMethod("GetInspectorEditorType").Invoke(null, new object[] { typeof(TNMCCue) });
        }
        if (editorType != typeof(TSMPNetworkTNMCEditor)) throw new Exception("Missing derived inspector " + editorType);
        UnityEngine.Object.DestroyImmediate(inspector);
        const string testPath = "Assets/TestProfile.asset";
        var profile = AssetDatabase.LoadAssetAtPath<TNMCProfile>(testPath);
        if (!profile)
        {
            profile = ScriptableObject.CreateInstance<TNMCProfile>();
            AssetDatabase.CreateAsset(profile, testPath);
        }
        string guid = AssetDatabase.AssetPathToGUID(testPath);
        proxy.portableProfileGuid = guid;
        PortablePreparation.BakeAll();
        proxy.portableLayout = null;
        UdonSharpEditorUtility.CopyUdonToProxy(proxy);
        Application.logMessageReceived -= log;
        if (proxyError || proxy.portableProfileGuid != guid || proxy.portableLayout == null ||
            !PortableLayout.Bake(profile.CreateSchema()).SequenceEqual(proxy.portableLayout))
            throw new Exception("Udon proxy data did not survive serialization");
        UnityEngine.Object.DestroyImmediate(proxy.gameObject);
        Debug.Log("TNMC VM proxy PASS");
        SessionState.SetBool(Key, true);
        Attach();
        EditorApplication.isPlaying = true;
    }

    private static void Compile()
    {
        bool failed = false;
        Application.LogCallback log = (msg, stack, type) =>
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) failed = true;
        };
        Application.logMessageReceived += log;
        try { UdonSharpCompilerV1.CompileSync(new UdonSharpCompileOptions { IsEditorBuild = false }); }
        finally { Application.logMessageReceived -= log; }
        if (failed) throw new Exception("Udon client compile failed");
    }

    [InitializeOnLoadMethod]
    private static void Attach()
    {
        if (!SessionState.GetBool(Key, false)) return;
        EditorApplication.playModeStateChanged -= OnState;
        EditorApplication.playModeStateChanged += OnState;
    }

    private static void OnState(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode) return;
        EditorApplication.playModeStateChanged -= OnState;
        SessionState.SetBool(Key, false);
        EditorApplication.delayCall += () =>
        {
            try
            {
                Compile();
                Verify(Source);
                Verify(Cue);
                EditorApplication.Exit(0);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                EditorApplication.Exit(1);
            }
        };
    }

    private static void Verify(string path)
    {
        var asset = AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(path);
        var program = asset.SerializedProgramAsset.RetrieveProgram();
        if (program == null || program.ByteCode.Length == 0) throw new Exception("Missing bytecode");
        var vm = UdonEditorManager.Instance.ConstructUdonVM();
        vm.LoadProgram(program);
        var backing = new GameObject("VM").AddComponent<UdonBehaviour>();
        var type = typeof(UdonBehaviour);
        if (!(bool)type.GetMethod("ResolveUdonHeapReferences", Private).Invoke(backing, new object[] { program.SymbolTable, program.Heap }))
            throw new Exception("Unresolved heap references");
        type.GetField("_program", Private).SetValue(backing, program);
        type.GetField("_udonVM", Private).SetValue(backing, vm);
        type.GetField("_udonManager", Private).SetValue(backing, UdonManager.Instance);
        void Set<T>(string key, T val) => program.Heap.SetHeapVariable(program.SymbolTable.GetAddressFromSymbol(key), val, typeof(T));
        T Get<T>(string key) => (T)program.Heap.GetHeapVariable(program.SymbolTable.GetAddressFromSymbol(key));
        void Call(string key)
        {
            vm.SetProgramCounter(program.EntryPoints.GetAddressFromSymbol(key));
            if (vm.Interpret() != 0) throw new Exception("VM execution failed: " + key);
        }
        if (path == Cue)
        {
            var one = new TNMCSchema(DecoderTarget.Portable, new TNMCField("cue", FieldType.Int32));
            Set("portableLayout", PortableLayout.Bake(one));
            Set("transmit", true);
            Set("receive", true);
            Set("cue", -178);
            Call("TSMPBeforeEncode");
            var sent = Get<byte[]>("outgoing");
            if (sent == null || sent.Length != 24) throw new Exception("Sample publish failed");
            Set("incoming", sent);
            Call("OnTSMPVariableReceived");
            if (Get<int>("receivedCue") != -178) throw new Exception("Sample receive failed");
            Debug.Log("TNMC VM sample PASS");
            UnityEngine.Object.DestroyImmediate(backing.gameObject);
            return;
        }
        var schema = new TNMCSchema(DecoderTarget.Portable,
            new TNMCField("enable", FieldType.Bool), new TNMCField("index", FieldType.Int32),
            new TNMCField("rot", FieldType.Quaternion) { policy = CompressionPolicy.ErrorBounded, tolerance = 0.2f },
            new TNMCField("cue", FieldType.UTF8String, 128), new TNMCField("lamp", FieldType.Float32Array, 32)
                { policy = CompressionPolicy.ErrorBounded, tolerance = 0.002f },
            new TNMCField("range", FieldType.Int32Array, 32), new TNMCField("identical", FieldType.RawBytes, 32),
            new TNMCField("palette", FieldType.RawBytes, 32), new TNMCField("optional", FieldType.Vector3));
        var frame = new TNMCFrame(schema);
        var stream = new TNMCStream(schema);
        frame.TrySet(0, true);
        frame.TrySet(1, -123456);
        frame.TrySet(2, Quaternion.Euler(120, -36, 48));
        frame.TrySetString(3, "a\uD83D\uDC41\uFE0F\uAC00");
        frame.TrySetArray(4, Enumerable.Range(0, 32).Select(i => i / 31f).ToArray());
        frame.TrySetArray(5, Enumerable.Range(-19, 32).ToArray());
        frame.TrySetArray(6, Enumerable.Repeat((byte)229, 32).ToArray());
        frame.TrySetArray(7, Enumerable.Range(0, 32).Select(i => (byte)(i % 3)).ToArray());
        byte[] packet = new byte[schema.MaxPacketSize];
        if (!stream.TryEncode(frame, packet, out int written)) throw new Exception("Setup encode failed");
        Array.Resize(ref packet, written);
        var expected = new TNMCFrame(schema);
        if (!stream.TryDecode(packet, written, expected)) throw new Exception("Setup decode failed");
        Set("portableLayout", PortableLayout.Bake(schema));
        Set("incoming", packet);
        Set("receive", true);
        Call("OnTSMPVariableReceived");
        if (Get<int>("receivedPackets") != 1) throw new Exception("Packet callback failed");
        var bytes = Get<byte[]>("readData");
        var lengths = Get<int[]>("readLengths");
        for (int i = 0; i < schema.Count; i++)
        {
            if ((lengths[i] >= 0) != expected.Has(i)) throw new Exception("Presence: " + i);
            if (!expected.Has(i)) continue;
            Compare(schema[i], expected.Bytes(i), bytes.AsSpan(schema.FieldOffset(i), lengths[i]));
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 128; i++) Call("OnTSMPVariableReceived");
        clock.Stop();
        Debug.Log("TNMC VM decode ms=" + clock.Elapsed.TotalMilliseconds / 128 + " packet=" + written);
        packet[20] ^= 1;
        Call("OnTSMPVariableReceived");
        if (Get<int>("invalidPackets") != 1 || Get<int>("receivedPackets") != 129 ||
            !ReferenceEquals(bytes, Get<byte[]>("readData"))) throw new Exception("VM CRC failure");
        packet[20] ^= 1;
        Set("transmit", true);
        Set("precisionCap", 24);
        Call("BeginPortable");
        for (int i = 0; i < schema.Count; i++)
        {
            if (!frame.Has(i)) continue;
            frame.Bytes(i).CopyTo(Get<byte[]>("writeData").AsSpan(schema.FieldOffset(i)));
            Get<int[]>("writeLengths")[i] = frame.Bytes(i).Length;
        }
        Call("PublishPortable");
        var outgoing = Get<byte[]>("outgoing");
        var actual = new TNMCFrame(schema);
        if (!Get<bool>("publishSucceeded") || !stream.TryDecode(outgoing, outgoing.Length, actual))
            throw new Exception("Udon packet rejected");
        for (int i = 0; i < schema.Count; i++)
            Compare(schema[i], expected.Bytes(i), actual.Bytes(i));
        clock.Restart();
        for (int i = 0; i < 128; i++) Call("PublishPortable");
        clock.Stop();
        Debug.Log("TNMC VM encode ms=" + clock.Elapsed.TotalMilliseconds / 128 + " packet=" + outgoing.Length);
        var all = new TNMCSchema(DecoderTarget.Portable, Enumerable.Range(1, 15).Select(i =>
            new TNMCField("type" + i, (FieldType)i, 80)).ToArray());
        var exact = new TNMCFrame(all);
        exact.TrySet(0, true);
        exact.TrySet(1, int.MinValue);
        exact.TrySet(2, BitConverter.Int32BitsToSingle(0x7FC00555));
        exact.TrySet(3, Vector2.negativeInfinity);
        exact.TrySet(4, new Vector3(5f, -1f, -0f));
        exact.TrySet(5, Quaternion.Euler(48f, -39f, 89f));
        exact.TrySetString(6, "");
        exact.TrySetArray(7, new byte[] { 128, 240, 0, 255 });
        exact.TrySetArray(8, new[] {true, false, false, true, true, false, true, false, true});
        exact.TrySetArray(9, new[] {int.MinValue, int.MaxValue, -1});
        exact.TrySetArray(10, new[] {0.1f, float.NaN, -99f});
        exact.TrySetArray(11, new[] {Vector2.right, Vector2.left});
        exact.TrySetArray(12, new[] {Vector3.left, Vector3.down});
        exact.TrySetArray(13, new[] {Quaternion.identity, Quaternion.identity});
        exact.TrySetStrings(14, new[] {"", "\uD83D\uDC41\uFE0F", "test"});
        var exactStream = new TNMCStream(all);
        var full = new byte[all.MaxPacketSize];
        if (!exactStream.TryEncode(exact, full, out int size)) throw new Exception("All types");
        Array.Resize(ref full, size);
        Set("portableLayout", PortableLayout.Bake(all));
        Set("incoming", full);
        Call("OnTSMPVariableReceived");
        Call("BeginPortable");
        for (int i = 0; i < all.Count; i++)
        {
            if (!exact.Has(i)) throw new Exception("Missing fixture field " + i);
            int n = Get<int[]>("readLengths")[i];
            Compare(all[i], exact.Bytes(i), Get<byte[]>("readData").AsSpan(all.FieldOffset(i), n));
            exact.Bytes(i).CopyTo(Get<byte[]>("writeData").AsSpan(all.FieldOffset(i)));
            Get<int[]>("writeLengths")[i] = exact.Bytes(i).Length;
        }
        Call("PublishPortable");
        var result = Get<byte[]>("outgoing");
        var restored = new TNMCFrame(all);
        if (!Get<bool>("publishSucceeded") || !exactStream.TryDecode(result, result.Length, restored))
            throw new Exception("Failed exact VM send");
        for (int i = 0; i < all.Count; i++) Compare(all[i], exact.Bytes(i), restored.Bytes(i));
        Debug.Log("TNMC VM exact types=15 bytes=" + result.Length);
        Call("ResetReceiveState");
        if (Get<int>("receivedPackets") != 0) throw new Exception("Reset failed");
        var compact = TNMCSchema.Compact(DecoderTarget.Gpu, 0, new TNMCField("visible", FieldType.Bool));
        var tiny = new TNMCFrame(compact);
        var message = new byte[compact.MaxPacketSize];
        tiny.TrySet(0, true);
        if (!new TNMCStream(compact).TryEncode(tiny, message, out int length) || length != 13)
            throw new Exception("Compact schema encode failed");
        Set("portableLayout", Array.Empty<int>());
        Set("compactEnvelope", new[] { unchecked((int)compact.Fingerprint), unchecked((int)(compact.Fingerprint >> 32)), 13, 13 });
        Set("incoming", message);
        Call("OnTSMPVariableReceived");
        message[8] ^= 1;
        Call("OnTSMPVariableReceived");
        if (Get<int>("receivedPackets") != 1 || Get<int>("invalidPackets") != 1)
            throw new Exception("Compact CRC or envelope check failed");
        Debug.Log("TNMC VM compact PASS");
        string fixture = System.Environment.GetEnvironmentVariable("TNMC_GPU_FIXTURE");
        if (!string.IsNullOrEmpty(fixture))
        {
            using var file = new System.IO.BinaryReader(System.IO.File.OpenRead(fixture));
            int width = file.ReadInt32(), height = file.ReadInt32();
            int joints = file.ReadInt32(), rows = file.ReadInt32(), stride = file.ReadInt32();
            var pixels = file.ReadBytes(checked(width * height * 16));
            int HashWord(int start) => (int)BitConverter.ToSingle(pixels, start) |
                ((int)BitConverter.ToSingle(pixels, start + 4) << 16);
            if (BitConverter.ToSingle(pixels, 24 * 16 + 4) != 2) throw new Exception("Expected compact/2");
            Set("compactEnvelope", new[] { HashWord(0), HashWord(8),
                (int)BitConverter.ToSingle(pixels, 24 * 16 + 12), (int)BitConverter.ToSingle(pixels, 24) });
            Call("ResetReceiveState");
            for (int i = 0; i < rows; i++)
            {
                int poseSize = file.ReadInt32();
                var pose = file.ReadBytes(poseSize);
                file.BaseStream.Position += stride - poseSize + joints * 16;
                Set("incoming", pose);
                Call("OnTSMPVariableReceived");
                pose[8] ^= 1;
                Call("OnTSMPVariableReceived");
                pose[0] ^= 1;
                Call("OnTSMPVariableReceived");
                Set("incoming", new byte[12]);
                Call("OnTSMPVariableReceived");
            }
            if (Get<int>("receivedPackets") != rows || Get<int>("invalidPackets") != rows * 3)
                throw new Exception("Compact/2 VM envelope mismatch");
            Debug.Log("TNMC VM bounded PASS frames=" + rows);
        }
        Debug.Log("TNMC VM PASS client bytes=" + program.ByteCode.Length);
        UnityEngine.Object.DestroyImmediate(backing.gameObject);
    }

    private static void Compare(TNMCField field, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        if (actual.Length != expected.Length) throw new Exception("Wrong size " + field.key);
        if (expected.SequenceEqual(actual)) return;
        if (field.policy == CompressionPolicy.Lossless) throw new Exception("Lossless mismatch: " + field.key);
        for (int j = 0; j < actual.Length; j += 4)
        {
            float error = Mathf.Abs(BitConverter.ToSingle(expected.Slice(j)) - BitConverter.ToSingle(actual.Slice(j)));
            if (!(error <= 0.000001f)) throw new Exception("Lossy mismatch: " + field.key + " delta=" + error);
        }
    }
}
