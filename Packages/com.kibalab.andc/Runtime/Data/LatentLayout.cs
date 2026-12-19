using System;

namespace K13A.ANDC
{
    public enum PoseSearch { Standard = 0, Compact = 1, Lean = 2, Fine = 3, FitBudget = 4, Smallest = 5, Adaptive = 6 }

    internal sealed class LatentLayout
    {
        internal readonly byte[] Widths;
        internal readonly int Size;
        internal readonly int MinimumSize;

        internal LatentLayout(ANDCVectorModel model, PoseSearch profile)
        {
            Widths = (byte[])model.Widths.Clone();
            int bits = 8 * ((model.LatentSize + 15) / 16);
            for (int i = 0; i < Widths.Length; i++)
            {
                int delta = profile switch
                {
                    PoseSearch.Standard => 0,
                    PoseSearch.Compact => i >= Widths.Length - 8 ? -1 : 0,
                    PoseSearch.Lean => -1,
                    PoseSearch.Fine => 1,
                    _ => throw new ArgumentOutOfRangeException(nameof(profile))
                };
                Widths[i] = (byte)Math.Clamp(Widths[i] + delta, 2, 12);
                bits += 4 * Widths[i];
            }
            Size = profile == PoseSearch.Standard ? model.LatentBytes : (bits + 7) / 8;
            MinimumSize = Size - Math.Clamp((model.LatentSize + 15) / 16 - 2, 0, 3);
        }
    }
}
