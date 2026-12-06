using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Hi3Helper.PerfectWorld.Core.Utils;

/// <summary>
///     Zero-dependency, NativeAOT-safe reader for Qt external binary resource archives (<c>qres</c> v1–v3,
///     e.g. <c>ResData\1264.dat</c> for P5X and <c>ResData\1289.dat</c> for 异环/NTE). Supports both uncompressed
///     and zlib-compressed entries without loading Qt or executing any vendor component.
/// </summary>
public static class PerfectWorldQtResource
{
    private const int MaxPayloadBytes = 32 * 1024 * 1024;
    private const int MaxArchiveBytes = 128 * 1024 * 1024;
    private const int MaxNodeCount = 1_000_000;
    private const int MaxReasonableDimension = 20000;

    private static ReadOnlySpan<byte> QresMagic => "qres"u8;
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    ///     Reads a single file from a <c>qres</c> archive by its exact virtual RCC path
    ///     (e.g. <c>res/res/1289/main/slogan.png</c>), inflating zlib-compressed payloads automatically.
    /// </summary>
    public static bool TryReadFile(byte[] archive, string resourcePath, out byte[] payload)
    {
        payload = [];
        if (string.IsNullOrWhiteSpace(resourcePath)) return false;
        if (!TryParseHeader(archive, out QresHeader h)) return false;

        string[] parts = resourcePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;

        int current = 0;
        int startPart = 0;
        if (!TryReadNodeName(archive, h, 0, out string rootName)) return false;
        if (rootName.Length > 0)
        {
            if (!string.Equals(parts[0], rootName, StringComparison.OrdinalIgnoreCase))
                return false;
            startPart = 1;
        }

        for (int p = startPart; p < parts.Length; p++)
        {
            if (!TryGetNodeOffset(h, current, out int nodeOff)) return false;
            ushort flags = ReadU16(archive, nodeOff + 4);
            if ((flags & 2) == 0) return false; // not a directory

            int childCount = checked((int)ReadU32(archive, nodeOff + 6));
            int firstChild = checked((int)ReadU32(archive, nodeOff + 10));
            if (childCount < 0 || firstChild < 0 || firstChild > h.NodeCount || childCount > h.NodeCount - firstChild)
                return false;

            int found = -1;
            for (int i = firstChild; i < firstChild + childCount; i++)
            {
                if (TryReadNodeName(archive, h, i, out string name) &&
                    string.Equals(name, parts[p], StringComparison.OrdinalIgnoreCase))
                {
                    found = i;
                    break;
                }
            }

            if (found < 0) return false;
            current = found;
        }

        return TryReadFilePayload(archive, h, current, out payload);
    }

    /// <summary>
    ///     Walks the entire <c>qres</c> directory tree, reads every PNG entry (decompressing zlib entries as needed),
    ///     and returns the largest wide-landscape PNG matching <paramref name="minWidth"/>.
    /// </summary>
    public static bool TryReadLargestLandscapePng(byte[] archive, int minWidth, out byte[] pngBytes)
    {
        pngBytes = [];
        if (!TryParseHeader(archive, out QresHeader h)) return false;

        byte[]? best = null;
        for (int i = 0; i < h.NodeCount; i++)
        {
            if (!TryGetNodeOffset(h, i, out int nodeOff)) continue;
            ushort flags = ReadU16(archive, nodeOff + 4);
            if ((flags & 2) != 0) continue; // skip directories

            if (!TryReadNodeName(archive, h, i, out string name)) continue;
            if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;

            if (!TryReadFilePayload(archive, h, i, out byte[] candidate)) continue;
            if (candidate.Length < 24 || !candidate.AsSpan(0, 8).SequenceEqual(PngSignature)) continue;

            int width = BinaryPrimitives.ReadInt32BigEndian(candidate.AsSpan(16, 4));
            int height = BinaryPrimitives.ReadInt32BigEndian(candidate.AsSpan(20, 4));

            bool isLandscape = width > height;
            bool isSane = width is > 0 and < MaxReasonableDimension && height is > 0 and < MaxReasonableDimension;
            if (isSane && isLandscape && width >= minWidth && (best == null || candidate.Length > best.Length))
            {
                best = candidate;
            }
        }

        if (best == null) return false;
        pngBytes = best;
        return true;
    }

    private readonly record struct QresHeader(int TreeOffset, int DataOffset, int NamesOffset, int NodeSize, int NodeCount);

    private static bool TryParseHeader(byte[] archive, out QresHeader header)
    {
        header = default;
        if (archive == null || archive.Length < 20 || archive.Length > MaxArchiveBytes) return false;
        if (!archive.AsSpan(0, 4).SequenceEqual(QresMagic)) return false;

        uint version = ReadU32(archive, 4);
        if (version is < 1 or > 3) return false;

        long tree = ReadU32(archive, 8);
        long data = ReadU32(archive, 12);
        long names = ReadU32(archive, 16);
        if (tree < 20 || tree > archive.Length || data < 20 || data > archive.Length || names < 20 || names > archive.Length)
            return false;

        int nodeSize = version >= 3 ? 22 : 14;
        long treeEnd = archive.Length;
        if (data > tree) treeEnd = Math.Min(treeEnd, data);
        if (names > tree) treeEnd = Math.Min(treeEnd, names);

        long nodeCount = (treeEnd - tree) / nodeSize;
        if (nodeCount < 1 || nodeCount > MaxNodeCount) return false;

        header = new QresHeader((int)tree, (int)data, (int)names, nodeSize, (int)nodeCount);
        return true;
    }

    private static bool TryGetNodeOffset(QresHeader h, int index, out int offset)
    {
        offset = 0;
        if (index < 0 || index >= h.NodeCount) return false;
        long pos = (long)h.TreeOffset + (long)index * h.NodeSize;
        if (pos < 0 || pos + h.NodeSize > int.MaxValue) return false;
        offset = (int)pos;
        return true;
    }

    private static bool TryReadNodeName(byte[] archive, QresHeader h, int index, out string name)
    {
        name = string.Empty;
        if (!TryGetNodeOffset(h, index, out int nodeOff)) return false;
        if (nodeOff + 4 > archive.Length) return false;

        long namePos = (long)h.NamesOffset + ReadU32(archive, nodeOff);
        if (namePos < 0 || namePos + 6 > archive.Length) return false;

        int charCount = ReadU16(archive, (int)namePos);
        long byteLen = (long)charCount * 2;
        long start = namePos + 6;
        if (start < 0 || byteLen < 0 || start + byteLen > archive.Length) return false;

        name = Encoding.BigEndianUnicode.GetString(archive, (int)start, (int)byteLen);
        return true;
    }

    private static bool TryReadFilePayload(byte[] archive, QresHeader h, int nodeIndex, out byte[] payload)
    {
        payload = [];
        if (!TryGetNodeOffset(h, nodeIndex, out int nodeOff)) return false;
        if (nodeOff + 14 > archive.Length) return false;

        ushort flags = ReadU16(archive, nodeOff + 4);
        if ((flags & 2) != 0) return false; // directory
        // Flag bit 0 = zlib compressed; reject unknown compression modes (e.g. zstd flag bit 2 if ever unsupported).
        if ((flags & ~1) != 0) return false;

        long recordPos = (long)h.DataOffset + ReadU32(archive, nodeOff + 10);
        if (recordPos < 0 || recordPos + 4 > archive.Length) return false;

        uint packedLen = ReadU32(archive, (int)recordPos);
        if (packedLen > MaxPayloadBytes) return false;

        long dataStart = recordPos + 4;
        if (dataStart < 0 || dataStart + packedLen > archive.Length) return false;

        if ((flags & 1) == 0)
        {
            payload = archive.AsSpan((int)dataStart, (int)packedLen).ToArray();
            return true;
        }

        if (packedLen < 4) return false;
        uint expandedLen = ReadU32(archive, (int)dataStart);
        if (expandedLen > MaxPayloadBytes) return false;

        try
        {
            byte[] inflated = new byte[expandedLen];
            using var input = new MemoryStream(archive, (int)dataStart + 4, (int)packedLen - 4, false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            zlib.ReadExactly(inflated);
            payload = inflated;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static ushort ReadU16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));

    private static uint ReadU32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
}
