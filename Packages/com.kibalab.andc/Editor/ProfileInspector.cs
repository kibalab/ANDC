using System;
using UnityEditor;
using UnityEngine;

namespace K13A.ANDC.Editor
{
    [CustomEditor(typeof(ANDCProfile))]
    internal sealed class ProfileInspector : UnityEditor.Editor
    {
        private ANDCSchema _schema;
        private string _error;
        private int _revision;

        private void OnEnable()
        {
            EditorApplication.projectChanged += Invalidate;
            Undo.undoRedoPerformed += Invalidate;
        }

        private void OnDisable()
        {
            EditorApplication.projectChanged -= Invalidate;
            Undo.undoRedoPerformed -= Invalidate;
        }

        private void Invalidate()
        {
            _schema = null;
            _error = null;
        }

        private void Refresh(ANDCProfile profile)
        {
            Invalidate();
            _revision = EditorUtility.GetDirtyCount(profile);
            try
            {
                _schema = profile.CreateSchema();
            }
            catch (ArgumentException ex)
            {
                _error = ex.Message;
            }
        }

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
                        EditorGUILayout.PropertyField(serializedObject.FindProperty("corrections"),
                            new GUIContent("Correction Slots"));
                }
            }
            var fields = serializedObject.FindProperty("fields");
            EditorGUILayout.PropertyField(fields, true);
            bool changed = serializedObject.ApplyModifiedProperties();
            var profile = (ANDCProfile)target;
            if (fields.arraySize > 256)
            {
                EditorGUILayout.HelpBox("Split profiles with more than 256 fields.", MessageType.Error);
                return;
            }
            if (changed || (_schema == null && _error == null) || _revision != EditorUtility.GetDirtyCount(profile))
                Refresh(profile);
            if (_error != null)
            {
                EditorGUILayout.HelpBox(_error, MessageType.Error);
                return;
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Schema ID", _schema.Fingerprint.ToString("X16"));
            EditorGUILayout.LabelField("Source Capacity", _schema.RawCapacity + " bytes");
            EditorGUILayout.LabelField("Packet Buffer", _schema.MaxPacketSize + " bytes");
            if (_schema.Target == DecoderTarget.Cpu || !GUILayout.Button("Export Shader Layout")) return;
            string path = EditorUtility.SaveFilePanelInProject("Shader Layout", profile.name + " Layout", "asset", "");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var layout = ANDCShaderLayout.Create(_schema);
                AssetDatabase.CreateAsset(layout, path);
                EditorGUIUtility.PingObject(layout);
            }
            catch (ArgumentException ex)
            {
                EditorUtility.DisplayDialog("Shader Layout", ex.Message, "OK");
            }
        }
    }

    [CustomPropertyDrawer(typeof(ANDCField))]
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
                field.isExpanded = EditorGUI.Foldout(rect, field.isExpanded,
                    key.stringValue + "  (" + type + ")", true);
            if (!field.isExpanded) return 1;
            int rows = 1;
            void Row(string name, string title)
            {
                if (draw)
                {
                    rect.y += Line;
                    EditorGUI.PropertyField(rect, field.FindPropertyRelative(name), new GUIContent(title));
                }
                rows++;
            }
            Row("key", "Key");
            Row("type", "Type");
            bool variable = type >= FieldType.UTF8String;
            bool floats = type >= FieldType.Float32 && type <= FieldType.Quaternion ||
                          type >= FieldType.Float32Array && type <= FieldType.QuaternionArray;
            if (variable)
                Row("capacity", floats || type == FieldType.BoolArray || type == FieldType.Int32Array
                    ? "Max Elements" : "Max Bytes");
            var owner = field.serializedObject;
            bool profile = owner.targetObject is ANDCProfile;
            bool portable = profile && owner.FindProperty("target").intValue == (int)DecoderTarget.Portable;
            bool compact = profile && !portable && owner.FindProperty("compact").boolValue;
            bool bounded = compact && owner.FindProperty("bounded").boolValue;
            var mode = (CompressionPolicy)field.FindPropertyRelative("policy").intValue;
            if (floats) Row("policy", "Compression");
            if (!floats || mode == CompressionPolicy.Lossless) return rows;
            if (compact && !bounded && variable && mode == CompressionPolicy.FixedBudget)
            {
                Row("model", "Vector Model");
                if (type == FieldType.QuaternionArray && owner.FindProperty("corrections").intValue > 0)
                    Row("tolerance", "Correction Threshold (degrees)");
                return rows;
            }
            bool rotation = type == FieldType.Quaternion || type == FieldType.QuaternionArray;
            if (!rotation)
            {
                Row("minimum", "Minimum");
                Row("maximum", "Maximum");
            }
            if (mode == CompressionPolicy.FixedBudget)
            {
                Row("bits", "Max Bits / Component");
                if (!profile && variable) Row("model", "Vector Model");
                return rows;
            }
            var metric = ErrorMetric.Component;
            if (!rotation && !portable)
            {
                metric = (ErrorMetric)field.FindPropertyRelative("metric").intValue;
                Row("metric", "Error Metric");
            }
            Row("tolerance", rotation ? "Max Error (degrees)" : metric switch
            {
                ErrorMetric.Relative => "Max Relative Error",
                ErrorMetric.Euclidean => "Max Distance",
                _ => "Max Error / Component"
            });
            if (metric == ErrorMetric.Relative) Row("absoluteFloor", "Absolute Floor");
            if (variable && !portable && (!compact || bounded))
                Row("model", "Vector Model");
            return rows;
        }
    }
}
