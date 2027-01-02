using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace K13A.ANDC.Editor
{
    internal sealed class ProfileAnalyzerWindow : EditorWindow
    {
        private enum Source { HumanoidClips, PoseRecording, ControlCsv }

        [SerializeField] private Source source;
        [SerializeField] private GameObject rig;
        [SerializeField] private AnimationClip[] clips = Array.Empty<AnimationClip>();
        [SerializeField] private int fps = 30;
        [SerializeField] private string path;
        [SerializeField] private ANDCModel[] poses = Array.Empty<ANDCModel>();
        [SerializeField] private ANDCVectorModel[] controls = Array.Empty<ANDCVectorModel>();
        [SerializeField, Min(1)] private int interval = 30;
        [SerializeField, Min(0)] private int packetLimit;
        [SerializeField] private float maxDegrees = .25f;
        [SerializeField] private float maxError = .002f;
        [SerializeField] private bool quantizeCorrections = true;
        private ProfileFraming[] _formats;
        private string[] _labels;
        private int _format;
        private Vector2 _scroll;
        private ProfileResult[] _results;
        private bool[] _expanded;

        [MenuItem("ANDC/Profile Analyzer")]
        private static void Open() => GetWindow<ProfileAnalyzerWindow>("Profile Analyzer");

        private void OnEnable()
        {
            minSize = new Vector2(410, 320);
            var formats = new List<ProfileFraming> { new ProfileFraming() };
            foreach (string guid in AssetDatabase.FindAssets("andcframing t:TextAsset"))
            {
                string file = AssetDatabase.GUIDToAssetPath(guid);
                if (!file.EndsWith(".andcframing.json", StringComparison.OrdinalIgnoreCase)) continue;
                var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(file);
                try
                {
                    var preset = JsonUtility.FromJson<ProfileFraming>(asset.text);
                    if (preset == null) throw new ArgumentException("Empty preset.");
                    preset.Validate();
                    formats.Add(preset);
                }
                catch (ArgumentException ex) { Debug.LogWarning($"{file}: {ex.Message}", asset); }
            }
            _formats = formats.ToArray();
            _labels = _formats.Select(f => f.label).ToArray();
            _format = 0;
            _results = null;
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUI.BeginChangeCheck();
            source = (Source)EditorGUILayout.EnumPopup("Source", source);
            bool numeric = source == Source.ControlCsv;
            using (var data = new SerializedObject(this))
            {
                if (source == Source.HumanoidClips)
                {
                    EditorGUILayout.PropertyField(data.FindProperty(nameof(rig)));
                    EditorGUILayout.PropertyField(data.FindProperty(nameof(clips)), true);
                    EditorGUILayout.IntSlider(data.FindProperty(nameof(fps)), 1, 120);
                }
                else
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        path = EditorGUILayout.TextField(numeric ? "CSV (0..1)" : "Pose file", path);
                        if (GUILayout.Button("Browse", GUILayout.Width(64)))
                        {
                            string file = EditorUtility.OpenFilePanel("Recording", "", numeric ? "csv" : "andcposes");
                            if (!string.IsNullOrEmpty(file)) path = file;
                        }
                    }
                }
                var models = data.FindProperty(numeric ? nameof(controls) : nameof(poses));
                EditorGUILayout.PropertyField(models, new GUIContent("Models (up to 4)"), true);
                if (models.arraySize > 1)
                    EditorGUILayout.PropertyField(data.FindProperty(nameof(interval)), new GUIContent("Selection interval"));
                EditorGUILayout.PropertyField(data.FindProperty(numeric ? nameof(maxError) : nameof(maxDegrees)));
                if (numeric && models.arraySize > 0)
                    EditorGUILayout.PropertyField(data.FindProperty(nameof(quantizeCorrections)));
                EditorGUILayout.PropertyField(data.FindProperty(nameof(packetLimit)),
                    new GUIContent("Packet limit (B)", "ANDC bytes only. Zero uses each schema's maximum."));
                data.ApplyModifiedProperties();
            }
            if (_formats.Length > 1) _format = EditorGUILayout.Popup("Framing", _format, _labels);
            if (EditorGUI.EndChangeCheck()) _results = null;
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button("Analyze")) Analyze();
            if (_results != null) DrawResults(numeric);
            EditorGUILayout.EndScrollView();
        }

        private void Analyze()
        {
            _results = null;
            string temp = null;
            try
            {
                var settings = new ProfileAnalysisSettings
                {
                    packetLimit = packetLimit, maxDegrees = maxDegrees, maxError = maxError,
                    quantizeCorrections = quantizeCorrections, interval = interval, framing = _formats[_format],
                    progress = (frame, ratio) =>
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Profile Analyzer", $"Sample {frame + 1}", ratio))
                            throw new OperationCanceledException();
                    }
                };
                if (source == Source.HumanoidClips)
                {
                    temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".andcposes");
                    PoseExporter.Export(rig, clips, fps, temp);
                }
                _results = source == Source.ControlCsv ? ProfileAnalyzer.Controls(path, controls, settings)
                    : ProfileAnalyzer.Poses(temp ?? path, poses, settings);
                _expanded = new bool[_results.Length];
                _expanded[0] = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { EditorUtility.DisplayDialog("Profile Analyzer", ex.Message, "OK"); }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (temp != null) File.Delete(temp);
            }
        }

        private void DrawResults(bool numeric)
        {
            EditorGUILayout.Space();
            var top = _results[0];
            EditorGUILayout.LabelField("Recommended", top.Rejected == 0 && top.Violations == 0 &&
                top.MeanFramedBytes < top.BaselineBytes ? top.Name : "None", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Reference", $"{top.BaselineBytes} B");
            for (int i = 0; i < _results.Length; i++)
            {
                var r = _results[i];
                string summary = r.Accepted == 0 ? "No fit" : $"{r.MeanFramedBytes:F2} B, {r.SavingsPercent:F1}% saved";
                _expanded[i] = EditorGUILayout.Foldout(_expanded[i], $"{r.Name}   {r.Accepted}/{r.Frames}   {summary}", true);
                if (!_expanded[i]) continue;
                using var indent = new EditorGUI.IndentLevelScope();
                EditorGUILayout.LabelField("Rejected / violations", $"{r.Rejected} / {r.Violations}");
                if (r.Accepted == 0) continue;
                EditorGUILayout.LabelField("ANDC + framing (B)", $"{r.MeanBytes:F2} + {r.FramingBytes}");
                EditorGUILayout.LabelField("P95 / P99 / peak (B)",
                    $"{r.P95Bytes + r.FramingBytes} / {r.P99Bytes + r.FramingBytes} / {r.PeakBytes + r.FramingBytes}");
                EditorGUILayout.LabelField(numeric ? "Peak error" : "Peak angle (deg)", r.PeakError.ToString("G6"));
                EditorGUILayout.LabelField("Encode / decode (us)", $"{r.EncodeUs:F2} / {r.DecodeUs:F2}");
                if (_formats[_format].retryPose && !numeric) EditorGUILayout.LabelField("Fit retries", r.Retries.ToString());
                if (r.Selections.Length > 1) EditorGUILayout.LabelField("Selections", string.Join(" / ", r.Selections));
            }
            if (GUILayout.Button("Export CSV"))
            {
                string file = EditorUtility.SaveFilePanel("Export results", "", "profiles", "csv");
                if (!string.IsNullOrEmpty(file)) Export(file);
            }
        }

        private void Export(string file)
        {
            using var writer = new StreamWriter(file);
            writer.WriteLine("model,samples,accepted,violations,reference_B,framing_B,mean_packet_B,p95_packet_B,p99_packet_B,peak_packet_B,mean_framed_B,saved_percent,mean_frame_peak_error,peak_error,encode_us,decode_us,retries");
            foreach (var r in _results)
            {
                string name = r.Name.Replace("\"", "\"\"");
                writer.WriteLine(FormattableString.Invariant(
                    $"\"{name}\",{r.Frames},{r.Accepted},{r.Violations},{r.BaselineBytes},{r.FramingBytes},{r.MeanBytes},{r.P95Bytes},{r.P99Bytes},{r.PeakBytes},{r.MeanFramedBytes},{r.SavingsPercent},{r.MeanFramePeakError},{r.PeakError},{r.EncodeUs},{r.DecodeUs},{r.Retries}"));
            }
        }
    }
}
