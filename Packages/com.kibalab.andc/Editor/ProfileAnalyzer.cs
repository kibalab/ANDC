using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace K13A.ANDC.Editor
{
    [Serializable]
    public sealed class ProfileFraming
    {
        public string label = "ANDC packet";
        public int sharedBytes;
        public int controlPrefix;
        public int posePrefix;
        public int referencePoseHeader = 28;
        public int referenceJointBytes = 16;
        public bool retryPose;

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(label) || sharedBytes < 0 || controlPrefix < 0 || posePrefix < 0 ||
                referencePoseHeader < 0 || referenceJointBytes < 1 ||
                Math.Max(Math.Max(sharedBytes, controlPrefix), Math.Max(posePrefix,
                    Math.Max(referencePoseHeader, referenceJointBytes))) > 65535)
                throw new ArgumentException("Invalid framing preset.");
        }
    }

    public sealed class ProfileAnalysisSettings
    {
        public int packetLimit;
        public int interval = 30;
        public float maxDegrees = .25f;
        public float maxError = .002f;
        public bool quantizeCorrections = true;
        public ProfileFraming framing = new ProfileFraming();
        public Action<int, float> progress;

        internal void Validate(int count, float tolerance)
        {
            if (count > 4 || packetLimit < 0 || interval < 1 || !float.IsFinite(tolerance) || tolerance <= 0)
                throw new ArgumentException("Use up to four models, a non-negative budget, and positive interval and tolerance.");
            framing.Validate();
        }
    }

    public static class ProfileAnalyzer
    {
        public static ProfileResult[] Poses(string path, ANDCModel[] models, ProfileAnalysisSettings settings)
        {
            settings.Validate(models.Length, settings.maxDegrees);
            if (models.Length == 0) throw new ArgumentException("Choose at least one pose model.");
            using var input = new BinaryReader(File.OpenRead(path));
            if (input.ReadUInt32() != 0x50444e41) throw new InvalidDataException("Expected an ANDP pose recording.");
            int count = input.ReadInt32();
            if (count < 1 || count >= (int)HumanBodyBones.LastBone)
                throw new InvalidDataException("Invalid pose joint count.");
            byte[] ids = input.ReadBytes(count);
            long payload = input.BaseStream.Length - input.BaseStream.Position;
            if (ids.Length != count || payload == 0 || payload % (16 * count) != 0)
                throw new InvalidDataException("Empty or truncated pose recording.");
            int frames = checked((int)(payload / (16 * count)));
            var format = settings.framing;
            int baseline = format.sharedBytes + format.referencePoseHeader + count * format.referenceJointBytes;
            int overhead = format.sharedBytes + format.posePrefix;
            var trials = new List<ProfileTrial>();
            foreach (var model in models)
            {
                if (!model || !model.VectorModel || model.JointCount != count)
                    throw new ArgumentException($"Choose v2 pose models with {count} joints.");
                for (int j = 0; j < count; j++)
                    if ((byte)model.Joint(j) != ids[j])
                        throw new ArgumentException($"{model.name}: mismatched joint order at {j}.");
                trials.Add(new ProfileTrial(model.name, ANDCSchema.BoundedPose(model.VectorModel, settings.maxDegrees),
                    settings, baseline, overhead));
            }
            if (models.Length > 1)
            {
                var group = ANDCSchema.BoundedPose(models[0].VectorModel, settings.maxDegrees)
                    .WithAlternatives(models.Skip(1).Select(m => m.VectorModel).ToArray());
                trials.Add(new ProfileTrial($"Group / {settings.interval}", group, settings, baseline, overhead));
            }

            var sample = new Quaternion[count];
            for (int f = 0; f < frames; f++)
            {
                if (f % 64 == 0) settings.progress?.Invoke(f, (float)f / frames);
                for (int j = 0; j < count; j++)
                {
                    var q = new Quaternion(input.ReadSingle(), input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                    if (!(Mathf.Abs(Quaternion.Dot(q, q) - 1f) < .001f))
                        throw new InvalidDataException($"Invalid rotation at sample {f}, joint {j}.");
                    sample[j] = q;
                }
                foreach (var trial in trials) trial.Pose(sample);
            }
            return Rank(trials);
        }

        public static ProfileResult[] Controls(string path, ANDCVectorModel[] models, ProfileAnalysisSettings settings)
        {
            settings.Validate(models.Length, settings.maxError);
            using var input = File.OpenText(path);
            string line = input.ReadLine() ?? throw new InvalidDataException("Empty recording.");
            int count = line.Count(c => c == ',') + 1;
            if (count > 65535 / sizeof(float)) throw new InvalidDataException("Too many channels.");
            int baseline = settings.framing.sharedBytes + 4 * count;
            int overhead = settings.framing.sharedBytes + settings.framing.controlPrefix;
            var field = new ANDCField("controls", FieldType.Float32Array, count)
                { policy = CompressionPolicy.ErrorBounded, tolerance = settings.maxError };
            var trials = new List<ProfileTrial>
            {
                new ProfileTrial("Packed", new ANDCSchema(DecoderTarget.Gpu, field), settings, baseline, overhead)
            };
            foreach (var model in models)
            {
                if (!model || model.Rotations || model.InputBytes != count * 4)
                    throw new ArgumentException($"Expected numeric predictors with {count} channels.");
                field.model = model;
                trials.Add(new ProfileTrial(model.name, ANDCSchema.BoundedCompact(DecoderTarget.Gpu, field),
                    settings, baseline, overhead));
            }
            if (models.Length > 1)
            {
                field.model = models[0];
                var group = ANDCSchema.BoundedCompact(DecoderTarget.Gpu, field).WithAlternatives(models.Skip(1).ToArray());
                trials.Add(new ProfileTrial($"Group / {settings.interval}", group, settings, baseline, overhead));
            }

            int row = 0;
            var sample = new float[count];
            do
            {
                if (row % 128 == 0) settings.progress?.Invoke(row, (float)input.BaseStream.Position / input.BaseStream.Length);
                string[] columns = line.Split(',');
                row++;
                if (columns.Length != count) throw new InvalidDataException($"Expected {count} channels on row {row}.");
                for (int j = 0; j < count; j++)
                    if (!float.TryParse(columns[j], NumberStyles.Float, CultureInfo.InvariantCulture, out sample[j]) ||
                        !(sample[j] >= 0 && sample[j] <= 1))
                        throw new InvalidDataException($"Expected 0..1 at row {row}, column {j + 1}.");
                foreach (var trial in trials) trial.Controls(sample);
            } while ((line = input.ReadLine()) != null);
            return Rank(trials);
        }

        private static ProfileResult[] Rank(List<ProfileTrial> trials) =>
            trials.Select(t => t.Finish()).OrderBy(r => r.Violations != 0)
                .ThenBy(r => r.Rejected).ThenBy(r => r.P99Bytes)
                .ThenBy(r => r.PeakBytes).ThenBy(r => r.MeanBytes).ToArray();
    }
}
