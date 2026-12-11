//
// Copyright (c) .NET Foundation and Contributors
// See LICENSE file in the project root for full license information.
//

using System;
using System.IO;
using System.Runtime.InteropServices;
using SkiaSharp;
using BitmapDescription = nanoFramework.Tools.ProcessResourceFiles.NanoResourceFile.CLR_GFX_BitmapDescription;

namespace nanoFramework.Tools
{
    internal static class CrossPlatformBitmap
    {
        private const long MaxDecodedPixelBytes = 256L * 1024 * 1024;

        internal static bool IsSupportedBitmap(byte[] rawValue)
        {
            using (SKCodec codec = CreateCodec(rawValue))
            {
                return TryGetBitmapType(codec, out _);
            }
        }

        internal static byte[] GenerateBitmapResourceData(byte[] rawValue)
        {
            using (SKCodec codec = CreateCodec(rawValue))
            {
                if (!TryGetBitmapType(codec, out byte bitmapType))
                {
                    throw new NotSupportedException("Bitmap format not supported.");
                }

                int width = codec.Info.Width;
                int height = codec.Info.Height;
                long pixelBytes = (long)width * height * 4;
                if (width <= 0 || height <= 0 || width > ushort.MaxValue || height > ushort.MaxValue ||
                    pixelBytes > MaxDecodedPixelBytes)
                {
                    throw new ArgumentException("bitmap dimensions out of range");
                }

                // Decode even when preserving encoded bytes, so incomplete images fail the build.
                SKImageInfo info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                byte[] pixels = new byte[(int)pixelBytes];
                GCHandle pixelHandle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    int frameCount = Math.Max(1, codec.FrameCount);
                    SKCodecFrameInfo[] frameInfo = codec.FrameInfo;
                    int usablePriorFrame = -1;
                    for (int frame = 0; frame < frameCount; frame++)
                    {
                        int priorFrame = -1;
                        if (frame < frameInfo.Length)
                        {
                            int requiredFrame = frameInfo[frame].RequiredFrame;
                            if (requiredFrame >= 0 &&
                                usablePriorFrame >= requiredFrame &&
                                usablePriorFrame < frame &&
                                frameInfo[usablePriorFrame].DisposalMethod != SKCodecAnimationDisposalMethod.RestorePrevious)
                            {
                                priorFrame = usablePriorFrame;
                            }
                        }

                        SKCodecResult result = codec.GetPixels(
                            info, pixelHandle.AddrOfPinnedObject(), new SKCodecOptions(frame, priorFrame));
                        if (result != SKCodecResult.Success)
                        {
                            throw new ArgumentException($"Bitmap frame {frame} could not be decoded ({result}).");
                        }

                        usablePriorFrame = frame < frameInfo.Length &&
                            frameInfo[frame].DisposalMethod != SKCodecAnimationDisposalMethod.RestorePrevious
                                ? frame
                                : -1;
                    }
                }
                finally
                {
                    pixelHandle.Free();
                }

                bool isBmp = bitmapType == BitmapDescription.c_TypeBitmap;
                byte[] payload = isBmp ? ConvertToRgb565(pixels) : rawValue;
                BitmapDescription description = new BitmapDescription(
                    (ushort)width, (ushort)height, 0, isBmp ? (byte)16 : (byte)1, bitmapType);
                using (MemoryStream stream = new MemoryStream())
                using (BinaryWriter writer = new BinaryWriter(stream))
                {
                    description.Serialize(writer);
                    writer.Write(payload);
                    return stream.ToArray();
                }
            }
        }

        private static SKCodec CreateCodec(byte[] rawValue)
        {
            if (rawValue == null || rawValue.Length == 0)
            {
                return null;
            }

            try
            {
                // SKCodec owns the stream, including when creation returns null.
                SKCodec codec = SKCodec.Create(new MemoryStream(rawValue, writable: false), out SKCodecResult result);
                bool supportedSignature =
                    (rawValue.Length >= 18 && rawValue[0] == 0x42 && rawValue[1] == 0x4D &&
                        rawValue[15] == 0 && rawValue[16] == 0 && rawValue[17] == 0 &&
                        (rawValue[14] == 12 || rawValue[14] == 40 || rawValue[14] == 52 ||
                         rawValue[14] == 56 || rawValue[14] == 64 || rawValue[14] == 108 || rawValue[14] == 124)) ||
                    (rawValue.Length >= 3 && rawValue[0] == 0xFF && rawValue[1] == 0xD8 && rawValue[2] == 0xFF) ||
                    (rawValue.Length >= 6 && rawValue[0] == 'G' && rawValue[1] == 'I' && rawValue[2] == 'F' &&
                        rawValue[3] == '8' && (rawValue[4] == '7' || rawValue[4] == '9') && rawValue[5] == 'a');
                if (codec == null && supportedSignature)
                {
                    throw new ArgumentException($"Bitmap header could not be decoded ({result}).");
                }
                return codec;
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is BadImageFormatException ||
                ex is TypeInitializationException || ex is EntryPointNotFoundException)
            {
                throw new NotSupportedException(
                    $"Unable to load SkiaSharp for {RuntimeInformation.OSDescription} " +
                    $"({RuntimeInformation.ProcessArchitecture}). Check the SDK task's managed and native assets. {ex.Message}", ex);
            }
        }

        private static bool TryGetBitmapType(SKCodec codec, out byte bitmapType)
        {
            bitmapType = 0;
            if (codec == null)
            {
                return false;
            }

            switch (codec.EncodedFormat)
            {
                case SKEncodedImageFormat.Bmp:
                    bitmapType = BitmapDescription.c_TypeBitmap;
                    return true;
                case SKEncodedImageFormat.Gif:
                    bitmapType = BitmapDescription.c_TypeGif;
                    return true;
                case SKEncodedImageFormat.Jpeg:
                    bitmapType = BitmapDescription.c_TypeJpeg;
                    return true;
                default:
                    return false;
            }
        }

        private static byte[] ConvertToRgb565(byte[] pixels)
        {
            byte[] data = new byte[pixels.Length / 2];
            for (int source = 0, target = 0; source < pixels.Length; source += 4, target += 2)
            {
                // Keep the established modern output: round red/blue, truncate green, ignore alpha.
                int red = Math.Min(31, (pixels[source] + 4) >> 3);
                int green = pixels[source + 1] >> 2;
                int blue = Math.Min(31, (pixels[source + 2] + 4) >> 3);
                ushort value = (ushort)((red << 11) | (green << 5) | blue);
                data[target] = (byte)value;
                data[target + 1] = (byte)(value >> 8);
            }
            return data;
        }
    }
}
