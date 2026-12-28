// Icon preprocessing for NupEditor.
// Switch HOME icons are square JPEGs. SeedSwap accepts up to 0x20000 (128 KiB);
// this tool targets 256x256 JPEG and shrinks quality until the payload fits.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace NupEditor
{
    public static class IconProcessor
    {
        public const int TargetSize = 256;
        public const int MaxBytes = 0x20000; // 128 KiB, SeedSwap HOME_ICON_MAX

        public sealed class IconResult
        {
            public byte[] Jpeg;
            public int Width, Height;
            public long Quality;
            public int Bytes => Jpeg?.Length ?? 0;
        }

        // Load any jpg/png, center-crop to square, resize to 256x256, encode JPEG
        // with quality stepping down until <= MaxBytes.
        public static IconResult Process(string imagePath)
        {
            if (!File.Exists(imagePath)) throw new FileNotFoundException(Lang.T("err.icon_missing"), imagePath);
            return ProcessBytes(File.ReadAllBytes(imagePath));
        }

        // Same pipeline for in-memory image bytes (used by online icon lookup).
        public static IconResult ProcessBytes(byte[] data)
        {
            if (data == null || data.Length == 0) throw new InvalidDataException(Lang.T("err.image_empty"));
            using var msSrc = new MemoryStream(data);
            using var src = Image.FromStream(msSrc);
            int side = Math.Min(src.Width, src.Height);
            int sx = (src.Width - side) / 2;
            int sy = (src.Height - side) / 2;

            using var bitmap = new Bitmap(TargetSize, TargetSize, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(src,
                    new Rectangle(0, 0, TargetSize, TargetSize),
                    new Rectangle(sx, sy, side, side),
                    GraphicsUnit.Pixel);
            }

            // JPEG quality stepping: 90 -> 40. Pick the highest quality that fits.
            for (long q = 90; q >= 40; q -= 5)
            {
                byte[] bytes = EncodeJpeg(bitmap, q);
                if (bytes.Length <= MaxBytes)
                    return new IconResult { Jpeg = bytes, Width = TargetSize, Height = TargetSize, Quality = q };
            }
            // Last resort: lowest quality even if slightly over (rare).
            byte[] last = EncodeJpeg(bitmap, 40);
            if (last.Length > MaxBytes)
                throw new InvalidDataException(Lang.TF("err.icon_too_big", MaxBytes, last.Length));
            return new IconResult { Jpeg = last, Width = TargetSize, Height = TargetSize, Quality = 40 };
        }

        private static byte[] EncodeJpeg(Bitmap bitmap, long quality)
        {
            using var ms = new MemoryStream();
            var codec = ImageCodecInfo.GetImageEncoders();
            ImageCodecInfo jpegCodec = null;
            foreach (var c in codec)
                if (c.MimeType == "image/jpeg") { jpegCodec = c; break; }
            if (jpegCodec == null) throw new InvalidOperationException(Lang.T("err.no_jpeg_codec"));
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            bitmap.Save(ms, jpegCodec, ep);
            return ms.ToArray();
        }
    }
}
