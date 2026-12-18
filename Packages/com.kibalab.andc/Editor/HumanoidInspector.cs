using UnityEditor;
using UnityEngine;

namespace K13A.ANDC.Editor
{
    [CustomEditor(typeof(ANDCHumanoid))]
    internal sealed class HumanoidInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("model"));
            var compact = serializedObject.FindProperty("useCompact");
            EditorGUILayout.PropertyField(compact, new GUIContent("Compact Layout"));
            var bounded = serializedObject.FindProperty("bounded");
            if (compact.boolValue) EditorGUILayout.PropertyField(bounded, new GUIContent("Bounded Error"));
            if (compact.boolValue && bounded.boolValue)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("maxDegrees"), new GUIContent("Max Error (degrees)"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("search"), new GUIContent("Width Selection"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("byteBudget"),
                    new GUIContent("Packet Limit (B)", "Zero uses the destination buffer size. A failed frame is not sent."));
            }
            else EditorGUILayout.PropertyField(serializedObject.FindProperty("correctionThresholdDegrees"));
            serializedObject.ApplyModifiedProperties();
            var rig = (ANDCHumanoid)target;
            if (!rig.Model) return;
            if (rig.useCompact && !rig.Model.VectorModel)
            {
                EditorGUILayout.HelpBox("Select a model with a vector decoder.", MessageType.Error);
                return;
            }
            if (rig.useCompact && rig.bounded)
            {
                if (!(rig.maxDegrees > 0 && rig.maxDegrees <= 180))
                {
                    EditorGUILayout.HelpBox("Choose a positive angle up to 180 degrees.", MessageType.Error);
                    return;
                }
                var schema = ANDCSchema.BoundedPose(rig.Model.VectorModel, rig.maxDegrees);
                EditorGUILayout.LabelField("Schema ID", schema.Fingerprint.ToString("X16"));
                EditorGUILayout.LabelField("Packet Buffer", schema.MaxPacketSize + " B");
                if (rig.byteBudget > 0 && rig.byteBudget < schema.MinPacketSize)
                    EditorGUILayout.HelpBox("Packet limit is below the minimum packet size.", MessageType.Error);
            }
            if (!Application.isPlaying) return;
            EditorGUILayout.LabelField("Last Packet", rig.LastEncodedBytes + " B");
            EditorGUILayout.LabelField("Rejected Frames", rig.RejectedFrames.ToString());
        }
    }
}
