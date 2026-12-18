using System;
using UnityEditor;
using UnityEngine;

namespace K13A.ANDC.Editor
{
    internal sealed class TrainingWindow : EditorWindow
    {
        [SerializeField] private GameObject rig;
        [SerializeField] private AnimationClip[] clips = Array.Empty<AnimationClip>();
        [SerializeField] private int framesPerSecond = 30;
        private Vector2 _scroll;

        [MenuItem("ANDC/Export Training Poses")]
        private static void ShowWindow() => GetWindow<TrainingWindow>("ANDC Poses");

        private void OnGUI()
        {
            using var data = new SerializedObject(this);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.PropertyField(data.FindProperty(nameof(rig)));
            EditorGUILayout.PropertyField(data.FindProperty(nameof(clips)), true);
            EditorGUILayout.IntSlider(data.FindProperty(nameof(framesPerSecond)), 1, 120);
            EditorGUILayout.EndScrollView();
            data.ApplyModifiedProperties();
            using (new EditorGUI.DisabledScope(!rig || clips.Length == 0))
            {
                if (!GUILayout.Button("Export Poses")) return;
                string path = EditorUtility.SaveFilePanel("Export Poses", "", rig.name, "andcposes");
                if (string.IsNullOrEmpty(path)) return;
                try
                {
                    PoseExporter.Export(rig, clips, framesPerSecond, path);
                    Debug.Log("Exported ANDC poses to " + path);
                }
                catch (Exception ex)
                {
                    EditorUtility.DisplayDialog("ANDC Export", ex.Message, "OK");
                }
            }
        }
    }
}
