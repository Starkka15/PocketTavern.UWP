using System;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Image helpers for avatars: transcode anything the platform (or the built-in WebP
    /// decoder) can read into PNG, and photo orientation handling. Camera JPEGs store
    /// rotation as EXIF metadata; NormalizeToPngAsync bakes it into the pixels, and
    /// RotateAsync is for a manual rotate button. (Android ImageOrientation.)
    /// </summary>
    public static class ImageUtil
    {
        /// <summary>
        /// Decode any supported image (PNG, JPEG, GIF, BMP, WebP) and re-encode it as PNG with
        /// EXIF orientation applied. Returns null when the bytes cannot be decoded.
        /// </summary>
        public static async Task<byte[]> NormalizeToPngAsync(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                if (WebPDecoder.IsWebP(bytes))
                    return await WebPDecoder.DecodeToPngAsync(bytes);
                return await TranscodeAsync(bytes, BitmapRotation.None, ExifOrientationMode.RespectExifOrientation);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[ImageUtil] normalize failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Rotate clockwise by 90, 180 or 270 degrees, re-encoded as PNG. Returns the input
        /// unchanged when it cannot be decoded.
        /// </summary>
        public static async Task<byte[]> RotateAsync(byte[] bytes, int degrees)
        {
            if (bytes == null || bytes.Length == 0) return bytes;
            BitmapRotation rotation;
            switch (((degrees % 360) + 360) % 360)
            {
                case 90: rotation = BitmapRotation.Clockwise90Degrees; break;
                case 180: rotation = BitmapRotation.Clockwise180Degrees; break;
                case 270: rotation = BitmapRotation.Clockwise270Degrees; break;
                default: return bytes;
            }
            try
            {
                var source = bytes;
                if (WebPDecoder.IsWebP(source))
                {
                    source = await WebPDecoder.DecodeToPngAsync(source);
                    if (source == null) return bytes;
                }
                var rotated = await TranscodeAsync(source, rotation, ExifOrientationMode.IgnoreExifOrientation);
                return rotated ?? bytes;
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[ImageUtil] rotate failed: " + ex.Message);
                return bytes;
            }
        }

        private static async Task<byte[]> TranscodeAsync(byte[] bytes, BitmapRotation rotation, ExifOrientationMode exifMode)
        {
            using (var input = new InMemoryRandomAccessStream())
            {
                using (var writer = new DataWriter(input))
                {
                    writer.WriteBytes(bytes);
                    await writer.StoreAsync();
                    await writer.FlushAsync();
                    writer.DetachStream();
                }
                input.Seek(0);

                var decoder = await BitmapDecoder.CreateAsync(input);
                var transform = new BitmapTransform { Rotation = rotation };
                var provider = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Rgba8,
                    BitmapAlphaMode.Straight,
                    transform,
                    exifMode,
                    ColorManagementMode.DoNotColorManage);
                var pixels = provider.DetachPixelData();

                uint width = exifMode == ExifOrientationMode.RespectExifOrientation
                    ? decoder.OrientedPixelWidth : decoder.PixelWidth;
                uint height = exifMode == ExifOrientationMode.RespectExifOrientation
                    ? decoder.OrientedPixelHeight : decoder.PixelHeight;
                if (rotation == BitmapRotation.Clockwise90Degrees || rotation == BitmapRotation.Clockwise270Degrees)
                {
                    var t = width; width = height; height = t;
                }
                if (width == 0 || height == 0 || pixels == null || (long)pixels.Length < (long)width * height * 4)
                    return null;

                using (var output = new InMemoryRandomAccessStream())
                {
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                    encoder.SetPixelData(BitmapPixelFormat.Rgba8, BitmapAlphaMode.Straight,
                        width, height, 96, 96, pixels);
                    await encoder.FlushAsync();

                    var result = new byte[(int)output.Size];
                    using (var reader = new DataReader(output.GetInputStreamAt(0)))
                    {
                        await reader.LoadAsync((uint)output.Size);
                        reader.ReadBytes(result);
                    }
                    return result;
                }
            }
        }
    }
}
