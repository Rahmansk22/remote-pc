using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RemotePc.Agent.Services;

public sealed record ScreenFrame(byte[] JpegBytes, int Width, int Height);

public interface IScreenCaptureService
{
    ScreenFrame CaptureJpeg(int maxWidth = 1280, int quality = 55);
}

public sealed class ScreenCaptureService : IScreenCaptureService
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

    private static readonly ImageCodecInfo? JpegCodec = ImageCodecInfo.GetImageEncoders()
        .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public ScreenFrame CaptureJpeg(int maxWidth = 1280, int quality = 55)
    {
        var previousDpiContext = TrySetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            var bounds = GetPhysicalVirtualScreenBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                throw new InvalidOperationException("No active desktop display is available.");
            }

            var clampedMaxWidth = Math.Clamp(maxWidth, 320, 3840);
            var clampedQuality = Math.Clamp(quality, 15, 95);

            using var rawBitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            try
            {
                using var graphics = Graphics.FromImage(rawBitmap);
                graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            }
            catch (Exception ex) when (ex is Win32Exception or ExternalException)
            {
                throw new InvalidOperationException("Screen capture is unavailable (display may be locked or disconnected).", ex);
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
        finally
        {
            if (previousDpiContext != IntPtr.Zero)
            {
                TrySetThreadDpiAwarenessContext(previousDpiContext);
            }
        }
    }

    private static Rectangle GetPhysicalVirtualScreenBounds()
    {
        var width = GetSystemMetrics(SmCxVirtualScreen);
        var height = GetSystemMetrics(SmCyVirtualScreen);
        if (width > 0 && height > 0)
        {
            return new Rectangle(
                GetSystemMetrics(SmXVirtualScreen),
                GetSystemMetrics(SmYVirtualScreen),
                width,
                height);
        }

        return SystemInformation.VirtualScreen;
    }

    private static IntPtr TrySetThreadDpiAwarenessContext(IntPtr dpiContext)
    {
        try
        {
            return SetThreadDpiAwarenessContext(dpiContext);
        }
        catch (EntryPointNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);
}
