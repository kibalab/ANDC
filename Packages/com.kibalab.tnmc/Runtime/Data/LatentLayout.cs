using System;

namespace K13A.TNMC
{
    public enum PoseSearch { Standard, Compact, Lean, Fine, FitBudget, Smallest, Adaptive }

    internal sealed class LatentLayout
    {
        internal readonly byte[] Widths;
        internal readonly int Size;

        internal LatentLayout(TNMCVectorModel model, int profile)
        {
            Widths = (byte[])model.Widths.Clone();
            int bits = 8 * ((model.LatentSize + 15) / 16);
            for (int i = 0; i < Widths.Length; i++)
            {
                int delta = profile == 3 ? 1 : profile == 2 || profile == 1 && i >= Widths.Length - 8 ? -1 : 0;
                Widths[i] = (byte)Math.Clamp(Widths[i] + delta, 2, 12);
                bits += 4 * Widths[i];
            }
            Size = profile == 0 ? model.LatentBytes : (bits + 7) / 8;
        }
    }
}
