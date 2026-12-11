//
// Copyright (c) .NET Foundation and Contributors
// See LICENSE file in the project root for full license information.
//

using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using nanoFramework.Tools;

namespace nanoFramework.Tools.BuildTasks.Tests
{
    /// <summary>
    /// Unit tests for <see cref="CrossPlatformBitmap"/>: validates that the
    /// shared RGB565 converter produces the correct 16-bit pixel values
    /// for known input colours, and that bitmap format detection works correctly.
    /// </summary>
    [TestClass]
    public class Rgb565ConversionTests
    {
        // ─── CLR_GFX_BitmapDescription layout ────────────────────────────────────
        //
        // GenerateBitmapResourceData returns:
        //   [12 bytes: CLR_GFX_BitmapDescription serialised]
        //   [width * height * 2 bytes: RGB565 pixel data, little-endian]
        //
        // BitmapDescription.Serialize writes:
        //   m_width  (uint32) = 4 bytes
        //   m_height (uint32) = 4 bytes
        //   m_flags  (uint16) = 2 bytes
        //   m_bitsPerPixel (byte) = 1 byte
        //   m_type         (byte) = 1 byte
        //   ────────────────────────────────
        //   Total             = 12 bytes

        private const int BitmapDescriptionSize = 12;

        internal const string GifBase64 = "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";
        internal const string JpegBase64 =
            "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAACAAIDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD7V/Z2+C3w91v9n74ZajqPgTwzf6heeF9MuLm7utHt5JZ5XtImd3dkJZmJJJJySSTRRRXyOL/3ip/if5nwmO/3qr/il+bP/9k=";

        internal static byte[] MakeMultiRowBmp(int width, bool topDown)
        {
            byte[] rgb = { 4, 2, 4, 12, 6, 12, 252, 254, 252, 128, 128, 128, 0, 255, 255, 255, 0, 255 };
            int stride = (width * 3 + 3) & ~3;
            byte[] bmp = new byte[54 + stride * 2];
            Buffer.BlockCopy(MakeOnePxBmp(0, 0, 0), 0, bmp, 0, 54);
            Buffer.BlockCopy(BitConverter.GetBytes(bmp.Length), 0, bmp, 2, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(width), 0, bmp, 18, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(topDown ? -2 : 2), 0, bmp, 22, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(stride * 2), 0, bmp, 34, 4);
            for (int y = 0; y < 2; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int source = (y * width + x) * 3;
                    int target = 54 + (topDown ? y : 1 - y) * stride + x * 3;
                    bmp[target] = rgb[source + 2];
                    bmp[target + 1] = rgb[source + 1];
                    bmp[target + 2] = rgb[source];
                }
            }
            return bmp;
        }

        [TestMethod]
        [DataRow(1, false)]
        [DataRow(2, false)]
        [DataRow(3, false)]
        [DataRow(3, true)]
        public void Convert_MultiRowBmp_PreservesOrientationPackingAndQuantization(int width, bool topDown)
        {
            ushort[] pixels = { 0x0801, 0x1022, 0xFFFF, 0x8410, 0x07FF, 0xF81F };
            byte[] data = CrossPlatformBitmap.GenerateBitmapResourceData(MakeMultiRowBmp(width, topDown));
            Assert.AreEqual(BitmapDescriptionSize + width * 2 * 2, data.Length);
            Assert.AreEqual((uint)width, BitConverter.ToUInt32(data, 0));
            Assert.AreEqual(2u, BitConverter.ToUInt32(data, 4));
            for (int i = 0; i < width * 2; i++)
            {
                Assert.AreEqual(pixels[i], BitConverter.ToUInt16(data, BitmapDescriptionSize + i * 2));
            }
        }
        [TestMethod]
        [DataRow(GifBase64, 1, 1)]
        [DataRow(JpegBase64, 2, 2)]
        public void GenerateBitmapResourceData_EncodedImage_PreservesPayload(string encoded, int size, int type)
        {
            byte[] input = Convert.FromBase64String(encoded);
            Assert.IsTrue(CrossPlatformBitmap.IsSupportedBitmap(input));
            byte[] data = CrossPlatformBitmap.GenerateBitmapResourceData(input);
            Assert.AreEqual((uint)size, BitConverter.ToUInt32(data, 0));
            Assert.AreEqual((uint)size, BitConverter.ToUInt32(data, 4));
            Assert.AreEqual((ushort)0, BitConverter.ToUInt16(data, 8));
            Assert.AreEqual((byte)1, data[10]);
            Assert.AreEqual((byte)type, data[11]);
            byte[] payload = new byte[data.Length - BitmapDescriptionSize];
            Buffer.BlockCopy(data, BitmapDescriptionSize, payload, 0, payload.Length);
            CollectionAssert.AreEqual(input, payload);
        }

        [TestMethod]
        public void IsSupportedBitmap_CompletePng_ReturnsFalse()
        {
            byte[] png = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAXSURBVBhXY/jPwPCfoYHhPwMDw38wAABD1Al4TlSdlQAAAABJRU5ErkJggg==");
            Assert.IsFalse(CrossPlatformBitmap.IsSupportedBitmap(png));
        }

        [TestMethod]
        public void GenerateBitmapResourceData_TruncatedBmp_FailsInsteadOfEmittingPartialPixels()
        {
            byte[] bmp = MakeMultiRowBmp(3, false);
            Array.Resize(ref bmp, 55);
            Assert.ThrowsExactly<ArgumentException>(() => CrossPlatformBitmap.GenerateBitmapResourceData(bmp));
        }

        [TestMethod]
        [DataRow("BM")]
        [DataRow("BMhello world this is binary")]
        public void IsSupportedBitmap_BinaryWithBmpPrefix_ReturnsFalse(string value)
        {
            Assert.IsFalse(CrossPlatformBitmap.IsSupportedBitmap(System.Text.Encoding.ASCII.GetBytes(value)));
        }

        [TestMethod]
        public void IsSupportedBitmap_CorruptSupportedHeader_DoesNotFallBackToBinary()
        {
            byte[] bmp = MakeOnePxBmp(0, 0, 0);
            Array.Resize(ref bmp, 18);
            Assert.ThrowsExactly<ArgumentException>(() =>
                CrossPlatformBitmap.IsSupportedBitmap(bmp));
        }

        [TestMethod]
        public void IsSupportedBitmap_Null_ReturnsFalse()
        {
            Assert.IsFalse(CrossPlatformBitmap.IsSupportedBitmap(null!));
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(4)]
        [DataRow(8)]
        [DataRow(16)]
        public void Convert_IndexedAndRgb555Bmp_DecodesBeforeQuantizing(int bitDepth)
        {
            byte[] bmp = new byte[bitDepth <= 8 ? 66 : 58];
            Buffer.BlockCopy(MakeOnePxBmp(0, 0, 0), 0, bmp, 0, 54);
            Buffer.BlockCopy(BitConverter.GetBytes(bmp.Length), 0, bmp, 2, 4);
            bmp[28] = (byte)bitDepth;
            if (bitDepth <= 8)
            {
                bmp[10] = 62;
                bmp[46] = 2;
                bmp[60] = 255;
                bmp[62] = (byte)(1 << (8 - bitDepth));
            }
            else
            {
                bmp[55] = 0x7C;
            }

            byte[] data = CrossPlatformBitmap.GenerateBitmapResourceData(bmp);
            Assert.AreEqual((ushort)0xF800, BitConverter.ToUInt16(data, BitmapDescriptionSize));
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(128)]
        [DataRow(255)]
        public void Convert_AlphaBmp_IgnoresAlphaWithoutPremultiplying(int alpha)
        {
            byte[] bmp = new byte[126];
            Buffer.BlockCopy(MakeOnePxBmp(0, 0, 0), 0, bmp, 0, 54);
            Buffer.BlockCopy(BitConverter.GetBytes(bmp.Length), 0, bmp, 2, 4);
            bmp[10] = 122;
            bmp[14] = 108;
            bmp[28] = 32;
            bmp[30] = 3;
            Buffer.BlockCopy(BitConverter.GetBytes(0x00FF0000u), 0, bmp, 54, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(0x0000FF00u), 0, bmp, 58, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(0x000000FFu), 0, bmp, 62, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(0xFF000000u), 0, bmp, 66, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(0x73524742u), 0, bmp, 70, 4);
            bmp[122] = 32;
            bmp[123] = 64;
            bmp[124] = 128;
            bmp[125] = (byte)alpha;

            byte[] data = CrossPlatformBitmap.GenerateBitmapResourceData(bmp);
            Assert.AreEqual((ushort)0x8204, BitConverter.ToUInt16(data, BitmapDescriptionSize));
        }

        [TestMethod]
        [DataRow(GifBase64)]
        [DataRow(JpegBase64)]
        public void GenerateBitmapResourceData_TruncatedEncodedImage_Fails(string encoded)
        {
            byte[] image = Convert.FromBase64String(encoded);
            Array.Resize(ref image, 20);
            Assert.ThrowsExactly<ArgumentException>(() => CrossPlatformBitmap.GenerateBitmapResourceData(image));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void GenerateBitmapResourceData_AnimatedGif_ValidatesAllFrames(bool truncateLastFrame)
        {
            byte[] singleFrame = Convert.FromBase64String(GifBase64);
            int frameSize = singleFrame.Length - 20;
            byte[] animated = new byte[19 + frameSize * 2 + 1];
            Buffer.BlockCopy(singleFrame, 0, animated, 0, 19);
            Buffer.BlockCopy(singleFrame, 19, animated, 19, frameSize);
            Buffer.BlockCopy(singleFrame, 19, animated, 19 + frameSize, frameSize);
            animated[animated.Length - 1] = 0x3B;
            if (truncateLastFrame)
            {
                Array.Resize(ref animated, animated.Length - 6);
                Assert.ThrowsExactly<ArgumentException>(() => CrossPlatformBitmap.GenerateBitmapResourceData(animated));
            }
            else
            {
                byte[] data = CrossPlatformBitmap.GenerateBitmapResourceData(animated);
                byte[] payload = new byte[data.Length - BitmapDescriptionSize];
                Buffer.BlockCopy(data, BitmapDescriptionSize, payload, 0, payload.Length);
                CollectionAssert.AreEqual(animated, payload);
            }
        }

        [TestMethod]
        public void GenerateBitmapResourceData_OutOfRangeDimensions_Fails()
        {
            byte[] bmp = MakeOnePxBmp(0, 0, 0);
            Buffer.BlockCopy(BitConverter.GetBytes(65536), 0, bmp, 18, 4);
            Assert.ThrowsExactly<ArgumentException>(() => CrossPlatformBitmap.GenerateBitmapResourceData(bmp));
        }

        [TestMethod]
        [DataRow(8192, 8193)]
        [DataRow(32768, 32768)]
        public void GenerateBitmapResourceData_OversizedPixelBuffer_FailsWithDimensionError(int width, int height)
        {
            byte[] bmp = MakeOnePxBmp(0, 0, 0);
            Buffer.BlockCopy(BitConverter.GetBytes(width), 0, bmp, 18, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(height), 0, bmp, 22, 4);
            var error = Assert.ThrowsExactly<ArgumentException>(() => CrossPlatformBitmap.GenerateBitmapResourceData(bmp));
            Assert.AreEqual("bitmap dimensions out of range", error.Message);
        }

        // ─── helpers ───────────────────────────────────────────────────────────────

        /// <summary>
        /// Creates a minimal valid 24bpp 1×1 BMP with the given RGB pixel.
        /// BMP stores pixels as BGR, bottom-up, rows padded to 4-byte boundary.
        /// </summary>
        private static byte[] MakeOnePxBmp(byte r, byte g, byte b)
        {
            // 14-byte file header + 40-byte BITMAPINFOHEADER + 4-byte pixel row
            var bmp = new byte[58];

            // File header
            bmp[0] = 0x42; bmp[1] = 0x4D;
            Buffer.BlockCopy(BitConverter.GetBytes(58u), 0, bmp, 2,  4); // file size
            Buffer.BlockCopy(BitConverter.GetBytes(54u), 0, bmp, 10, 4); // pixel data offset

            // BITMAPINFOHEADER
            Buffer.BlockCopy(BitConverter.GetBytes(40u), 0, bmp, 14, 4); // header size
            Buffer.BlockCopy(BitConverter.GetBytes(1u),  0, bmp, 18, 4); // width  = 1
            Buffer.BlockCopy(BitConverter.GetBytes(1u),  0, bmp, 22, 4); // height = 1
            bmp[26] = 1;  bmp[27] = 0;  // planes = 1
            bmp[28] = 24; bmp[29] = 0;  // bits per pixel = 24
            Buffer.BlockCopy(BitConverter.GetBytes(4u),  0, bmp, 34, 4); // image size = 4

            // Pixel data: BGR order + 1 padding byte (row must be 4-byte aligned)
            bmp[54] = b;
            bmp[55] = g;
            bmp[56] = r;

            return bmp;
        }

        /// <summary>
        /// Calls <see cref="CrossPlatformBitmap.GenerateBitmapResourceData"/> on a
        /// 1×1 BMP and returns the resulting RGB565 value.
        /// </summary>
        private static ushort ConvertPixelToRgb565(byte r, byte g, byte b)
        {
            byte[] bmpBytes = MakeOnePxBmp(r, g, b);
            byte[] resourceData = CrossPlatformBitmap.GenerateBitmapResourceData(bmpBytes);

            // Pixel immediately follows the 12-byte description
            Assert.IsTrue(resourceData.Length >= BitmapDescriptionSize + 2,
                "resource data too short");

            return (ushort)(resourceData[BitmapDescriptionSize] |
                            (resourceData[BitmapDescriptionSize + 1] << 8));
        }

        // ─── RGB565 pixel conversion tests ────────────────────────────────────────
        //
        // Quantisation rules (from CrossPlatformBitmap.cs):
        //   r5 = min(31, (R + 4) >> 3)    ← round-to-nearest (5 bits)
        //   g6 =          G        >> 2    ← truncate          (6 bits)
        //   b5 = min(31, (B + 4) >> 3)    ← round-to-nearest (5 bits)
        //   RGB565 = (r5 << 11) | (g6 << 5) | b5

        [TestMethod]
        public void Convert_PureBlack_YieldsZero()
        {
            ushort rgb565 = ConvertPixelToRgb565(0, 0, 0);
            Assert.AreEqual(0x0000, rgb565, "black should be 0x0000");
        }

        [TestMethod]
        public void Convert_PureWhite_YieldsAllOnes()
        {
            // R=255 → r5=min(31,32)=31, G=255 → g6=63, B=255 → b5=31 → 0xFFFF
            ushort rgb565 = ConvertPixelToRgb565(255, 255, 255);
            Assert.AreEqual(0xFFFF, rgb565, "white should be 0xFFFF");
        }

        [TestMethod]
        public void Convert_PureRed_YieldsExpectedValue()
        {
            // R=255 → r5=31, G=0 → g6=0, B=0 → b5=0 → 0xF800
            ushort rgb565 = ConvertPixelToRgb565(255, 0, 0);
            Assert.AreEqual(0xF800, rgb565, "pure red should be 0xF800");
        }

        [TestMethod]
        public void Convert_PureGreen_YieldsExpectedValue()
        {
            // R=0 → r5=0, G=255 → g6=63, B=0 → b5=0 → 0x07E0
            ushort rgb565 = ConvertPixelToRgb565(0, 255, 0);
            Assert.AreEqual(0x07E0, rgb565, "pure green should be 0x07E0");
        }

        [TestMethod]
        public void Convert_PureBlue_YieldsExpectedValue()
        {
            // R=0 → r5=0, G=0 → g6=0, B=255 → b5=31 → 0x001F
            ushort rgb565 = ConvertPixelToRgb565(0, 0, 255);
            Assert.AreEqual(0x001F, rgb565, "pure blue should be 0x001F");
        }

        [TestMethod]
        public void Convert_Yellow_YieldsExpectedValue()
        {
            // R=255 → r5=31, G=255 → g6=63, B=0 → b5=0 → 0xFFE0
            ushort rgb565 = ConvertPixelToRgb565(255, 255, 0);
            Assert.AreEqual(0xFFE0, rgb565, "yellow should be 0xFFE0");
        }

        [TestMethod]
        public void Convert_Cyan_YieldsExpectedValue()
        {
            // R=0 → r5=0, G=255 → g6=63, B=255 → b5=31 → 0x07FF
            ushort rgb565 = ConvertPixelToRgb565(0, 255, 255);
            Assert.AreEqual(0x07FF, rgb565, "cyan should be 0x07FF");
        }

        [TestMethod]
        public void Convert_Magenta_YieldsExpectedValue()
        {
            // R=255 → r5=31, G=0 → g6=0, B=255 → b5=31 → 0xF81F
            ushort rgb565 = ConvertPixelToRgb565(255, 0, 255);
            Assert.AreEqual(0xF81F, rgb565, "magenta should be 0xF81F");
        }

        [TestMethod]
        public void Convert_MidGray_ChannelsQuantisedIndependently()
        {
            // R=128 → (128+4)>>3 = 16, G=128 → 128>>2 = 32, B=128 → 16
            // RGB565 = (16<<11)|(32<<5)|16 = 0x8410
            ushort rgb565 = ConvertPixelToRgb565(128, 128, 128);
            Assert.AreEqual(0x8410, rgb565, "mid-gray quantisation mismatch");
        }

        // ─── bitmap format detection tests ────────────────────────────────────────

        [TestMethod]
        public void IsSupportedBitmap_ValidBmp_ReturnsTrue()
        {
            byte[] bmp = MakeOnePxBmp(255, 0, 0);
            Assert.IsTrue(CrossPlatformBitmap.IsSupportedBitmap(bmp), "1×1 BMP should be detected");
        }

        [TestMethod]
        public void IsSupportedBitmap_PngBytes_ReturnsFalse()
        {
            // Minimal PNG magic bytes — not in the supported set (nanoFramework rejects PNG)
            byte[] pngMagic = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            Assert.IsFalse(CrossPlatformBitmap.IsSupportedBitmap(pngMagic), "PNG should not be supported");
        }

        [TestMethod]
        public void IsSupportedBitmap_RandomBytes_ReturnsFalse()
        {
            byte[] garbage = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 };
            Assert.IsFalse(CrossPlatformBitmap.IsSupportedBitmap(garbage), "garbage bytes should not be supported");
        }

        [TestMethod]
        public void IsSupportedBitmap_EmptyArray_ReturnsFalse()
        {
            Assert.IsFalse(CrossPlatformBitmap.IsSupportedBitmap(Array.Empty<byte>()), "empty array should not be supported");
        }

        // ─── resource data structure tests ────────────────────────────────────────

        [TestMethod]
        public void GenerateBitmapResourceData_OnePxBmp_HasCorrectDimensions()
        {
            byte[] bmpBytes = MakeOnePxBmp(0, 0, 0);
            byte[] data = CrossPlatformBitmap.GenerateBitmapResourceData(bmpBytes);

            Assert.AreEqual(BitmapDescriptionSize + 2, data.Length,
                "1×1 16bpp BMP should produce 12 (description) + 2 (pixel) bytes");

            // m_width at offset 0: uint32 little-endian
            uint width = BitConverter.ToUInt32(data, 0);
            Assert.AreEqual(1u, width, "width should be 1");

            // m_height at offset 4: uint32 little-endian
            uint height = BitConverter.ToUInt32(data, 4);
            Assert.AreEqual(1u, height, "height should be 1");

            // m_bitsPerPixel at offset 10
            Assert.AreEqual(16, data[10], "bits per pixel should be 16 for BMP");

            // m_type at offset 11 (0 = c_TypeBitmap)
            Assert.AreEqual(0, data[11], "type should be c_TypeBitmap (0)");
        }
    }
}
