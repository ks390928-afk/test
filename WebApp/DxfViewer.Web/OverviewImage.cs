using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using DxfScene.Core;

namespace DxfViewer.Web
{
    /// <summary>
    /// 개요도: 도면 전체의 선을 축소해 그린 PNG (층·안 선택 화면용).
    /// 좌표 변환: 그림 x = (도면 X - MinX) × Scale, y = (MaxY - 도면 Y) × Scale
    /// </summary>
    public sealed class OverviewImage
    {
        public byte[] Png;
        public int Width, Height;
        public double MinX, MaxY, Scale;

        const int MaxSide = 1600;

        public static OverviewImage Render(DxfSceneBuilder b)
        {
            var bb = Bounds2.Empty;
            foreach (var r in b.Regions) bb.Add(r.Bounds);
            if (!bb.Valid) bb = new Bounds2 { MinX = 0, MinY = 0, MaxX = 1, MaxY = 1 };
            bb = bb.Expand(Math.Max(bb.Width, bb.Height) * 0.02);
            double scale = MaxSide / Math.Max(bb.Width, bb.Height);
            int w = Math.Max(16, (int)(bb.Width * scale)), h = Math.Max(16, (int)(bb.Height * scale));
            var view = new Bounds2 { MinX = bb.MinX, MaxX = bb.MinX + w / scale, MinY = bb.MaxY - h / scale, MaxY = bb.MaxY };
            var px = OverviewRaster.Render(b.Drawing, view, w, h);
            return new OverviewImage { Png = EncodeGray(px, w, h), Width = w, Height = h, MinX = bb.MinX, MaxY = bb.MaxY, Scale = scale };
        }

        /// <summary>확대한 범위 (도면 좌표 mm) 만 w × h PNG 로 (점 맞춤 화면에서 확대할 때)</summary>
        public static byte[] RenderView(DxfSceneBuilder b, Bounds2 view, int w, int h)
            => EncodeGray(OverviewRaster.Render(b.Drawing, view, w, h), w, h);

        // ---- 간단한 PNG 인코더 (8비트 회색조) ----
        static byte[] EncodeGray(byte[] px, int w, int h)
        {
            var raw = new byte[(w + 1) * h];
            for (int y = 0; y < h; y++)
            {
                raw[y * (w + 1)] = 0; // 필터 없음
                Buffer.BlockCopy(px, y * w, raw, y * (w + 1) + 1, w);
            }
            byte[] idat;
            using (var ms = new MemoryStream())
            {
                using (var z = new ZLibStream(ms, CompressionLevel.Fastest, true)) z.Write(raw, 0, raw.Length);
                idat = ms.ToArray();
            }
            using (var o = new MemoryStream())
            {
                o.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
                var ihdr = new byte[13];
                BE(ihdr, 0, w); BE(ihdr, 4, h);
                ihdr[8] = 8; ihdr[9] = 0; // 8비트, 회색조
                Chunk(o, "IHDR", ihdr);
                Chunk(o, "IDAT", idat);
                Chunk(o, "IEND", new byte[0]);
                return o.ToArray();
            }
        }

        static void Chunk(Stream o, string type, byte[] data)
        {
            var len = new byte[4]; BE(len, 0, data.Length);
            o.Write(len, 0, 4);
            var t = Encoding.ASCII.GetBytes(type);
            o.Write(t, 0, 4);
            o.Write(data, 0, data.Length);
            uint crc = Crc(Crc(0xFFFFFFFF, t), data) ^ 0xFFFFFFFF;
            var c = new byte[4]; BE(c, 0, (int)crc);
            o.Write(c, 0, 4);
        }

        static void BE(byte[] b, int i, int v) { b[i] = (byte)(v >> 24); b[i + 1] = (byte)(v >> 16); b[i + 2] = (byte)(v >> 8); b[i + 3] = (byte)v; }

        static readonly uint[] CrcTable = MakeTable();
        static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            return t;
        }
        static uint Crc(uint c, byte[] d) { foreach (var b in d) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8); return c; }
    }
}
