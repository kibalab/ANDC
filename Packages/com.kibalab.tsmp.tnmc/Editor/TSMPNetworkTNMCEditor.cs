using System;
using K13A.TNMC;
using K13A.TSMP.Editor;
using UnityEditor;
using UnityEngine;

namespace K13A.TSMP.TNMC.Editor
{
    [CustomEditor(typeof(TSMPNetworkTNMC), true)]
    public sealed class TSMPNetworkTNMCEditor : TSMPNetworkBehaviourEditor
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
            profile = (TNMCProfile)EditorGUILayout.ObjectField("Data Profile", profile, typeof(TNMCProfile), false);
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
                EditorGUILayout.HelpBox("Missing TNMC profile.", MessageType.Error);
                if (GUILayout.Button("Clear Missing Profile")) guid.stringValue = "";
            }
            serializedObject.ApplyModifiedProperties();
        }
    }
}
