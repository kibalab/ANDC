using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;

namespace K13A.ANDC.Editor
{
    public sealed class ProfileResult
    {
        public string Name { get; internal set; }
        public int Frames { get; internal set; }
        public int Accepted { get; internal set; }
        public int Rejected => Frames - Accepted;
        public int Violations { get; internal set; }
        public double MeanBytes { get; internal set; }
        public int P95Bytes { get; internal set; }
        public int P99Bytes { get; internal set; }
        public int PeakBytes { get; internal set; }
        public int FramingBytes { get; internal set; }
        public int BaselineBytes { get; internal set; }
        public double MeanFramedBytes => Accepted > 0 ? MeanBytes + FramingBytes : double.NaN;
        public double SavingsPercent => 100 * (1 - MeanFramedBytes / BaselineBytes);
        public double MeanFramePeakError { get; internal set; }
        public double PeakError { get; internal set; }
        public double EncodeUs { get; internal set; }
        public double DecodeUs { get; internal set; }
        public int Retries { get; internal set; }
        public int[] Selections { get; internal set; }
    }

    internal sealed class ProfileTrial
    {
        private readonly ANDCStream _encoder, _decoder;
        private readonly ANDCFrame _input, _output;
        private readonly byte[] _packet;
        private readonly List<int> _sizes = new List<int>();
        private readonly float _tolerance;
        private readonly bool _retry;
        private readonly ProfileResult _result;
        private long _encodeTicks, _decodeTicks, _bytes;
        private double _error;

        internal ProfileTrial(string name, ANDCSchema schema, ProfileAnalysisSettings settings, int baseline, int framing)
        {
            _result = new ProfileResult
            {
                Name = name, BaselineBytes = baseline, FramingBytes = framing,
                Selections = new int[schema.CandidateCount]
            };
            _tolerance = schema[schema.Count - 1].tolerance;
            _encoder = new ANDCStream(schema) { SelectionInterval = settings.interval };
            if (schema.Count == 1) _encoder.QuantizeCorrections = settings.quantizeCorrections;
            _decoder = new ANDCStream(schema);
            _input = new ANDCFrame(schema);
            _output = new ANDCFrame(schema);
            int cap = settings.packetLimit == 0 ? schema.MaxPacketSize : Math.Min(schema.MaxPacketSize, settings.packetLimit);
            _packet = new byte[cap];
            _retry = schema.Count == 3 && settings.framing.retryPose &&
                cap >= schema.MinPacketSize && cap < schema.MaxPacketSize;
        }

        internal void Controls(float[] source)
        {
            if (!_input.TrySetArray(0, source)) throw new InvalidDataException("Invalid control array.");
            if (!RoundTrip()) return;
            if (!_output.TryGetArray<float>(0, out var values) || values.Length != source.Length)
                throw new InvalidDataException("Invalid decoded array length.");
            double maximum = 0;
            for (int i = 0; i < source.Length; i++)
                maximum = Math.Max(maximum, Math.Abs((double)source[i] - values[i]));
            Record(maximum);
        }

        internal void Pose(Quaternion[] source)
        {
            if (!_input.TrySet(0, Vector3.up) || !_input.TrySet(1, Quaternion.identity) || !_input.TrySetArray(2, source))
                throw new InvalidDataException("Invalid pose.");
            if (!RoundTrip()) return;
            if (!_output.TryGetArray<Quaternion>(2, out var values) || values.Length != source.Length ||
                !_output.TryGet(0, out Vector3 position) || position != Vector3.up ||
                !_output.TryGet(1, out Quaternion hips))
                throw new InvalidDataException("Invalid reconstructed pose.");
            double maximum = Angle(hips);
            for (int i = 0; i < source.Length; i++)
                maximum = Math.Max(maximum, Angle(Quaternion.Inverse(source[i]) * values[i]));
            Record(maximum);
        }

        private static double Angle(Quaternion d)
        {
            double n = d.x * d.x + d.y * d.y + d.z * d.z;
            return 360 / Math.PI * Math.Atan2(Math.Sqrt(n), Math.Abs(d.w));
        }

        private void Record(double maximum)
        {
            if (!double.IsFinite(maximum)) throw new InvalidDataException("Non-finite reconstruction.");
            _error += maximum;
            _result.PeakError = Math.Max(_result.PeakError, maximum);
            if (maximum > _tolerance) _result.Violations++;
        }

        private bool RoundTrip()
        {
            _result.Frames++;
            long start = Stopwatch.GetTimestamp();
            bool ok = _encoder.TryEncode(_input, _packet, out int bytes);
            if (!ok && _retry)
            {
                _result.Retries++;
                _encoder.Search = PoseSearch.FitBudget;
                ok = _encoder.TryEncode(_input, _packet, out bytes);
                _encoder.Search = PoseSearch.Adaptive;
            }
            _encodeTicks += Stopwatch.GetTimestamp() - start;
            if (!ok) return false;
            start = Stopwatch.GetTimestamp();
            if (!_decoder.TryDecode(_packet, bytes, _output))
                throw new InvalidDataException($"Decode failed for {_result.Name} at sample {_result.Frames}.");
            _decodeTicks += Stopwatch.GetTimestamp() - start;
            _sizes.Add(bytes);
            _result.Selections[_encoder.LastCandidate]++;
            _bytes += bytes;
            return true;
        }

        internal ProfileResult Finish()
        {
            _sizes.Sort();
            _result.Accepted = _sizes.Count;
            _result.EncodeUs = _encodeTicks * 1e6 / Stopwatch.Frequency / _result.Frames;
            if (_sizes.Count == 0) return _result;
            _result.DecodeUs = _decodeTicks * 1e6 / Stopwatch.Frequency / _sizes.Count;
            _result.MeanBytes = (double)_bytes / _sizes.Count;
            _result.P95Bytes = _sizes[(int)Math.Ceiling(.95 * _sizes.Count) - 1];
            _result.P99Bytes = _sizes[(int)Math.Ceiling(.99 * _sizes.Count) - 1];
            _result.PeakBytes = _sizes[_sizes.Count - 1];
            _result.MeanFramePeakError = _error / _sizes.Count;
            return _result;
        }
    }
}
