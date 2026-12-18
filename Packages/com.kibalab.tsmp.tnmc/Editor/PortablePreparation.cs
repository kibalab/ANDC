using System;
using K13A.TNMC;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
#if UDONSHARP
using UdonSharpEditor;
#endif

namespace K13A.TSMP.TNMC.Editor
{
    [InitializeOnLoad]
    public sealed class PortablePreparation : IProcessSceneWithReport
    {
        public int callbackOrder => -10100;

        static PortablePreparation()
        {
            EditorSceneManager.sceneSaving += (scene, path) => Bake(scene);
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode) BakeAll();
            };
        }

        public static void BakeAll()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Bake(SceneManager.GetSceneAt(i));
        }

        internal static TNMCProfile Resolve(string guid) => string.IsNullOrEmpty(guid) ? null :
            AssetDatabase.LoadAssetAtPath<TNMCProfile>(AssetDatabase.GUIDToAssetPath(guid));

        private static void Bake(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return;
            foreach (var root in scene.GetRootGameObjects())
            foreach (var channel in root.GetComponentsInChildren<TSMPNetworkTNMC>(true))
            {
                var profile = Resolve(channel.portableProfileGuid);
                if (!profile && !string.IsNullOrEmpty(channel.portableProfileGuid))
                    throw new BuildFailedException(channel.name + ": Missing TNMC profile " + channel.portableProfileGuid);
                try
                {
                    var schema = profile ? profile.CreateSchema() : null;
                    channel.SetCompactEnvelope(schema != null && schema.IsCompact ? schema : null);
                    channel.portableLayout = schema != null && !schema.IsCompact ? PortableLayout.Bake(schema) : Array.Empty<int>();
                }
                catch (ArgumentException ex)
                {
                    throw new BuildFailedException(channel.name + ": " + ex.Message);
                }
#if UDONSHARP
                if (UdonSharpEditorUtility.GetBackingUdonBehaviour(channel) != null)
                    UdonSharpEditorUtility.CopyProxyToUdon(channel);
#endif
            }
        }

        public void OnProcessScene(Scene scene, BuildReport report) => Bake(scene);
    }

#if UDONSHARP
    public sealed class PortableWorldBuild : VRC.SDKBase.Editor.BuildPipeline.IVRCSDKBuildRequestedCallback
    {
        public int callbackOrder => -10100;
        public bool OnBuildRequested(VRC.SDKBase.Editor.BuildPipeline.VRCSDKRequestedBuildType type)
        {
            if (type == VRC.SDKBase.Editor.BuildPipeline.VRCSDKRequestedBuildType.Scene)
                PortablePreparation.BakeAll();
            return true;
        }
    }
#endif
}
