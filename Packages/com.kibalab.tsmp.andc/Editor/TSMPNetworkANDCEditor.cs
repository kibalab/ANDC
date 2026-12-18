using System;
using K13A.ANDC;
using K13A.TSMP.Editor;
using UnityEditor;
using UnityEngine;

namespace K13A.TSMP.ANDC.Editor
{
    [CustomEditor(typeof(TSMPNetworkANDC), true)]
    public sealed class TSMPNetworkANDCEditor : TSMPNetworkBehaviourEditor
    {
        private static readonly string[] HeaderFields =
        {
            "m_Script", "networkId", "sendMode", "receiveInterpolation", "continuousInterpolationRate"
        };

        public override void OnInspectorGUI()
        {
            if (DrawUdonSharpHeader()) return;
            serializedObject.Update();
            DrawTSMPNetworkSection(false);
            DrawRemainingProperties(HeaderFields);
            var guid = serializedObject.FindProperty("portableProfileGuid");
            var profile = PortablePreparation.Resolve(guid.stringValue);
            EditorGUI.BeginChangeCheck();
            profile = (ANDCProfile)EditorGUILayout.ObjectField("Data Profile", profile, typeof(ANDCProfile), false);
            if (EditorGUI.EndChangeCheck())
                guid.stringValue = profile ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(profile)) : "";
            if (profile)
            {
                try
                {
                    var schema = profile.CreateSchema();
                    if (!schema.IsCompact && profile.Target != DecoderTarget.Portable)
                        throw new ArgumentException("Choose Portable or Compact. Leave empty for standard CPU/GPU frames.");
                    EditorGUILayout.LabelField("Schema ID", schema.Fingerprint.ToString("X16"));
                    EditorGUILayout.LabelField("Packet Buffer", schema.MaxPacketSize + " bytes");
                }
                catch (ArgumentException ex) { EditorGUILayout.HelpBox(ex.Message, MessageType.Error); }
            }
            else if (!string.IsNullOrEmpty(guid.stringValue))
            {
                EditorGUILayout.HelpBox("Missing ANDC profile.", MessageType.Error);
                if (GUILayout.Button("Clear Missing Profile")) guid.stringValue = "";
            }
            serializedObject.ApplyModifiedProperties();
        }
    }
}
