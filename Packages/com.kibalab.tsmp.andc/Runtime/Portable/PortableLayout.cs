using System;
#if !COMPILER_UDONSHARP
using K13A.ANDC;
#endif

namespace K13A.TSMP.ANDC
{
    public static class PortableLayout
    {
        public const int Count = 0;
        public const int MaxSize = 1;
        public const int RawSize = 2;
        public const int HashLow = 3;
        public const int HashHigh = 4;
        public const int Columns = 5;
        public const int Adjustable = 6;
        public const int FixedBytes = 7;
        public const int First = FixedBytes + 26;
        public const int Step = 9;
        public const int Type = 0;
        public const int Offset = 1;
        public const int Capacity = 2;
        public const int Stride = 3;
        public const int Bits = 4;
        public const int Policy = 5;
        public const int Minimum = 6;
        public const int Maximum = 7;
        public const int Tolerance = 8;

        public static int Precision(int[] info, int at, int cap)
        {
            int bits = info[at + Bits];
            return info[at + Policy] == 2 && bits > cap ? cap : bits;
        }

        public static int Width(int type, int stride, int bits)
        {
            if (bits == 1) return 1;
            if (bits == 32) return stride * 8;
            if (type == 6 || type == 14) return 2 + 3 * bits;
            return bits * (stride / 4);
        }

#if !COMPILER_UDONSHARP
        public static int[] Bake(ANDCSchema schema)
        {
            if (schema == null || schema.Target != DecoderTarget.Portable)
                throw new ArgumentException("Udon requires a Portable profile.");
            var info = new int[First + Step * schema.Count];
            info[Count] = schema.Count;
            info[MaxSize] = schema.MaxPacketSize;
            info[RawSize] = schema.RawCapacity;
            info[HashLow] = unchecked((int)schema.Fingerprint);
            info[HashHigh] = unchecked((int)(schema.Fingerprint >> 32));
            for (int i = 0; i < schema.Count; i++)
            {
                int at = First + i * Step;
                var f = schema[i];
                info[at + Type] = (int)f.type;
                info[at + Offset] = schema.FieldOffset(i);
                info[at + Capacity] = schema.FieldCapacity(i);
                int stride = schema.FieldCapacity(i) / f.capacity;
                info[at + Stride] = stride;
                info[at + Bits] = schema.FieldBits(i);
                info[at + Policy] = (int)f.policy;
                info[at + Minimum] = BitConverter.SingleToInt32Bits(f.minimum);
                info[at + Maximum] = BitConverter.SingleToInt32Bits(f.maximum);
                info[at + Tolerance] = BitConverter.SingleToInt32Bits(f.tolerance);
                if (f.policy == CompressionPolicy.FixedBudget) info[Adjustable] = 1;
                if (f.type >= FieldType.UTF8String) { info[Columns]++; continue; }
                for (int cap = 2; cap <= 25; cap++)
                {
                    int bits = cap == 25 && f.type != FieldType.Bool ? 32 : Precision(info, at, cap);
                    info[FixedBytes + cap] += Width((int)f.type, stride, bits);
                }
            }
            for (int cap = 2; cap <= 25; cap++)
                info[FixedBytes + cap] = (info[FixedBytes + cap] + 7) / 8;
            return info;
        }
#endif
    }
}
