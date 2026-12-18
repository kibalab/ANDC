using System;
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
    private const string Key = "TNMC.VmProbe";
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        Compile();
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
                Verify();
                EditorApplication.Exit(0);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                EditorApplication.Exit(1);
            }
        };
    }

    private static void Verify()
    {
        var asset = AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(Source);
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
        Set("incoming", new byte[20]);
        Set("receive", true);
        Call("OnTSMPVariableReceived");
        if (Get<int>("receivedPackets") != 1) throw new Exception("Packet callback failed");
        Call("ResetReceiveState");
        if (Get<int>("receivedPackets") != 0) throw new Exception("Reset failed");
        Debug.Log("TNMC VM PASS client bytes=" + program.ByteCode.Length);
        UnityEngine.Object.DestroyImmediate(backing.gameObject);
    }
}
