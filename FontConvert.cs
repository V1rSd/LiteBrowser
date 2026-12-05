using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace LiteBrowser
{
    /// <summary>
    /// Превращает файлы шрифтов в обычный sfnt (TTF/OTF), который понимает WPF.
    /// ttf / otf / ttc — без изменений; woff, woff2, eot (без MTX-сжатия) — распаковываются.
    /// </summary>
    public static class FontConvert
    {
        // Возвращает данные шрифта и подходящее расширение (.ttf / .otf / .ttc)
        public static (byte[] Data, string Ext) ToSfnt(byte[] d, string ext)
        {
            ext = ext.ToLowerInvariant();
            if (ext == ".svg" || (d.Length > 5 && d[0] == '<') || (d.Length > 5 && d[0] == 0xEF && d[3] == '<'))
                throw new NotSupportedException("SVG-шрифты не поддерживаются Windows (WPF). Выберите .ttf, .otf, .woff, .woff2 или .eot.");
            if (d.Length < 12) throw new InvalidDataException("Файл слишком короткий.");

            uint sig = U32(d, 0);
            byte[] sfnt;
            if (sig == 0x774F4646) sfnt = FromWoff(d);          // 'wOFF'
            else if (sig == 0x774F4632) sfnt = FromWoff2(d);    // 'wOF2'
            else if (ext == ".eot") sfnt = FromEot(d);
            else sfnt = d;

            uint f = U32(sfnt, 0);
            string outExt = f == 0x4F54544F ? ".otf" : f == 0x74746366 ? ".ttc" : ".ttf";
            return (sfnt, outExt);
        }

        // ---------------- helpers ----------------
        static uint U32(byte[] d, int o) => (uint)(d[o] << 24 | d[o + 1] << 16 | d[o + 2] << 8 | d[o + 3]);
        static int U16(byte[] d, int o) => d[o] << 8 | d[o + 1];
        static string Tag(byte[] d, int o) => Encoding.ASCII.GetString(d, o, 4);

        static void P16(List<byte> o, int v) { o.Add((byte)(v >> 8)); o.Add((byte)v); }
        static void P32(List<byte> o, uint v) { o.Add((byte)(v >> 24)); o.Add((byte)(v >> 16)); o.Add((byte)(v >> 8)); o.Add((byte)v); }

        static uint Checksum(byte[] d)
        {
            uint sum = 0;
            int n = d.Length;
            for (int i = 0; i < n; i += 4)
            {
                uint w = 0;
                for (int k = 0; k < 4; k++) w = (w << 8) | (i + k < n ? d[i + k] : (uint)0);
                sum = unchecked(sum + w);
            }
            return sum;
        }

        static byte[] Inflate(byte[] d, int off, int comp)
        {
            using var src = new MemoryStream(d, off, comp);
            using var z = new ZLibStream(src, CompressionMode.Decompress);
            using var ms = new MemoryStream();
            z.CopyTo(ms);
            return ms.ToArray();
        }

        static byte[] BuildSfnt(uint flavor, SortedDictionary<string, byte[]> tables)
        {
            int n = tables.Count;
            int es = 0;
            while ((1 << (es + 1)) <= n) es++;
            int searchRange = 16 * (1 << es);
            int rangeShift = 16 * n - searchRange;

            var o = new List<byte>();
            P32(o, flavor);
            P16(o, n); P16(o, searchRange); P16(o, es); P16(o, rangeShift);

            int offset = 12 + 16 * n;
            var bodies = new List<byte[]>();
            int headOffset = -1;
            foreach (var kv in tables)
            {
                byte[] data = kv.Value;
                if (kv.Key == "head" && data.Length >= 12)
                {
                    data = (byte[])data.Clone();
                    data[8] = data[9] = data[10] = data[11] = 0;
                    headOffset = offset;
                }
                o.AddRange(Encoding.ASCII.GetBytes(kv.Key.PadRight(4)));
                P32(o, Checksum(data));
                P32(o, (uint)offset);
                P32(o, (uint)data.Length);
                bodies.Add(data);
                offset += (data.Length + 3) & ~3;
            }
            foreach (var b in bodies)
            {
                o.AddRange(b);
                int pad = ((b.Length + 3) & ~3) - b.Length;
                for (int i = 0; i < pad; i++) o.Add(0);
            }
            var file = o.ToArray();
            if (headOffset >= 0)
            {
                uint adj = unchecked(0xB1B0AFBAu - Checksum(file));
                file[headOffset + 8] = (byte)(adj >> 24);
                file[headOffset + 9] = (byte)(adj >> 16);
                file[headOffset + 10] = (byte)(adj >> 8);
                file[headOffset + 11] = (byte)adj;
            }
            return file;
        }

        // ---------------- WOFF ----------------
        static byte[] FromWoff(byte[] d)
        {
            uint flavor = U32(d, 4);
            int n = U16(d, 12);
            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            for (int i = 0; i < n; i++)
            {
                int o = 44 + 20 * i;
                string tag = Tag(d, o);
                int off = (int)U32(d, o + 4), comp = (int)U32(d, o + 8), orig = (int)U32(d, o + 12);
                if (comp < orig) tables[tag] = Inflate(d, off, comp);
                else
                {
                    var t = new byte[orig];
                    Array.Copy(d, off, t, 0, orig);
                    tables[tag] = t;
                }
            }
            return BuildSfnt(flavor, tables);
        }

        // ---------------- EOT ----------------
        static byte[] FromEot(byte[] d)
        {
            if (d.Length < 82) throw new InvalidDataException("Повреждённый EOT.");
            // little-endian заголовок
            uint eotSize = BitConverter.ToUInt32(d, 0);
            uint fontSize = BitConverter.ToUInt32(d, 4);
            uint flags = BitConverter.ToUInt32(d, 12);
            if ((flags & 0x4) != 0)
                throw new NotSupportedException("Этот EOT сжат (MTX) — такой формат не поддерживается. Выберите .ttf, .otf, .woff или .woff2.");
            long start = (long)Math.Min(eotSize, (uint)d.Length) - fontSize;
            if (start < 0 || start + fontSize > d.Length) throw new InvalidDataException("Повреждённый EOT.");
            var res = new byte[fontSize];
            Array.Copy(d, start, res, 0, fontSize);
            if ((flags & 0x10000000) != 0) for (int i = 0; i < res.Length; i++) res[i] ^= 0x50;
            return res;
        }

        // ---------------- WOFF2 ----------------
        static readonly string[] Known =
        {
            "cmap","head","hhea","hmtx","maxp","name","OS/2","post","cvt ","fpgm","glyf","loca","prep","CFF ","VORG",
            "EBDT","EBLC","gasp","hdmx","kern","LTSH","PCLT","VDMX","vhea","vmtx","BASE","GDEF","GPOS","GSUB","EBSC",
            "JSTF","MATH","CBDT","CBLC","COLR","CPAL","SVG ","sbix","acnt","avar","bdat","bloc","bsln","cvar","fdsc",
            "feat","fmtx","fvar","gvar","hsty","just","lcar","mort","morx","opbd","prop","trak","Zapf","Silf","Glat",
            "Gloc","Feat","Sill"
        };

        sealed class Rd
        {
            public readonly byte[] B;
            public int P;
            public Rd(byte[] b, int start) { B = b; P = start; }
            public int U8() => B[P++];
            public int U16() { int v = B[P] << 8 | B[P + 1]; P += 2; return v; }
            public int Read255()
            {
                int c = U8();
                if (c == 253) return U16();
                if (c == 255) return U8() + 253;
                if (c == 254) return U8() + 506;
                return c;
            }
        }

        static int ReadBase128(byte[] d, ref int pos)
        {
            uint acc = 0;
            for (int i = 0; i < 5; i++)
            {
                byte b = d[pos++];
                acc = (acc << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) == 0) return (int)acc;
            }
            throw new InvalidDataException("Повреждённый WOFF2.");
        }

        sealed class Entry
        {
            public string Tag = "";
            public bool Transformed;
            public int OrigLen, Len;
        }

        static byte[] FromWoff2(byte[] d)
        {
            uint flavor = U32(d, 4);
            if (flavor == 0x74746366) throw new NotSupportedException("Коллекции шрифтов WOFF2 не поддерживаются.");
            int n = U16(d, 12);
            int compSize = (int)U32(d, 20);
            int pos = 48;

            var entries = new List<Entry>();
            for (int i = 0; i < n; i++)
            {
                int flags = d[pos++];
                int idx = flags & 0x3F;
                var e = new Entry();
                if (idx == 0x3F) { e.Tag = Tag(d, pos); pos += 4; }
                else e.Tag = Known[idx];
                int ver = (flags >> 6) & 3;
                bool gl = e.Tag == "glyf" || e.Tag == "loca";
                e.Transformed = gl ? ver != 3 : ver != 0;
                e.OrigLen = ReadBase128(d, ref pos);
                e.Len = e.Transformed ? ReadBase128(d, ref pos) : e.OrigLen;
                entries.Add(e);
            }

            byte[] raw;
            using (var src = new MemoryStream(d, pos, compSize))
            using (var br = new BrotliStream(src, CompressionMode.Decompress))
            using (var ms = new MemoryStream())
            {
                br.CopyTo(ms);
                raw = ms.ToArray();
            }

            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            byte[]? hmtxTransformed = null;
            byte[]? locaRebuilt = null;
            int[]? xMins = null;
            int numGlyphs = 0;

            int off = 0;
            foreach (var e in entries)
            {
                var slice = new byte[e.Len];
                Array.Copy(raw, off, slice, 0, e.Len);
                off += e.Len;

                if (e.Tag == "glyf" && e.Transformed)
                {
                    ReconstructGlyf(slice, out var glyf, out locaRebuilt, out xMins, out numGlyphs);
                    tables["glyf"] = glyf;
                }
                else if (e.Tag == "loca" && e.Transformed) { /* строится вместе с glyf */ }
                else if (e.Tag == "hmtx" && e.Transformed) hmtxTransformed = slice;
                else tables[e.Tag] = slice;
            }
            if (locaRebuilt != null) tables["loca"] = locaRebuilt;

            if (hmtxTransformed != null)
            {
                if (xMins == null || !tables.TryGetValue("hhea", out var hhea)) throw new InvalidDataException("Повреждённый WOFF2 (hmtx).");
                tables["hmtx"] = RebuildHmtx(hmtxTransformed, U16(hhea, 34), numGlyphs, xMins);
            }
            return BuildSfnt(flavor, tables);
        }

        static byte[] RebuildHmtx(byte[] t, int numH, int numG, int[] xMin)
        {
            int flags = t[0];
            int p = 1;
            if (numH > numG) numH = numG;
            var adv = new int[numH];
            for (int i = 0; i < numH; i++) { adv[i] = U16(t, p); p += 2; }

            var o = new List<byte>();
            var lsb = new int[numH];
            if ((flags & 1) == 0) { for (int i = 0; i < numH; i++) { lsb[i] = (short)U16(t, p); p += 2; } }
            else for (int i = 0; i < numH; i++) lsb[i] = i < xMin.Length ? xMin[i] : 0;
            for (int i = 0; i < numH; i++) { P16(o, adv[i]); P16(o, lsb[i]); }

            int rest = numG - numH;
            for (int i = 0; i < rest; i++)
            {
                int v;
                if ((flags & 2) == 0) { v = (short)U16(t, p); p += 2; }
                else v = numH + i < xMin.Length ? xMin[numH + i] : 0;
                P16(o, v);
            }
            return o.ToArray();
        }

        static void ReconstructGlyf(byte[] data, out byte[] glyf, out byte[] loca, out int[] xMins, out int numGlyphsOut)
        {
            int optionFlags = U16(data, 2);
            int numGlyphs = U16(data, 4);
            int indexFormat = U16(data, 6);
            var sz = new int[7];
            for (int i = 0; i < 7; i++) sz[i] = (int)U32(data, 8 + 4 * i);

            int p = 36;
            var starts = new int[7];
            for (int i = 0; i < 7; i++) { starts[i] = p; p += sz[i]; }
            int overlapPos = p;

            var nContour = new Rd(data, starts[0]);
            var nPoints = new Rd(data, starts[1]);
            var flagS = new Rd(data, starts[2]);
            var glyphS = new Rd(data, starts[3]);
            var comp = new Rd(data, starts[4]);
            int bboxBitmapPos = starts[5];
            int bboxBitmapSize = ((numGlyphs + 31) >> 5) << 2;
            var bbox = new Rd(data, starts[5] + bboxBitmapSize);
            var instr = new Rd(data, starts[6]);

            var o = new List<byte>();
            var offsets = new List<int>();
            xMins = new int[numGlyphs];
            int align = indexFormat == 0 ? 2 : 4;

            for (int g = 0; g < numGlyphs; g++)
            {
                offsets.Add(o.Count);
                int nc = (short)nContour.U16();
                if (nc == 0) continue;

                bool haveBBox = (data[bboxBitmapPos + (g >> 3)] & (0x80 >> (g & 7))) != 0;

                if (nc > 0)
                {
                    var endPts = new int[nc];
                    int total = 0;
                    for (int i = 0; i < nc; i++) { total += nPoints.Read255(); endPts[i] = total - 1; }
                    int nPts = total;

                    var fl = new int[nPts];
                    for (int i = 0; i < nPts; i++) fl[i] = flagS.U8();

                    var xs = new int[nPts];
                    var ys = new int[nPts];
                    var on = new bool[nPts];
                    int x = 0, y = 0;
                    for (int i = 0; i < nPts; i++)
                    {
                        int flag = fl[i];
                        on[i] = (flag >> 7) == 0;
                        flag &= 0x7F;
                        int b = glyphS.P;
                        byte[] t = glyphS.B;
                        int dx, dy, nBytes;
                        if (flag < 84) nBytes = 1; else if (flag < 120) nBytes = 2; else if (flag < 124) nBytes = 3; else nBytes = 4;

                        if (flag < 10)
                        {
                            dx = 0;
                            dy = Sign(flag, ((flag & 14) << 7) + t[b]);
                        }
                        else if (flag < 20)
                        {
                            dx = Sign(flag, (((flag - 10) & 14) << 7) + t[b]);
                            dy = 0;
                        }
                        else if (flag < 84)
                        {
                            int b0 = flag - 20;
                            int b1 = t[b];
                            dx = Sign(flag, 1 + (b0 & 0x30) + (b1 >> 4));
                            dy = Sign(flag >> 1, 1 + ((b0 & 0x0C) << 2) + (b1 & 0x0F));
                        }
                        else if (flag < 120)
                        {
                            int b0 = flag - 84;
                            dx = Sign(flag, 1 + ((b0 / 12) << 8) + t[b]);
                            dy = Sign(flag >> 1, 1 + (((b0 % 12) >> 2) << 8) + t[b + 1]);
                        }
                        else if (flag < 124)
                        {
                            int b2 = t[b + 1];
                            dx = Sign(flag, (t[b] << 4) + (b2 >> 4));
                            dy = Sign(flag >> 1, ((b2 & 0x0F) << 8) + t[b + 2]);
                        }
                        else
                        {
                            dx = Sign(flag, (t[b] << 8) + t[b + 1]);
                            dy = Sign(flag >> 1, (t[b + 2] << 8) + t[b + 3]);
                        }
                        glyphS.P += nBytes;
                        x += dx; y += dy;
                        xs[i] = x; ys[i] = y;
                    }

                    int instrLen = glyphS.Read255();

                    int xMin, yMin, xMax, yMax;
                    if (haveBBox)
                    {
                        xMin = (short)bbox.U16(); yMin = (short)bbox.U16(); xMax = (short)bbox.U16(); yMax = (short)bbox.U16();
                    }
                    else
                    {
                        xMin = yMin = int.MaxValue; xMax = yMax = int.MinValue;
                        for (int i = 0; i < nPts; i++)
                        {
                            if (xs[i] < xMin) xMin = xs[i];
                            if (xs[i] > xMax) xMax = xs[i];
                            if (ys[i] < yMin) yMin = ys[i];
                            if (ys[i] > yMax) yMax = ys[i];
                        }
                        if (nPts == 0) xMin = yMin = xMax = yMax = 0;
                    }
                    xMins[g] = xMin;

                    P16(o, nc); P16(o, xMin); P16(o, yMin); P16(o, xMax); P16(o, yMax);
                    for (int i = 0; i < nc; i++) P16(o, endPts[i]);
                    P16(o, instrLen);
                    for (int i = 0; i < instrLen; i++) o.Add(instr.B[instr.P + i]);
                    instr.P += instrLen;

                    bool overlap = (optionFlags & 1) != 0 && (data[overlapPos + (g >> 3)] & (0x80 >> (g & 7))) != 0;
                    var fo = new List<byte>();
                    var xo = new List<byte>();
                    var yo = new List<byte>();
                    int px = 0, py = 0;
                    for (int i = 0; i < nPts; i++)
                    {
                        int dx = xs[i] - px, dy = ys[i] - py;
                        px = xs[i]; py = ys[i];
                        int f = on[i] ? 1 : 0;
                        if (i == 0 && overlap) f |= 0x40;
                        if (dx == 0) f |= 0x10;
                        else if (Math.Abs(dx) <= 255) { f |= 0x02; if (dx > 0) f |= 0x10; xo.Add((byte)Math.Abs(dx)); }
                        else P16(xo, dx & 0xFFFF);
                        if (dy == 0) f |= 0x20;
                        else if (Math.Abs(dy) <= 255) { f |= 0x04; if (dy > 0) f |= 0x20; yo.Add((byte)Math.Abs(dy)); }
                        else P16(yo, dy & 0xFFFF);
                        fo.Add((byte)f);
                    }
                    o.AddRange(fo); o.AddRange(xo); o.AddRange(yo);
                }
                else
                {
                    // составной глиф
                    if (!haveBBox) throw new InvalidDataException("Повреждённый WOFF2 (bbox).");
                    int xMin = (short)bbox.U16(), yMin = (short)bbox.U16(), xMax = (short)bbox.U16(), yMax = (short)bbox.U16();
                    xMins[g] = xMin;
                    P16(o, 0xFFFF); P16(o, xMin); P16(o, yMin); P16(o, xMax); P16(o, yMax);

                    bool haveInstr = false;
                    int flags;
                    do
                    {
                        flags = comp.U16();
                        int len = 2 + ((flags & 1) != 0 ? 4 : 2);
                        if ((flags & 0x08) != 0) len += 2;
                        else if ((flags & 0x40) != 0) len += 4;
                        else if ((flags & 0x80) != 0) len += 8;
                        P16(o, flags);
                        for (int i = 0; i < len; i++) o.Add(comp.B[comp.P + i]);
                        comp.P += len;
                        if ((flags & 0x100) != 0) haveInstr = true;
                    } while ((flags & 0x20) != 0);

                    if (haveInstr)
                    {
                        int instrLen = glyphS.Read255();
                        P16(o, instrLen);
                        for (int i = 0; i < instrLen; i++) o.Add(instr.B[instr.P + i]);
                        instr.P += instrLen;
                    }
                }

                while (o.Count % align != 0) o.Add(0);
            }
            offsets.Add(o.Count);

            var lo = new List<byte>();
            foreach (int ofs in offsets)
            {
                if (indexFormat == 0) P16(lo, ofs / 2);
                else P32(lo, (uint)ofs);
            }
            glyf = o.ToArray();
            loca = lo.ToArray();
            numGlyphsOut = numGlyphs;
        }

        static int Sign(int flag, int v) => (flag & 1) != 0 ? v : -v;
    }
}
