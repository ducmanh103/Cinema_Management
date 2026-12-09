using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace CinemaManagement.Helpers
{
    /// <summary>
    /// Bộ sinh mã QR chuẩn ISO/IEC 18004 (Version 1–6, ECC Level M, Byte mode)
    /// và xuất ảnh PNG 8-bit grayscale thuần C# không phụ thuộc thư viện ngoài.
    /// </summary>
    public static class PureQrCodeGenerator
    {
        private readonly record struct VersionSpec(
            int Version,
            int Size,
            int DataCodewordsPerBlock,
            int EcCodewordsPerBlock,
            int BlockCount,
            int[] AlignmentCenters,
            int RemainderBits);

        private static readonly VersionSpec[] Specs =
        {
            new(1, 21, 16, 10, 1, Array.Empty<int>(), 0),
            new(2, 25, 28, 16, 1, new[] { 6, 18 }, 7),
            new(3, 29, 44, 26, 1, new[] { 6, 22 }, 7),
            new(4, 33, 32, 18, 2, new[] { 6, 26 }, 7),
            new(5, 37, 43, 24, 2, new[] { 6, 30 }, 7),
            new(6, 41, 27, 16, 4, new[] { 6, 34 }, 7)
        };

        private static readonly byte[] GfExp = new byte[512];
        private static readonly byte[] GfLog = new byte[256];
        private static readonly uint[] Crc32Table = BuildCrc32Table();

        static PureQrCodeGenerator()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                GfExp[i] = (byte)x;
                GfLog[x] = (byte)i;
                x <<= 1;
                if ((x & 0x100) != 0)
                    x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++)
            {
                GfExp[i] = GfExp[i - 255];
            }
        }

        /// <summary>
        /// Tạo ma trận boolean QR (true = ô đen, false = ô trắng), chưa bao gồm quiet zone.
        /// </summary>
        public static bool[,] GenerateMatrix(string text)
        {
            if (string.IsNullOrEmpty(text))
                throw new ArgumentException("QR content cannot be empty.", nameof(text));

            byte[] payload = Encoding.UTF8.GetBytes(text);
            VersionSpec spec = SelectVersion(payload.Length);
            byte[] codewords = BuildAllCodewords(payload, spec);

            int size = spec.Size;
            bool[,] modules = new bool[size, size];
            bool[,] isFunction = new bool[size, size];

            DrawFunctionPatterns(modules, isFunction, spec);
            PlaceCodewords(modules, isFunction, codewords, spec);

            int bestMask = 0;
            int lowestPenalty = int.MaxValue;
            bool[,]? bestModules = null;

            for (int mask = 0; mask < 8; mask++)
            {
                var candidate = (bool[,])modules.Clone();
                ApplyMask(candidate, isFunction, mask);
                WriteFormatBits(candidate, mask);
                int penalty = CalculatePenalty(candidate);
                if (penalty < lowestPenalty)
                {
                    lowestPenalty = penalty;
                    bestMask = mask;
                    bestModules = candidate;
                }
            }

            return bestModules!;
        }

        /// <summary>
        /// Tạo dữ liệu ảnh PNG hợp lệ có vùng đệm trắng 4 module xung quanh.
        /// </summary>
        public static byte[] GeneratePng(string text, int pixelsPerModule = 8)
        {
            if (pixelsPerModule < 1) pixelsPerModule = 1;
            bool[,] matrix = GenerateMatrix(text);
            int qrSize = matrix.GetLength(0);
            const int quiet = 4;
            int totalModules = qrSize + quiet * 2;
            int imgSize = totalModules * pixelsPerModule;

            // Grayscale 8-bit raw scanlines (1 filter byte + imgSize pixel bytes per row)
            byte[] rawScanlines = new byte[imgSize * (1 + imgSize)];
            int pos = 0;
            for (int y = 0; y < imgSize; y++)
            {
                rawScanlines[pos++] = 0; // Filter type None
                int my = y / pixelsPerModule - quiet;
                bool inY = my >= 0 && my < qrSize;
                for (int x = 0; x < imgSize; x++)
                {
                    int mx = x / pixelsPerModule - quiet;
                    bool isDark = inY && mx >= 0 && mx < qrSize && matrix[my, mx];
                    rawScanlines[pos++] = isDark ? (byte)0x00 : (byte)0xFF;
                }
            }

            byte[] compressedIdat;
            using (var ms = new MemoryStream())
            {
                using (var zlib = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                {
                    zlib.Write(rawScanlines, 0, rawScanlines.Length);
                }
                compressedIdat = ms.ToArray();
            }

            using var png = new MemoryStream();
            // PNG Signature
            png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

            // IHDR: width, height, bit depth 8, color type 0 (grayscale), compression 0, filter 0, interlace 0
            byte[] ihdr = new byte[13];
            WriteUInt32BigEndian(ihdr, 0, (uint)imgSize);
            WriteUInt32BigEndian(ihdr, 4, (uint)imgSize);
            ihdr[8] = 8;
            ihdr[9] = 0;
            ihdr[10] = 0;
            ihdr[11] = 0;
            ihdr[12] = 0;
            WritePngChunk(png, "IHDR", ihdr);
            WritePngChunk(png, "IDAT", compressedIdat);
            WritePngChunk(png, "IEND", Array.Empty<byte>());

            return png.ToArray();
        }

        private static VersionSpec SelectVersion(int byteLength)
        {
            foreach (var spec in Specs)
            {
                int totalDataBytes = spec.DataCodewordsPerBlock * spec.BlockCount;
                // Byte mode header: 4 bits mode + 8 bits count = 12 bits; plus payload*8 bits; rounded to bytes
                int requiredBits = 4 + 8 + byteLength * 8;
                if (requiredBits <= totalDataBytes * 8)
                    return spec;
            }
            throw new ArgumentException($"QR content too long ({byteLength} bytes). Max supported is 106 bytes.");
        }

        private static byte[] BuildAllCodewords(byte[] payload, VersionSpec spec)
        {
            int totalDataCodewords = spec.DataCodewordsPerBlock * spec.BlockCount;
            var bits = new List<bool>(totalDataCodewords * 8);

            // Mode indicator: Byte mode = 0100
            AppendBits(bits, 0b0100, 4);
            // Character count indicator (8 bits for Versions 1..9)
            AppendBits(bits, payload.Length, 8);
            // Payload bytes
            foreach (byte b in payload)
                AppendBits(bits, b, 8);

            // Terminator (up to 4 zero bits)
            int maxBits = totalDataCodewords * 8;
            int terminatorLen = Math.Min(4, maxBits - bits.Count);
            for (int i = 0; i < terminatorLen; i++)
                bits.Add(false);

            // Pad to byte boundary
            while (bits.Count % 8 != 0)
                bits.Add(false);

            byte[] dataBytes = new byte[totalDataCodewords];
            int byteIdx = 0;
            for (int i = 0; i < bits.Count; i += 8)
            {
                byte val = 0;
                for (int b = 0; b < 8; b++)
                    val = (byte)((val << 1) | (bits[i + b] ? 1 : 0));
                dataBytes[byteIdx++] = val;
            }

            // Pad codewords alternating 0xEC and 0x11
            byte[] padBytes = { 0xEC, 0x11 };
            int padToggle = 0;
            while (byteIdx < totalDataCodewords)
            {
                dataBytes[byteIdx++] = padBytes[padToggle];
                padToggle ^= 1;
            }

            // Split into equal blocks & compute Reed-Solomon EC
            byte[] rsGen = BuildReedSolomonGenerator(spec.EcCodewordsPerBlock);
            var dataBlocks = new byte[spec.BlockCount][];
            var ecBlocks = new byte[spec.BlockCount][];
            int offset = 0;
            for (int blk = 0; blk < spec.BlockCount; blk++)
            {
                dataBlocks[blk] = new byte[spec.DataCodewordsPerBlock];
                Array.Copy(dataBytes, offset, dataBlocks[blk], 0, spec.DataCodewordsPerBlock);
                offset += spec.DataCodewordsPerBlock;
                ecBlocks[blk] = ComputeReedSolomonRemainder(dataBlocks[blk], rsGen);
            }

            // Interleave data codewords, then EC codewords
            var result = new byte[totalDataCodewords + spec.EcCodewordsPerBlock * spec.BlockCount];
            int rIdx = 0;
            for (int i = 0; i < spec.DataCodewordsPerBlock; i++)
                for (int blk = 0; blk < spec.BlockCount; blk++)
                    result[rIdx++] = dataBlocks[blk][i];

            for (int i = 0; i < spec.EcCodewordsPerBlock; i++)
                for (int blk = 0; blk < spec.BlockCount; blk++)
                    result[rIdx++] = ecBlocks[blk][i];

            return result;
        }

        private static void AppendBits(List<bool> bits, int value, int length)
        {
            for (int i = length - 1; i >= 0; i--)
                bits.Add(((value >> i) & 1) != 0);
        }

        private static byte GfMul(byte a, byte b)
        {
            if (a == 0 || b == 0) return 0;
            return GfExp[GfLog[a] + GfLog[b]];
        }

        private static byte[] BuildReedSolomonGenerator(int degree)
        {
            byte[] poly = { 1 };
            for (int i = 0; i < degree; i++)
            {
                byte[] next = new byte[poly.Length + 1];
                byte factor = GfExp[i];
                for (int j = 0; j < poly.Length; j++)
                {
                    next[j] ^= poly[j];
                    next[j + 1] ^= GfMul(poly[j], factor);
                }
                poly = next;
            }
            return poly;
        }

        private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] generator)
        {
            int ecLen = generator.Length - 1;
            byte[] rem = new byte[ecLen];
            foreach (byte b in data)
            {
                byte factor = (byte)(b ^ rem[0]);
                Array.Copy(rem, 1, rem, 0, ecLen - 1);
                rem[ecLen - 1] = 0;
                for (int j = 0; j < ecLen; j++)
                    rem[j] ^= GfMul(generator[j + 1], factor);
            }
            return rem;
        }

        private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, VersionSpec spec)
        {
            int size = spec.Size;

            // Finder patterns + separators
            DrawFinderPattern(modules, isFunction, 0, 0);
            DrawFinderPattern(modules, isFunction, 0, size - 7);
            DrawFinderPattern(modules, isFunction, size - 7, 0);

            // Timing patterns
            for (int i = 8; i < size - 8; i++)
            {
                bool dark = (i % 2) == 0;
                SetFunctionModule(modules, isFunction, 6, i, dark);
                SetFunctionModule(modules, isFunction, i, 6, dark);
            }

            // Alignment patterns
            int[] centers = spec.AlignmentCenters;
            foreach (int cy in centers)
            {
                foreach (int cx in centers)
                {
                    if ((cy == 6 && cx == 6) ||
                        (cy == 6 && cx == size - 7) ||
                        (cy == size - 7 && cx == 6))
                        continue;

                    DrawAlignmentPattern(modules, isFunction, cy, cx);
                }
            }

            // Dark module
            SetFunctionModule(modules, isFunction, 4 * spec.Version + 9, 8, true);

            // Reserve format information areas (will be overwritten after masking)
            for (int i = 0; i < 9; i++)
            {
                if (i != 6)
                {
                    SetFunctionModule(modules, isFunction, 8, i, false);
                    SetFunctionModule(modules, isFunction, i, 8, false);
                }
            }
            for (int i = 0; i < 8; i++)
                SetFunctionModule(modules, isFunction, 8, size - 1 - i, false);
            for (int i = 0; i < 7; i++)
                SetFunctionModule(modules, isFunction, size - 1 - i, 8, false);
        }

        private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int top, int left)
        {
            int size = modules.GetLength(0);
            for (int dy = -1; dy <= 7; dy++)
            {
                for (int dx = -1; dx <= 7; dx++)
                {
                    int y = top + dy;
                    int x = left + dx;
                    if (y < 0 || y >= size || x < 0 || x >= size) continue;

                    bool dark = dy >= 0 && dy <= 6 && dx >= 0 && dx <= 6 &&
                                (dy == 0 || dy == 6 || dx == 0 || dx == 6 ||
                                 (dy >= 2 && dy <= 4 && dx >= 2 && dx <= 4));
                    SetFunctionModule(modules, isFunction, y, x, dark);
                }
            }
        }

        private static void DrawAlignmentPattern(bool[,] modules, bool[,] isFunction, int cy, int cx)
        {
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    bool dark = Math.Max(Math.Abs(dy), Math.Abs(dx)) != 1;
                    SetFunctionModule(modules, isFunction, cy + dy, cx + dx, dark);
                }
            }
        }

        private static void SetFunctionModule(bool[,] modules, bool[,] isFunction, int y, int x, bool dark)
        {
            modules[y, x] = dark;
            isFunction[y, x] = true;
        }

        private static void PlaceCodewords(bool[,] modules, bool[,] isFunction, byte[] codewords, VersionSpec spec)
        {
            int size = spec.Size;
            int totalBits = codewords.Length * 8 + spec.RemainderBits;
            int bitIndex = 0;

            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? size - 1 - vert : vert;

                        if (!isFunction[y, x] && bitIndex < totalBits)
                        {
                            bool bit = false;
                            if (bitIndex < codewords.Length * 8)
                            {
                                byte cw = codewords[bitIndex >> 3];
                                bit = ((cw >> (7 - (bitIndex & 7))) & 1) != 0;
                            }
                            modules[y, x] = bit;
                            bitIndex++;
                        }
                    }
                }
            }
        }

        private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask)
        {
            int size = modules.GetLength(0);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (isFunction[y, x]) continue;
                    bool invert = mask switch
                    {
                        0 => (y + x) % 2 == 0,
                        1 => y % 2 == 0,
                        2 => x % 3 == 0,
                        3 => (y + x) % 3 == 0,
                        4 => (y / 2 + x / 3) % 2 == 0,
                        5 => (y * x) % 2 + (y * x) % 3 == 0,
                        6 => ((y * x) % 2 + (y * x) % 3) % 2 == 0,
                        7 => ((y + x) % 2 + (y * x) % 3) % 2 == 0,
                        _ => false
                    };
                    if (invert) modules[y, x] = !modules[y, x];
                }
            }
        }

        private static void WriteFormatBits(bool[,] modules, int mask)
        {
            int size = modules.GetLength(0);
            // ECC Level M = 00
            int data = (0b00 << 3) | mask;
            int rem = data;
            for (int i = 0; i < 10; i++)
                rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
            int bits = ((data << 10) | rem) ^ 0x5412;

            // First copy (around top-left finder: bit 14 at [8,0] down to bit 0 at [0,8])
            for (int i = 0; i <= 5; i++)
                modules[8, i] = ((bits >> (14 - i)) & 1) != 0;
            modules[8, 7] = ((bits >> 8) & 1) != 0;
            modules[8, 8] = ((bits >> 7) & 1) != 0;
            modules[7, 8] = ((bits >> 6) & 1) != 0;
            for (int i = 0; i <= 5; i++)
                modules[i, 8] = ((bits >> i) & 1) != 0;

            // Second copy (bottom-left col 8: bits 14..8; top-right row 8: bits 7..0)
            for (int i = 0; i < 7; i++)
                modules[size - 1 - i, 8] = ((bits >> (14 - i)) & 1) != 0;
            for (int i = 0; i < 8; i++)
                modules[8, size - 8 + i] = ((bits >> (7 - i)) & 1) != 0;
        }

        private static int CalculatePenalty(bool[,] modules)
        {
            int size = modules.GetLength(0);
            int penalty = 0;

            // N1: 5+ consecutive same-color modules in row/col
            for (int y = 0; y < size; y++)
            {
                int runLen = 1;
                for (int x = 1; x < size; x++)
                {
                    if (modules[y, x] == modules[y, x - 1])
                    {
                        runLen++;
                        if (runLen == 5) penalty += 3;
                        else if (runLen > 5) penalty += 1;
                    }
                    else runLen = 1;
                }
            }
            for (int x = 0; x < size; x++)
            {
                int runLen = 1;
                for (int y = 1; y < size; y++)
                {
                    if (modules[y, x] == modules[y - 1, x])
                    {
                        runLen++;
                        if (runLen == 5) penalty += 3;
                        else if (runLen > 5) penalty += 1;
                    }
                    else runLen = 1;
                }
            }

            // N2: 2x2 blocks of same color
            for (int y = 0; y < size - 1; y++)
            {
                for (int x = 0; x < size - 1; x++)
                {
                    bool c = modules[y, x];
                    if (modules[y, x + 1] == c && modules[y + 1, x] == c && modules[y + 1, x + 1] == c)
                        penalty += 3;
                }
            }

            // N3: 1:1:3:1:1 finder-like patterns with 4 light modules on either side
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x <= size - 11; x++)
                {
                    if (MatchesFinderPatternHorizontal(modules, y, x))
                        penalty += 40;
                }
            }
            for (int x = 0; x < size; x++)
            {
                for (int y = 0; y <= size - 11; y++)
                {
                    if (MatchesFinderPatternVertical(modules, y, x))
                        penalty += 40;
                }
            }

            // N4: dark ratio deviation from 50%
            int darkCount = 0;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    if (modules[y, x]) darkCount++;
            int total = size * size;
            int k = Math.Abs(darkCount * 20 - total * 10) / total;
            penalty += k * 10;

            return penalty;
        }

        private static bool MatchesFinderPatternHorizontal(bool[,] m, int y, int x)
        {
            // Dark-Light-Dark-Dark-Dark-Light-Dark followed by 4 Light, or preceded by 4 Light
            bool a = m[y, x] && !m[y, x + 1] && m[y, x + 2] && m[y, x + 3] && m[y, x + 4] && !m[y, x + 5] && m[y, x + 6]
                     && !m[y, x + 7] && !m[y, x + 8] && !m[y, x + 9] && !m[y, x + 10];
            bool b = !m[y, x] && !m[y, x + 1] && !m[y, x + 2] && !m[y, x + 3]
                     && m[y, x + 4] && !m[y, x + 5] && m[y, x + 6] && m[y, x + 7] && m[y, x + 8] && !m[y, x + 9] && m[y, x + 10];
            return a || b;
        }

        private static bool MatchesFinderPatternVertical(bool[,] m, int y, int x)
        {
            bool a = m[y, x] && !m[y + 1, x] && m[y + 2, x] && m[y + 3, x] && m[y + 4, x] && !m[y + 5, x] && m[y + 6, x]
                     && !m[y + 7, x] && !m[y + 8, x] && !m[y + 9, x] && !m[y + 10, x];
            bool b = !m[y, x] && !m[y + 1, x] && !m[y + 2, x] && !m[y + 3, x]
                     && m[y + 4, x] && !m[y + 5, x] && m[y + 6, x] && m[y + 7, x] && m[y + 8, x] && !m[y + 9, x] && m[y + 10, x];
            return a || b;
        }

        private static void WritePngChunk(Stream output, string type, byte[] data)
        {
            byte[] lenBytes = new byte[4];
            WriteUInt32BigEndian(lenBytes, 0, (uint)data.Length);
            output.Write(lenBytes);

            byte[] typeBytes = Encoding.ASCII.GetBytes(type);
            output.Write(typeBytes);
            if (data.Length > 0) output.Write(data);

            uint crc = 0xFFFFFFFFu;
            crc = UpdateCrc32(crc, typeBytes);
            crc = UpdateCrc32(crc, data);
            crc ^= 0xFFFFFFFFu;

            byte[] crcBytes = new byte[4];
            WriteUInt32BigEndian(crcBytes, 0, crc);
            output.Write(crcBytes);
        }

        private static void WriteUInt32BigEndian(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)(value >> 24);
            buf[offset + 1] = (byte)(value >> 16);
            buf[offset + 2] = (byte)(value >> 8);
            buf[offset + 3] = (byte)value;
        }

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
                table[i] = c;
            }
            return table;
        }

        private static uint UpdateCrc32(uint crc, byte[] data)
        {
            foreach (byte b in data)
                crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
