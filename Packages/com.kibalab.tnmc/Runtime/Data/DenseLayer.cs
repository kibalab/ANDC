using System;
using System.Runtime.InteropServices;

namespace K13A.TNMC
{
    internal sealed class DenseLayer
    {
        private struct Block
        {
            internal float A, B, C, D, E, F, G, H;
        }

        private readonly Block[] _blocks;
        private readonly int _columns;
        private readonly int _rows;

        internal DenseLayer(float[] weights, int rows, int columns)
        {
            _columns = columns;
            _rows = rows;
            int stride = weights.Length / rows;
            _blocks = new Block[((rows + 7) / 8) * (columns + 1)];
            var packed = MemoryMarshal.Cast<Block, float>(_blocks.AsSpan());
            for (int row = 0; row < rows; row++)
            {
                int target = (row & ~7) * (columns + 1) + (row & 7);
                for (int j = 0; j <= columns; j++)
                    packed[target + j * 8] = weights[stride * row + j];
            }
        }

        internal void Run(float[] input, float[] output)
        {
            var blocks = _blocks;
            int cursor = 0;
            for (int row = 0; row < _rows; row += 8)
            {
                Block b = blocks[cursor++];
                float a0 = b.A, a1 = b.B, a2 = b.C, a3 = b.D;
                float a4 = b.E, a5 = b.F, a6 = b.G, a7 = b.H;
                int j = 0;
                for (; j + 3 < _columns; j += 4)
                {
                    ref readonly var w0 = ref blocks[cursor++];
                    ref readonly var w1 = ref blocks[cursor++];
                    ref readonly var w2 = ref blocks[cursor++];
                    ref readonly var w3 = ref blocks[cursor++];
                    float x0 = input[j], x1 = input[j + 1], x2 = input[j + 2], x3 = input[j + 3];
                    a0 = a0 + x0 * w0.A + x1 * w1.A + x2 * w2.A + x3 * w3.A;
                    a1 = a1 + x0 * w0.B + x1 * w1.B + x2 * w2.B + x3 * w3.B;
                    a2 = a2 + x0 * w0.C + x1 * w1.C + x2 * w2.C + x3 * w3.C;
                    a3 = a3 + x0 * w0.D + x1 * w1.D + x2 * w2.D + x3 * w3.D;
                    a4 = a4 + x0 * w0.E + x1 * w1.E + x2 * w2.E + x3 * w3.E;
                    a5 = a5 + x0 * w0.F + x1 * w1.F + x2 * w2.F + x3 * w3.F;
                    a6 = a6 + x0 * w0.G + x1 * w1.G + x2 * w2.G + x3 * w3.G;
                    a7 = a7 + x0 * w0.H + x1 * w1.H + x2 * w2.H + x3 * w3.H;
                }
                for (; j < _columns; j++)
                {
                    ref readonly var w = ref blocks[cursor++];
                    float x = input[j];
                    a0 += x * w.A;
                    a1 += x * w.B;
                    a2 += x * w.C;
                    a3 += x * w.D;
                    a4 += x * w.E;
                    a5 += x * w.F;
                    a6 += x * w.G;
                    a7 += x * w.H;
                }
                output[row] = a0;
                if (row + 1 < _rows) output[row + 1] = a1;
                if (row + 2 < _rows) output[row + 2] = a2;
                if (row + 3 < _rows) output[row + 3] = a3;
                if (row + 4 < _rows) output[row + 4] = a4;
                if (row + 5 < _rows) output[row + 5] = a5;
                if (row + 6 < _rows) output[row + 6] = a6;
                if (row + 7 < _rows) output[row + 7] = a7;
            }
        }
    }
}
