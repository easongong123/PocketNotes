using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PocketNotes
{
    internal static class QrPayload
    {
        // Model 2 block structure for versions 1–40, ordered L, M, Q, H.
        private static readonly int[,] EccSize = {
            { 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28,
                28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
            { 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26,
                26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28 },
            { 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30,
                28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
            { 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28,
                30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 }
        };
        private static readonly int[,] BlockCount = {
            { 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8,
                8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25 },
            { 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16,
                17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49 },
            { 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20,
                23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 56, 59, 62, 65, 68 },
            { 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25,
                25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81 }
        };
        private static readonly int[] FormatLevels = { 1, 0, 3, 2 };
        private const string AlphaNumeric = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static string Decode(bool[,] modules, int version)
        {
            int size = modules.GetLength(0);
            if (!FinderMatches(modules, 0, 0) || !FinderMatches(modules, size - 7, 0) || !FinderMatches(modules, 0, size - 7))
                return null;
            string text = Read(modules, version);
            if (text != null) return text;
            for (int y = 0; y < size; y++)
                for (int x = y + 1; x < size; x++)
                {
                    bool bit = modules[x, y];
                    modules[x, y] = modules[y, x];
                    modules[y, x] = bit;
                }
            return Read(modules, version);
        }

        private static bool FinderMatches(bool[,] m, int left, int top)
        {
            int wrong = 0;
            for (int y = 0; y < 7; y++)
                for (int x = 0; x < 7; x++)
                {
                    int distance = Math.Max(Math.Abs(x - 3), Math.Abs(y - 3));
                    if (m[left + x, top + y] != (distance != 2)) wrong++;
                }
            return wrong <= 8;
        }

        private static string Read(bool[,] modules, int version)
        {
            int format = Format(modules);
            if (format < 0) return null;
            int size = modules.GetLength(0);
            int level = FormatLevels[format >> 3];
            int mask = format & 7;
            var reserved = Reserved(size, version);
            int rawLength = ((16 * version + 128) * version + 64);
            if (version >= 2)
            {
                int alignmentCount = version / 7 + 2;
                rawLength -= (25 * alignmentCount - 10) * alignmentCount - 55;
                if (version >= 7) rawLength -= 36;
            }

            var raw = new byte[rawLength / 8];
            int offset = 0;
            bool upward = true;
            for (int edge = size - 1; edge > 0; edge -= 2)
            {
                if (edge == 6) edge = 5;
                for (int row = 0; row < size; row++)
                {
                    int y = upward ? size - 1 - row : row;
                    for (int x = edge; x >= edge - 1; x--)
                    {
                        if (reserved[x, y] || offset >= raw.Length * 8) continue;
                        if (modules[x, y] ^ Mask(mask, x, y)) raw[offset / 8] |= (byte)(128 >> (offset % 8));
                        offset++;
                    }
                }
                upward = !upward;
            }
            if (offset != raw.Length * 8) return null;
            var data = Unpack(raw, BlockCount[level, version - 1], EccSize[level, version - 1]);
            if (data == null) return null;
            try { return Segments(data, version); }
            catch (ArgumentException) { return null; }
            catch (InvalidDataException) { return null; }
        }

        private static bool[,] Reserved(int size, int version)
        {
            var result = new bool[size, size];
            Mark(result, 0, 0, 9, 9);
            Mark(result, size - 8, 0, 8, 9);
            Mark(result, 0, size - 8, 9, 8);
            Mark(result, 6, 0, 1, size);
            Mark(result, 0, 6, size, 1);
            if (version >= 2)
            {
                int count = version / 7 + 2;
                int spacing = 2 * ((8 * version + 3 * count + 5) / (4 * (count - 1)));
                var positions = new int[count];
                positions[0] = 6;
                for (int i = 1; i < count; i++) positions[i] = size - 7 - (count - 1 - i) * spacing;
                int last = positions.Length - 1;
                for (int i = 0; i <= last; i++)
                    for (int j = 0; j <= last; j++)
                    {
                        if ((i == 0 && (j == 0 || j == last)) || (i == last && j == 0)) continue;
                        Mark(result, positions[i] - 2, positions[j] - 2, 5, 5);
                    }
            }
            if (version >= 7)
            {
                Mark(result, size - 11, 0, 3, 6);
                Mark(result, 0, size - 11, 6, 3);
            }
            return result;
        }

        private static void Mark(bool[,] m, int x, int y, int width, int height)
        {
            for (int row = y; row < y + height; row++)
                for (int col = x; col < x + width; col++)
                    m[col, row] = true;
        }

        private static int Format(bool[,] m)
        {
            int size = m.GetLength(0);
            int first = 0, second = 0;
            for (int i = 0; i < 15; i++)
            {
                bool a = i < 8 ? m[8, i < 6 ? i : i + 1] : m[i == 8 ? 7 : 14 - i, 8];
                bool b = i < 8 ? m[size - 1 - i, 8] : m[8, size - 15 + i];
                if (a) first |= 1 << i;
                if (b) second |= 1 << i;
            }
            int best = -1, distance = 4;
            for (int code = 0; code < 32; code++)
            {
                int bch = code << 10;
                for (int bit = 14; bit >= 10; bit--)
                    if ((bch & (1 << bit)) != 0) bch ^= 0x537 << (bit - 10);
                int pattern = ((code << 10) | bch) ^ 0x5412;
                int errors = Math.Min(CountBits(pattern ^ first), CountBits(pattern ^ second));
                if (errors < distance) { best = code; distance = errors; }
            }
            return best;
        }

        private static int CountBits(int bits)
        {
            int count = 0;
            while (bits != 0) { count++; bits &= bits - 1; }
            return count;
        }

        private static bool Mask(int mask, int x, int y)
        {
            switch (mask)
            {
                case 0: return (x + y) % 2 == 0;
                case 1: return y % 2 == 0;
                case 2: return x % 3 == 0;
                case 3: return (x + y) % 3 == 0;
                case 4: return (y / 2 + x / 3) % 2 == 0;
                case 5: return x * y % 2 + x * y % 3 == 0;
                case 6: return (x * y % 2 + x * y % 3) % 2 == 0;
                default: return ((x + y) % 2 + x * y % 3) % 2 == 0;
            }
        }

        private static byte[] Unpack(byte[] raw, int numBlocks, int ecc)
        {
            int shortLen = raw.Length / numBlocks - ecc;
            int numShort = numBlocks - raw.Length % numBlocks;
            var blocks = new int[numBlocks][];
            for (int i = 0; i < numBlocks; i++) blocks[i] = new int[ecc + shortLen + (i < numShort ? 0 : 1)];
            int offset = 0;
            for (int column = 0; column <= shortLen; column++)
                foreach (int[] block in blocks)
                    if (column < block.Length - ecc) block[column] = raw[offset++];
            for (int column = 0; column < ecc; column++)
                foreach (int[] block in blocks)
                    block[block.Length - ecc + column] = raw[offset++];
            if (offset != raw.Length) return null;
            var data = new byte[raw.Length - numBlocks * ecc];
            offset = 0;
            foreach (int[] block in blocks)
            {
                if (!QrReedSolomon.Correct(block, ecc)) return null;
                for (int i = 0; i < block.Length - ecc; i++) data[offset++] = (byte)block[i];
            }
            return data;
        }

        private sealed class Bits
        {
            private readonly byte[] bytes;
            private int position;
            internal Bits(byte[] bytes) { this.bytes = bytes; }
            internal int Remaining { get { return bytes.Length * 8 - position; } }
            internal int Read(int count)
            {
                if (count > Remaining) throw new InvalidDataException();
                int result = 0;
                for (int i = 0; i < count; i++, position++)
                    result = (result << 1) | ((bytes[position / 8] >> (7 - position % 8)) & 1);
                return result;
            }
        }

        private static string Segments(byte[] data, int version)
        {
            var output = new StringBuilder();
            var bits = new Bits(data);
            Encoding charset = null;
            while (bits.Remaining >= 4)
            {
                int mode = bits.Read(4);
                if (mode == 0) break;
                if (mode == 7)
                {
                    int eci = bits.Read(8);
                    if ((eci & 0xC0) == 0x80) eci = ((eci & 0x3F) << 8) | bits.Read(8);
                    else if ((eci & 0xE0) == 0xC0) eci = ((eci & 0x1F) << 16) | bits.Read(16);
                    charset = Eci(eci);
                    if (charset == null) return null;
                    continue;
                }
                if (mode == 1)
                {
                    int count = bits.Read(version < 10 ? 10 : version < 27 ? 12 : 14);
                    while (count > 0)
                    {
                        int digits = Math.Min(count, 3);
                        int value = bits.Read(digits * 3 + 1);
                        if (value >= (digits == 3 ? 1000 : digits == 2 ? 100 : 10)) return null;
                        output.Append(value.ToString("D" + digits, CultureInfo.InvariantCulture));
                        count -= digits;
                    }
                }
                else if (mode == 2)
                {
                    int count = bits.Read(version < 10 ? 9 : version < 27 ? 11 : 13);
                    for (; count >= 2; count -= 2)
                    {
                        int pair = bits.Read(11);
                        if (pair >= 45 * 45) return null;
                        output.Append(AlphaNumeric[pair / 45]).Append(AlphaNumeric[pair % 45]);
                    }
                    if (count != 0)
                    {
                        int value = bits.Read(6);
                        if (value >= 45) return null;
                        output.Append(AlphaNumeric[value]);
                    }
                }
                else if (mode == 4)
                {
                    int count = bits.Read(version < 10 ? 8 : 16);
                    if (count > bits.Remaining / 8) return null;
                    var bytes = new byte[count];
                    for (int i = 0; i < count; i++) bytes[i] = (byte)bits.Read(8);
                    if (charset != null) output.Append(charset.GetString(bytes));
                    else
                    {
                        try { output.Append(Utf8.GetString(bytes)); }
                        catch (DecoderFallbackException) { output.Append(Encoding.GetEncoding(28591).GetString(bytes)); }
                    }
                }
                else if (mode == 8 || mode == 13)
                {
                    if (mode == 13 && bits.Read(4) != 1) return null;
                    int count = bits.Read(version < 10 ? 8 : version < 27 ? 10 : 12);
                    if (count > bits.Remaining / 13) return null;
                    var bytes = new byte[count * 2];
                    int divisor = mode == 8 ? 192 : 96;
                    for (int i = 0; i < count; i++)
                    {
                        int value = bits.Read(13);
                        int pair = ((value / divisor) << 8) | (value % divisor);
                        if (mode == 8) pair += pair < 0x1F00 ? 0x8140 : 0xC140;
                        else pair += pair < 0x0A00 ? 0xA1A1 : 0xA6A1;
                        bytes[i * 2] = (byte)(pair >> 8);
                        bytes[i * 2 + 1] = (byte)pair;
                    }
                    output.Append(Encoding.GetEncoding(mode == 8 ? 932 : 936).GetString(bytes));
                }
                else return null;
            }
            return output.Length != 0 ? output.ToString() : null;
        }

        private static Encoding Eci(int eci)
        {
            switch (eci)
            {
                case 0: case 2: return Encoding.GetEncoding(437);
                case 1: case 3: return Encoding.GetEncoding(28591);
                case 20: return Encoding.GetEncoding(932);
                case 23: return Encoding.GetEncoding(1252);
                case 25: return Encoding.BigEndianUnicode;
                case 26: return Utf8;
                case 27: return Encoding.ASCII;
                case 28: return Encoding.GetEncoding(950);
                case 29: return Encoding.GetEncoding(54936);
                case 30: return Encoding.GetEncoding(51949);
                default: return null;
            }
        }
    }

    internal static class QrReedSolomon
    {
        private static readonly int[] Exponent = new int[510];
        private static readonly int[] Logarithm = new int[256];

        static QrReedSolomon()
        {
            int value = 1;
            for (int i = 0; i < 255; i++)
            {
                Exponent[i] = Exponent[i + 255] = value;
                Logarithm[value] = i;
                value <<= 1;
                if (value >= 256) value ^= 0x11D;
            }
        }

        private static int Multiply(int a, int b)
        {
            return a == 0 || b == 0 ? 0 : Exponent[Logarithm[a] + Logarithm[b]];
        }

        private static int Divide(int a, int b)
        {
            return a == 0 ? 0 : Exponent[Logarithm[a] + 255 - Logarithm[b]];
        }

        private static int Evaluate(int[] coefficients, int x)
        {
            int value = 0;
            foreach (int coefficient in coefficients) value = Multiply(value, x) ^ coefficient;
            return value;
        }

        internal static bool Correct(int[] block, int ecc)
        {
            int[] syndromes = Enumerable.Range(0, ecc).Select(i => Evaluate(block, Exponent[i])).ToArray();
            if (syndromes.All(s => s == 0)) return true;

            // Berlekamp–Massey locates the errors. Solve for their values from the syndromes.
            var locator = new int[ecc + 1];
            var previous = new int[ecc + 1];
            locator[0] = previous[0] = 1;
            int degree = 0, shift = 1, priorError = 1;
            for (int i = 0; i < ecc; i++)
            {
                int discrepancy = syndromes[i];
                for (int j = 1; j <= degree; j++) discrepancy ^= Multiply(locator[j], syndromes[i - j]);
                if (discrepancy == 0) { shift++; continue; }
                int[] saved = (int[])locator.Clone();
                int factor = Divide(discrepancy, priorError);
                for (int j = 0; j + shift <= ecc; j++) locator[j + shift] ^= Multiply(previous[j], factor);
                if (degree * 2 <= i)
                {
                    degree = i + 1 - degree;
                    previous = saved;
                    priorError = discrepancy;
                    shift = 1;
                }
                else shift++;
            }
            if (degree == 0 || degree > ecc / 2) return false;
            var indices = new int[degree];
            int found = 0;
            for (int i = 0; i < block.Length && found < degree; i++)
            {
                int inverse = Exponent[255 - (block.Length - 1 - i)];
                int result = locator[degree];
                for (int j = degree - 1; j >= 0; j--) result = Multiply(result, inverse) ^ locator[j];
                if (result == 0) indices[found++] = i;
            }
            if (found != degree) return false;

            var equations = new int[degree, degree + 1];
            for (int row = 0; row < degree; row++)
            {
                for (int col = 0; col < degree; col++) equations[row, col] = Exponent[((block.Length - 1 - indices[col]) * row) % 255];
                equations[row, degree] = syndromes[row];
            }
            for (int col = 0; col < degree; col++)
            {
                int pivot = col;
                while (pivot < degree && equations[pivot, col] == 0) pivot++;
                if (pivot == degree) return false;
                for (int j = col; j <= degree; j++)
                {
                    int value = equations[pivot, j];
                    equations[pivot, j] = equations[col, j];
                    equations[col, j] = value;
                }
                int divisor = equations[col, col];
                for (int j = col; j <= degree; j++) equations[col, j] = Divide(equations[col, j], divisor);
                for (int row = 0; row < degree; row++)
                {
                    if (row == col) continue;
                    int factor = equations[row, col];
                    for (int j = col; j <= degree; j++) equations[row, j] ^= Multiply(factor, equations[col, j]);
                }
            }
            for (int i = 0; i < degree; i++) block[indices[i]] ^= equations[i, degree];
            return Enumerable.Range(0, ecc).All(i => Evaluate(block, Exponent[i]) == 0);
        }
    }
}
