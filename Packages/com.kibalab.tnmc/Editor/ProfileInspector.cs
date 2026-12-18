using System;
using UnityEditor;
using UnityEngine;

namespace K13A.TNMC.Editor
{
    [CustomEditor(typeof(TNMCProfile))]
    internal sealed class ProfileInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("target"), new GUIContent("Decoder Target"));
            if (serializedObject.FindProperty("target").intValue != (int)DecoderTarget.Portable)
            {
                var compact = serializedObject.FindProperty("compact");
                EditorGUILayout.PropertyField(compact, new GUIContent("Compact Layout"));
                if (compact.boolValue)
                {
                    var bounded = serializedObject.FindProperty("bounded");
                    EditorGUILayout.PropertyField(bounded, new GUIContent("Bounded Error"));
                    if (!bounded.boolValue)
                        EditorGUILayout.PropertyField(serializedObject.FindProperty("corrections"), new GUIContent("Correction Slots"));
                }
            }
            var fields = serializedObject.FindProperty("fields");
            EditorGUILayout.PropertyField(fields, true);
            serializedObject.ApplyModifiedProperties();
            var profile = (TNMCProfile)target;
            if (fields.arraySize > 256)
            {
                EditorGUILayout.HelpBox("Split profiles with more than 256 fields.", MessageType.Error);
                return;
            }
            try
            {
                var schema = profile.CreateSchema();
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Schema ID", schema.Fingerprint.ToString("X16"));
                EditorGUILayout.LabelField("Source Capacity", schema.RawCapacity + " bytes");
                EditorGUILayout.LabelField("Packet Buffer", schema.MaxPacketSize + " bytes");
                if (schema.Target == DecoderTarget.Cpu) return;
                if (!GUILayout.Button("Export Shader Layout")) return;
                string path = EditorUtility.SaveFilePanelInProject("Shader Layout", profile.name + " Layout", "asset", "");
                if (string.IsNullOrEmpty(path)) return;
                var layout = TNMCShaderLayout.Create(schema);
                AssetDatabase.CreateAsset(layout, path);
                EditorGUIUtility.PingObject(layout);
            }
            catch (ArgumentException ex)
            {
                EditorGUILayout.HelpBox(ex.Message, MessageType.Error);
            }
        }
    }

    [CustomPropertyDrawer(typeof(TNMCField))]
    internal sealed class FieldDrawer : PropertyDrawer
    {
        private static float Line => EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label) =>
            Rows(default, property, false) * Line;

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label) =>
            Rows(position, property, true);

        private static int Rows(Rect rect, SerializedProperty field, bool draw)
        {
            rect.height = EditorGUIUtility.singleLineHeight;
            var type = (FieldType)field.FindPropertyRelative("type").intValue;
            var key = field.FindPropertyRelative("key");
            if (draw)
                field.isExpanded = EditorGUI.Foldout(rect, field.isExpanded, key.stringValue + "  (" + type + ")", true);
            if (!field.isExpanded) return 1;
            int n = 1;
            void Row(string name, string title)
            {
                if (draw)
                {
                    rect.y += Line;
                    EditorGUI.PropertyField(rect, field.FindPropertyRelative(name), new GUIContent(title));
                }
                n++;
            }
            Row("key", "Key");
            Row("type", "Type");
            bool variable = type >= FieldType.UTF8String;
            bool floats = type >= FieldType.Float32 && type <= FieldType.Quaternion ||
                          type >= FieldType.Float32Array && type <= FieldType.QuaternionArray;
            if (variable)
                Row("capacity", floats || type == FieldType.BoolArray || type == FieldType.Int32Array
                    ? "Max Elements" : "Max Bytes");
            var policy = field.FindPropertyRelative("policy");
            if (floats) Row("policy", "Compression");
            else if (draw) policy.intValue = 0;
            var mode = (CompressionPolicy)policy.intValue;
            bool neural = field.serializedObject.FindProperty("target").intValue != (int)DecoderTarget.Portable;
            bool compact = neural && field.serializedObject.FindProperty("compact").boolValue;
            bool bounded = compact && field.serializedObject.FindProperty("bounded").boolValue;
            if (compact && !bounded && variable && floats && mode == CompressionPolicy.FixedBudget)
            {
                if (draw) field.FindPropertyRelative("metric").intValue = 0;
                Row("model", "Vector Model");
                if (type == FieldType.QuaternionArray && field.serializedObject.FindProperty("corrections").intValue > 0)
                    Row("tolerance", "Correction Threshold (degrees)");
                return n;
            }
            if (floats && mode != CompressionPolicy.Lossless)
            {
                bool angle = type == FieldType.Quaternion || type == FieldType.QuaternionArray;
                if (!angle)
                {
                    Row("minimum", "Minimum");
                    Row("maximum", "Maximum");
                }
                if (mode == CompressionPolicy.FixedBudget) Row("bits", "Max Bits / Component");
                else
                {
                    var metric = (ErrorMetric)field.FindPropertyRelative("metric").intValue;
                    if (!angle && neural) Row("metric", "Error Metric");
                    Row("tolerance", angle ? "Max Error (degrees)" :
                        metric == ErrorMetric.Relative ? "Max Relative Error" :
                        metric == ErrorMetric.Euclidean ? "Max Distance" : "Max Error / Component");
                    if (metric == ErrorMetric.Relative && !angle && neural) Row("absoluteFloor", "Absolute Floor");
                }
            }
            if (draw && (!neural || mode != CompressionPolicy.ErrorBounded ||
                         type == FieldType.Quaternion || type == FieldType.QuaternionArray))
                field.FindPropertyRelative("metric").intValue = 0;
            if (floats && variable && mode == CompressionPolicy.ErrorBounded && neural && (!compact || bounded))
                Row("model", "Vector Model");
            else if (draw) field.FindPropertyRelative("model").objectReferenceValue = null;
            return n;
        }
    }
}
