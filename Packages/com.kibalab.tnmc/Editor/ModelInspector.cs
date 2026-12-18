using UnityEditor;
using UnityEngine;

namespace K13A.TNMC.Editor
{
    [CustomEditor(typeof(TNMCModel))]
    internal sealed class ModelInspector : UnityEditor.Editor
    {
        private bool _showJoints;

        public override void OnInspectorGUI()
        {
            var model = (TNMCModel)target;
            EditorGUILayout.LabelField("Model ID", model.Fingerprint);
            EditorGUILayout.LabelField("Format", $"TNM{model.FormatVersion} / {model.LatentSize} latents");
            if (model.VectorModel)
                EditorGUILayout.LabelField("Decoder", model.VectorModel.IsLinear ? "Linear" : "Quadratic");
            EditorGUILayout.LabelField("Packet", model.MaxCorrections == 0 ? $"{model.PacketSize} bytes" :
                $"{model.BasePacketSize} to {model.PacketSize} bytes");
            EditorGUILayout.LabelField("Peak at 60 poses/s", $"{model.PacketSize * 0.48f:F2} kbit/s");
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("GPU Decoder", model.DecoderTexture, typeof(Texture2D), false);
            _showJoints = EditorGUILayout.Foldout(_showJoints, $"Joints ({model.JointCount} + Hips)", true);
            if (!_showJoints) return;
            for (int i = 0; i < model.JointCount; i++)
                EditorGUILayout.LabelField(i.ToString(), model.Joint(i).ToString());
        }
    }
}
