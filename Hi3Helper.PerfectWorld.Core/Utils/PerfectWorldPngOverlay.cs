using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace Hi3Helper.PerfectWorld.Core.Utils;

/// <summary>
///     Pure-managed, zero-dependency, NativeAOT-safe PNG decoder, bilinear RGBA alpha compositor, and PNG encoder.
///     Used to composite launcher slogan/logo PNG layers onto a configurable transparent canvas without pulling in
///     native imaging libraries or reflection-dependent codecs.
/// </summary>
public static class PerfectWorldPngOverlay
{
    private const int MaxDimension = 4096;
    private const long MaxPixels = 16_777_216L;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public sealed class RgbaImage
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] Pixels { get; }

        public RgbaImage(int width, int height)
        {
            ValidateDimensions(width, height);
            Width = width;
            Height = height;
            Pixels = new byte[checked(width * height * 4)];
        }

        internal RgbaImage(int width, int height, byte[] pixels)
        {
            ValidateDimensions(width, height);
            if (pixels.Length != checked(width * height * 4))
                throw new ArgumentException("Pixel buffer size does not match image dimensions.", nameof(pixels));
            Width = width;
            Height = height;
            Pixels = pixels;
        }
    }

    /// <summary>
    ///     Decodes a non-interlaced PNG image (color types 0/2/3/4/6, 1/2/4/8/16-bit) into an <see cref="RgbaImage"/>.
    ///     Returns <see langword="false"/> if the data is not a supported PNG.
    /// </summary>
    public static bool TryDecodePng(byte[] data, out RgbaImage? image)
    {
        image = null;
        if (data == null || data.Length < 33) return false;
        for (int i = 0; i < PngSignature.Length; i++)
            if (data[i] != PngSignature[i]) return false;

        int pos = 8;
        int width = 0, height = 0;
        byte bitDepth = 0, colorType = 0, compression = 0, filter = 0, interlace = 0;
        bool hasIhdr = false;
        byte[]? palette = null;
        byte[]? trns = null;

        using var idat = new MemoryStream();
        while (pos + 12 <= data.Length)
        {
            uint chunkLen = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
            if (chunkLen > int.MaxValue || pos + 12L + chunkLen > data.Length)
                return false;

            int len = (int)chunkLen;
            int typePos = pos + 4;
            int dataPos = pos + 8;

            uint typeCode = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(typePos, 4));
            if (typeCode == 0x49484452u) // IHDR
            {
                if (len < 13) return false;
                width       = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(dataPos, 4));
                height      = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(dataPos + 4, 4));
                bitDepth    = data[dataPos + 8];
                colorType   = data[dataPos + 9];
                compression = data[dataPos + 10];
                filter      = data[dataPos + 11];
                interlace   = data[dataPos + 12];
                hasIhdr     = true;

                if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension ||
                    (long)width * height > MaxPixels || compression != 0 || filter != 0 || interlace != 0)
                    return false;
            }
            else if (typeCode == 0x504C5445u) // PLTE
            {
                palette = new byte[len];
                Buffer.BlockCopy(data, dataPos, palette, 0, len);
            }
            else if (typeCode == 0x74524E53u) // tRNS
            {
                trns = new byte[len];
                Buffer.BlockCopy(data, dataPos, trns, 0, len);
            }
            else if (typeCode == 0x49444154u) // IDAT
            {
                idat.Write(data, dataPos, len);
            }
            else if (typeCode == 0x49454E44u) // IEND
            {
                break;
            }

            pos = dataPos + len + 4;
        }

        if (!hasIhdr || idat.Length == 0) return false;

        int channels = colorType switch
        {
            0 => 1, // Gray
            2 => 3, // RGB
            3 => 1, // Indexed
            4 => 2, // Gray + Alpha
            6 => 4, // RGBA
            _ => 0
        };
        if (channels == 0) return false;
        if (bitDepth is not (1 or 2 or 4 or 8 or 16)) return false;
        if (colorType == 3 && (palette == null || bitDepth == 16)) return false;
        if (colorType is 2 or 4 or 6 && bitDepth is not (8 or 16)) return false;

        int bitsPerPixel = channels * bitDepth;
        int stride = (checked(width * bitsPerPixel) + 7) / 8;
        int bpp = Math.Max(1, (bitsPerPixel + 7) / 8);
        int expectedRawLen = checked((stride + 1) * height);

        byte[] raw = new byte[expectedRawLen];
        try
        {
            idat.Position = 0;
            using var zlib = new ZLibStream(idat, CompressionMode.Decompress, leaveOpen: true);
            int totalRead = 0;
            while (totalRead < raw.Length)
            {
                int r = zlib.Read(raw, totalRead, raw.Length - totalRead);
                if (r <= 0) break;
                totalRead += r;
            }

            if (totalRead < raw.Length) return false;
        }
        catch
        {
            return false;
        }

        byte[] prevRow = new byte[stride];
        byte[] currRow = new byte[stride];
        byte[] rgba = new byte[checked(width * height * 4)];

        for (int y = 0; y < height; y++)
        {
            int srcOffset = y * (stride + 1);
            byte filterType = raw[srcOffset];
            Buffer.BlockCopy(raw, srcOffset + 1, currRow, 0, stride);

            switch (filterType)
            {
                case 0: // None
                    break;
                case 1: // Sub
                    for (int i = bpp; i < stride; i++)
                        currRow[i] = unchecked((byte)(currRow[i] + currRow[i - bpp]));
                    break;
                case 2: // Up
                    for (int i = 0; i < stride; i++)
                        currRow[i] = unchecked((byte)(currRow[i] + prevRow[i]));
                    break;
                case 3: // Average
                    for (int i = 0; i < stride; i++)
                    {
                        int left = i >= bpp ? currRow[i - bpp] : 0;
                        int up = prevRow[i];
                        currRow[i] = unchecked((byte)(currRow[i] + ((left + up) >> 1)));
                    }
                    break;
                case 4: // Paeth
                    for (int i = 0; i < stride; i++)
                    {
                        int a = i >= bpp ? currRow[i - bpp] : 0;
                        int b = prevRow[i];
                        int c = i >= bpp ? prevRow[i - bpp] : 0;
                        currRow[i] = unchecked((byte)(currRow[i] + PaethPredictor(a, b, c)));
                    }
                    break;
                default:
                    return false;
            }

            ExpandRowToRgba(currRow, rgba, y * width * 4, width, colorType, bitDepth, palette, trns);
            (prevRow, currRow) = (currRow, prevRow);
        }

        image = new RgbaImage(width, height, rgba);
        return true;
    }

    /// <summary>
    ///     Draws <paramref name="source"/> onto <paramref name="canvas"/> preserving aspect ratio inside the target
    ///     rectangle (<paramref name="x"/>, <paramref name="y"/>, <paramref name="width"/>, <paramref name="height"/>)
    ///     using alpha-weighted bilinear sampling and straight-alpha Porter-Duff compositing.
    /// </summary>
    public static void DrawOnto(RgbaImage canvas, RgbaImage source,
        double x, double y, double width, double height, double opacity, CancellationToken token = default)
    {
        if (width <= 0 || height <= 0 || opacity <= 0) return;
        opacity = Math.Clamp(opacity, 0.0, 1.0);

        double scale = Math.Min(width / source.Width, height / source.Height);
        if (!double.IsFinite(scale) || scale <= 0) return;

        double drawWidth = source.Width * scale;
        double drawHeight = source.Height * scale;
        double drawX = x + (width - drawWidth) * 0.5;
        double drawY = y + (height - drawHeight) * 0.5;

        int left   = Math.Max(0, (int)Math.Floor(drawX));
        int top    = Math.Max(0, (int)Math.Floor(drawY));
        int right  = Math.Min(canvas.Width, (int)Math.Ceiling(drawX + drawWidth));
        int bottom = Math.Min(canvas.Height, (int)Math.Ceiling(drawY + drawHeight));
        if (left >= right || top >= bottom) return;

        byte[] dst = canvas.Pixels;
        byte[] src = source.Pixels;
        int dstW = canvas.Width;
        int srcW = source.Width;
        int srcH = source.Height;

        for (int row = top; row < bottom; row++)
        {
            token.ThrowIfCancellationRequested();
            double sy = Math.Clamp((row + 0.5 - drawY) / scale - 0.5, 0.0, srcH - 1);
            int y0 = (int)sy;
            int y1 = Math.Min(y0 + 1, srcH - 1);
            double dy = sy - y0;
            double wy0 = 1.0 - dy;

            for (int col = left; col < right; col++)
            {
                double sx = Math.Clamp((col + 0.5 - drawX) / scale - 0.5, 0.0, srcW - 1);
                int x0 = (int)sx;
                int x1 = Math.Min(x0 + 1, srcW - 1);
                double dx = sx - x0;
                double wx0 = 1.0 - dx;

                int i00 = (y0 * srcW + x0) * 4;
                int i10 = (y0 * srcW + x1) * 4;
                int i01 = (y1 * srcW + x0) * 4;
                int i11 = (y1 * srcW + x1) * 4;

                double wa = wx0 * wy0 * (src[i00 + 3] / 255.0);
                double wb = dx  * wy0 * (src[i10 + 3] / 255.0);
                double wc = wx0 * dy  * (src[i01 + 3] / 255.0);
                double wd = dx  * dy  * (src[i11 + 3] / 255.0);

                double srcAlpha = wa + wb + wc + wd;
                if (srcAlpha <= 1e-6) continue;

                double alpha = srcAlpha * opacity;
                int dstIdx = (row * dstW + col) * 4;
                double dstAlpha = dst[dstIdx + 3] / 255.0;
                double outAlpha = alpha + dstAlpha * (1.0 - alpha);
                if (outAlpha <= 1e-6) continue;

                double invSrcAlpha = 1.0 / srcAlpha;
                double invOutAlpha = 1.0 / outAlpha;
                double dstWeight = dstAlpha * (1.0 - alpha);

                for (int c = 0; c < 3; c++)
                {
                    double sampled = (src[i00 + c] * wa + src[i10 + c] * wb +
                                      src[i01 + c] * wc + src[i11 + c] * wd) * invSrcAlpha;
                    double blended = (sampled * alpha + dst[dstIdx + c] * dstWeight) * invOutAlpha;
                    dst[dstIdx + c] = (byte)Math.Clamp((int)Math.Round(blended), 0, 255);
                }

                dst[dstIdx + 3] = (byte)Math.Clamp((int)Math.Round(outAlpha * 255.0), 0, 255);
            }
        }
    }

    /// <summary>Encodes an <see cref="RgbaImage"/> as a standard 8-bit RGBA PNG into <paramref name="output"/>.</summary>
    public static void EncodePng(RgbaImage image, Stream output)
    {
        output.Write(PngSignature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], image.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], image.Height);
        ihdr[8]  = 8; // 8-bit depth
        ihdr[9]  = 6; // RGBA
        ihdr[10] = 0; // deflate
        ihdr[11] = 0; // adaptive filter method 0
        ihdr[12] = 0; // no interlace
        WriteChunk(output, "IHDR"u8, ihdr);

        byte[] compressed;
        using (var ms = new MemoryStream(Math.Max(4096, image.Width * image.Height / 4)))
        {
            using (var zlib = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                int rowBytes = image.Width * 4;
                byte[] scanline = new byte[1 + rowBytes];
                scanline[0] = 0; // filter None (near-instant on large transparent overlays)
                for (int y = 0; y < image.Height; y++)
                {
                    Buffer.BlockCopy(image.Pixels, y * rowBytes, scanline, 1, rowBytes);
                    zlib.Write(scanline, 0, scanline.Length);
                }
            }
            compressed = ms.ToArray();
        }

        WriteChunk(output, "IDAT"u8, compressed);
        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private static void ExpandRowToRgba(byte[] row, byte[] rgba, int dstStart, int width,
        byte colorType, byte bitDepth, byte[]? palette, byte[]? trns)
    {
        switch (colorType)
        {
            case 6: // RGBA
                if (bitDepth == 8)
                {
                    Buffer.BlockCopy(row, 0, rgba, dstStart, width * 4);
                }
                else
                {
                    for (int x = 0; x < width; x++)
                    {
                        int s = x * 8, d = dstStart + x * 4;
                        rgba[d]     = row[s];
                        rgba[d + 1] = row[s + 2];
                        rgba[d + 2] = row[s + 4];
                        rgba[d + 3] = row[s + 6];
                    }
                }
                break;

            case 2: // RGB
                int trR = trns is { Length: >= 6 } ? (bitDepth == 16 ? BinaryPrimitives.ReadUInt16BigEndian(trns.AsSpan(0, 2)) : trns[1]) : -1;
                int trG = trns is { Length: >= 6 } ? (bitDepth == 16 ? BinaryPrimitives.ReadUInt16BigEndian(trns.AsSpan(2, 2)) : trns[3]) : -1;
                int trB = trns is { Length: >= 6 } ? (bitDepth == 16 ? BinaryPrimitives.ReadUInt16BigEndian(trns.AsSpan(4, 2)) : trns[5]) : -1;
                int step2 = bitDepth == 16 ? 6 : 3;
                for (int x = 0; x < width; x++)
                {
                    int s = x * step2, d = dstStart + x * 4;
                    byte r = row[s];
                    byte g = row[s + (bitDepth == 16 ? 2 : 1)];
                    byte b = row[s + (bitDepth == 16 ? 4 : 2)];
                    bool transparent = trR >= 0 && (bitDepth == 16
                        ? BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(s, 2)) == trR &&
                          BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(s + 2, 2)) == trG &&
                          BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(s + 4, 2)) == trB
                        : r == trR && g == trG && b == trB);
                    rgba[d]     = r;
                    rgba[d + 1] = g;
                    rgba[d + 2] = b;
                    rgba[d + 3] = transparent ? (byte)0 : (byte)255;
                }
                break;

            case 4: // Gray + Alpha
                int step4 = bitDepth == 16 ? 4 : 2;
                for (int x = 0; x < width; x++)
                {
                    int s = x * step4, d = dstStart + x * 4;
                    byte gray = row[s];
                    byte alpha = row[s + (bitDepth == 16 ? 2 : 1)];
                    rgba[d] = rgba[d + 1] = rgba[d + 2] = gray;
                    rgba[d + 3] = alpha;
                }
                break;

            case 3: // Indexed PLTE
                int maxIndex = (palette!.Length / 3) - 1;
                for (int x = 0; x < width; x++)
                {
                    int idx = ReadPackedSample(row, x, bitDepth);
                    if (idx > maxIndex) idx = 0;
                    int p = idx * 3, d = dstStart + x * 4;
                    rgba[d]     = palette[p];
                    rgba[d + 1] = palette[p + 1];
                    rgba[d + 2] = palette[p + 2];
                    rgba[d + 3] = trns != null && idx < trns.Length ? trns[idx] : (byte)255;
                }
                break;

            case 0: // Grayscale
                int trGray = trns is { Length: >= 2 } ? BinaryPrimitives.ReadUInt16BigEndian(trns.AsSpan(0, 2)) : -1;
                int maxVal = (1 << Math.Min((int)bitDepth, 8)) - 1;
                for (int x = 0; x < width; x++)
                {
                    int rawSample = bitDepth == 16
                        ? BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(x * 2, 2))
                        : ReadPackedSample(row, x, bitDepth);
                    byte gray = bitDepth == 16
                        ? (byte)(rawSample >> 8)
                        : bitDepth == 8
                            ? (byte)rawSample
                            : (byte)(rawSample * 255 / maxVal);
                    int d = dstStart + x * 4;
                    rgba[d] = rgba[d + 1] = rgba[d + 2] = gray;
                    rgba[d + 3] = (trGray >= 0 && rawSample == trGray) ? (byte)0 : (byte)255;
                }
                break;
        }
    }

    private static int ReadPackedSample(byte[] row, int pixelIndex, byte bitDepth) =>
        bitDepth switch
        {
            8 => row[pixelIndex],
            4 => (row[pixelIndex >> 1] >> ((1 - (pixelIndex & 1)) * 4)) & 0x0F,
            2 => (row[pixelIndex >> 2] >> ((3 - (pixelIndex & 3)) * 2)) & 0x03,
            1 => (row[pixelIndex >> 3] >> (7 - (pixelIndex & 7))) & 0x01,
            _ => 0
        };

    private static int PaethPredictor(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header[..4], payload.Length);
        type.CopyTo(header[4..8]);
        output.Write(header);
        if (!payload.IsEmpty) output.Write(payload);

        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc32(crc, type);
        crc = UpdateCrc32(crc, payload);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension ||
            (long)width * height > MaxPixels)
        {
            throw new InvalidDataException($"PNG dimensions out of range: {width}x{height}.");
        }
    }
}
