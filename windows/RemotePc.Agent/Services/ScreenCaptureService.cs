using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace RemotePc.Agent.Services;

public sealed record ScreenFrame(byte[] JpegBytes, int Width, int Height);

public interface IScreenCaptureService
{
    ScreenFrame CaptureJpeg(int maxWidth = 1280, int quality = 55);
}

public sealed class ScreenCaptureService : IScreenCaptureService
{
    private static readonly ImageCodecInfo? JpegCodec = ImageCodecInfo.GetImageEncoders()
        .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public ScreenFrame CaptureJpeg(int maxWidth = 1280, int quality = 55)
    {
        var bounds = SystemInformation.VirtualScreen;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            throw new InvalidOperationException("No active desktop display is available.");
        }

        var clampedMaxWidth = Math.Clamp(maxWidth, 320, 3840);
        var clampedQuality = Math.Clamp(quality, 15, 95);

        using var rawBitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(rawBitmap))
        {
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }

        Bitmap targetBitmap = rawBitmap;
        Bitmap? scaledBitmap = null;
        try
        {
            if (bounds.Width > clampedMaxWidth)
            {
                var scale = (double)clampedMaxWidth / bounds.Width;
                var targetHeight = Math.Max(1, (int)Math.Round(bounds.Height * scale));
                scaledBitmap = new Bitmap(clampedMaxWidth, targetHeight, PixelFormat.Format24bppRgb);
                using var scaledGraphics = Graphics.FromImage(scaledBitmap);
                scaledGraphics.InterpolationMode = InterpolationMode.Bilinear;
                scaledGraphics.DrawImage(rawBitmap, 0, 0, clampedMaxWidth, targetHeight);
                targetBitmap = scaledBitmap;
            }

            using var stream = new MemoryStream();
            if (JpegCodec is not null)
            {
                using var encoderParams = new EncoderParameters(1);
                encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, (long)clampedQuality);
                targetBitmap.Save(stream, JpegCodec, encoderParams);
            }
            else
            {
                targetBitmap.Save(stream, ImageFormat.Jpeg);
            }

            return new ScreenFrame(stream.ToArray(), targetBitmap.Width, targetBitmap.Height);
        }
        finally
        {
            scaledBitmap?.Dispose();
        }
    }
}
