using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace OverlayApp.Services
{
    internal static class ScreenCaptureService
    {
        public static byte[]? CaptureJpeg(IntPtr window)
        {
            var area = Rectangle.Intersect(WindowFactory.GetClientBounds(window),
                System.Windows.Forms.SystemInformation.VirtualScreen);
            using var source = WindowFactory.Capture(area);
            return source == null ? null : EncodeJpeg(source);
        }

        internal static byte[]? EncodeJpeg(Bitmap source)
        {
            try
            {
                double scale = Math.Min(1, Math.Min(1280.0 / source.Width, 720.0 / source.Height));
                using var resized = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
                using (var graphics = Graphics.FromImage(resized))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(source, 0, 0, resized.Width, resized.Height);
                }

                using var buffer = new MemoryStream();
                var encoder = ImageCodecInfo.GetImageEncoders().First(image => image.FormatID == ImageFormat.Jpeg.Guid);
                using var settings = new EncoderParameters(1);
                settings.Param[0] = new EncoderParameter(Encoder.Quality, 82L);
                resized.Save(buffer, encoder, settings);
                return buffer.ToArray();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex.Message);
                return null;
            }
        }
    }
}
