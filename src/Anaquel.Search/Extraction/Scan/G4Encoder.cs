using System;
using System.Collections.Generic;
using System.IO;

namespace Anaquel.Search.Scan
{
    /// <summary>
    /// CCITT Group 4 (T.6) encoder for 1-bit images: the fax compression every PDF reader decodes (/CCITTFaxDecode, /K -1). For the ink mask of a scanned
    /// text page it is typically 35–40 % smaller than Flate and needs no extra library.
    /// </summary>
    public static class G4Encoder
    {
        // Run-length code words (T.4 tables) as bit strings; built once into (code, length) pairs
        static readonly string[] WhiteTerminating =
        {
            "00110101","000111","0111","1000","1011","1100","1110","1111","10011","10100","00111","01000","001000","000011","110100","110101",
            "101010","101011","0100111","0001100","0001000","0010111","0000011","0000100","0101000","0101011","0010011","0100100","0011000","00000010","00000011","00011010",
            "00011011","00010010","00010011","00010100","00010101","00010110","00010111","00101000","00101001","00101010","00101011","00101100","00101101","00000100","00000101","00001010",
            "00001011","01010010","01010011","01010100","01010101","00100100","00100101","01011000","01011001","01011010","01011011","01001010","01001011","00110010","00110011","00110100",
        };
        static readonly string[] WhiteMakeup =
        {
            "11011","10010","010111","0110111","00110110","00110111","01100100","01100101","01101000","01100111","011001100","011001101","011010010","011010011","011010100","011010101",
            "011010110","011010111","011011000","011011001","011011010","011011011","010011000","010011001","010011010","011000","010011011",
        };
        static readonly string[] BlackTerminating =
        {
            "0000110111","010","11","10","011","0011","0010","00011","000101","000100","0000100","0000101","0000111","00000100","00000111","000011000",
            "0000010111","0000011000","0000001000","00001100111","00001101000","00001101100","00000110111","00000101000","00000010111","00000011000","000011001010","000011001011","000011001100","000011001101","000001101000","000001101001",
            "000001101010","000001101011","000011010010","000011010011","000011010100","000011010101","000011010110","000011010111","000001101100","000001101101","000011011010","000011011011","000001010100","000001010101","000001010110","000001010111",
            "000001100100","000001100101","000001010010","000001010011","000000100100","000000110111","000000111000","000000100111","000000101000","000001011000","000001011001","000000101011","000000101100","000001011010","000001100110","000001100111",
        };
        static readonly string[] BlackMakeup =
        {
            "0000001111","000011001000","000011001001","000001011011","000000110011","000000110100","000000110101","0000001101100","0000001101101","0000001001010","0000001001011","0000001001100","0000001001101","0000001110010","0000001110011","0000001110100",
            "0000001110101","0000001110110","0000001110111","0000001010010","0000001010011","0000001010100","0000001010101","0000001011010","0000001011011","0000001100100","0000001100101",
        };
        // 1792 … 2560 in steps of 64, the same for both colours
        static readonly string[] ExtendedMakeup =
        {
            "00000001000","00000001100","00000001101","000000010010","000000010011","000000010100","000000010101","000000010110","000000010111","000000011100","000000011101","000000011110","000000011111",
        };

        sealed class Code { public uint Bits; public int Length; }

        static Code Make(string bits) { return new Code { Bits = Convert.ToUInt32(bits, 2), Length = bits.Length }; }
        static Code[] MakeAll(string[] bits) { var all = new Code[bits.Length]; for (var i = 0; i < bits.Length; i++) all[i] = Make(bits[i]); return all; }

        static readonly Code[] WhiteTerm = MakeAll(WhiteTerminating), WhiteMake = MakeAll(WhiteMakeup), BlackTerm = MakeAll(BlackTerminating), BlackMake = MakeAll(BlackMakeup), ExtendedMake = MakeAll(ExtendedMakeup);

        sealed class BitWriter
        {
            readonly MemoryStream _out = new MemoryStream();
            int _current, _count;

            public void Write(Code code) { Write(code.Bits, code.Length); }

            public void Write(uint bits, int length)
            {
                for (var i = length - 1; i >= 0; i--)
                {
                    _current = (_current << 1) | (int)((bits >> i) & 1);
                    if (++_count == 8) { _out.WriteByte((byte)_current); _current = 0; _count = 0; }
                }
            }

            public byte[] Finish()
            {
                if (_count > 0) { _out.WriteByte((byte)(_current << (8 - _count))); _current = 0; _count = 0; }
                return _out.ToArray();
            }
        }

        /// <param name="rows">Packed rows, most significant bit first, 1 = black (ink); each row padded to a whole byte.</param>
        public static byte[] Encode(byte[] rows, int width, int height)
        {
            var stride = (width + 7) / 8;
            var writer = new BitWriter();
            var reference = new List<int>(); // changing elements of the line above; the first «line» is all white
            var coding = new List<int>();
            for (var y = 0; y < height; y++)
            {
                Changes(rows, y * stride, width, coding);
                EncodeLine(writer, reference, coding, width);
                var swap = reference; reference = coding; coding = swap;
            }
            writer.Write(1, 12); writer.Write(1, 12); // end of facsimile block
            return writer.Finish();
        }

        /// <summary>Positions where the colour changes along a row, starting from an imaginary white pixel before the first one; three sentinels at the width close the list.</summary>
        static void Changes(byte[] rows, int offset, int width, List<int> list)
        {
            list.Clear();
            var previous = 0;
            for (var x = 0; x < width; x++)
            {
                var bit = (rows[offset + (x >> 3)] >> (7 - (x & 7))) & 1;
                if (bit != previous) { list.Add(x); previous = bit; }
            }
            list.Add(width); list.Add(width); list.Add(width);
        }

        static void EncodeLine(BitWriter w, List<int> reference, List<int> coding, int width)
        {
            var a0 = -1;
            var color = 0; // 0 = white, 1 = black
            while (a0 < width)
            {
                var i1 = 0; while (coding[i1] <= a0) i1++;
                int a1 = coding[i1], a2 = i1 + 1 < coding.Count ? coding[i1 + 1] : width;

                // b1: first change on the reference line to the right of a0 that turns to the opposite colour of the current one (even index = to black, odd = to white)
                var j = 0;
                while (j < reference.Count && (reference[j] <= a0 || (j & 1) != color)) j++;
                int b1 = j < reference.Count ? reference[j] : width, b2 = j + 1 < reference.Count ? reference[j + 1] : width;

                if (b2 < a1)
                {
                    w.Write(1, 4); // pass mode: 0001
                    a0 = b2;
                }
                else if (Math.Abs(a1 - b1) <= 3)
                {
                    switch (a1 - b1)
                    {
                        case 0: w.Write(1, 1); break;
                        case 1: w.Write(3, 3); break;      // 011
                        case 2: w.Write(3, 6); break;      // 000011
                        case 3: w.Write(3, 7); break;      // 0000011
                        case -1: w.Write(2, 3); break;     // 010
                        case -2: w.Write(2, 6); break;     // 000010
                        default: w.Write(2, 7); break;     // 0000010
                    }
                    a0 = a1;
                    color ^= 1;
                }
                else
                {
                    w.Write(1, 3); // horizontal mode: 001, then two runs
                    var start = a0 < 0 ? 0 : a0;
                    WriteRun(w, a1 - start, color);
                    WriteRun(w, a2 - a1, color ^ 1);
                    a0 = a2;
                }
            }
        }

        static void WriteRun(BitWriter w, int length, int color)
        {
            var make = color == 0 ? WhiteMake : BlackMake;
            var term = color == 0 ? WhiteTerm : BlackTerm;
            while (length >= 2560) { w.Write(ExtendedMake[ExtendedMake.Length - 1]); length -= 2560; }
            if (length >= 1792) { var k = length / 64 * 64; w.Write(ExtendedMake[(k - 1792) / 64]); length -= k; }
            else if (length >= 64) { var k = length / 64; w.Write(make[k - 1]); length -= k * 64; }
            w.Write(term[length]);
        }
    }
}
