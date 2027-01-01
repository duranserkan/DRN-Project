using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;

namespace DRN.Framework.Utils.Validators;

internal static class PngUploadGuard
{
    internal static ImageUploadStatus Validate(ReadOnlySpan<byte> png, ImageUploadLimits limits, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var chunks = png[8..]; // The caller has already verified the PNG signature.
        if (!TryReadChunk(ref chunks, out var first, out var header) || !first.SequenceEqual("IHDR"u8) || header.Length != 13)
            return ImageUploadStatus.InvalidImage;

        var result = ValidateHeader(header, limits, out var remaining);
        return result == ImageUploadStatus.Success ? ValidateChunks(chunks, remaining, cancellationToken) : result;
    }

    private static ImageUploadStatus ValidateChunks(ReadOnlySpan<byte> chunks, long remaining, CancellationToken cancellationToken)
    {
        // All consecutive IDAT payloads form one zlib stream. Skia can accept excess data after the last row.
        using var decoder = new ZLibDecoder();
        Span<byte> scratch = stackalloc byte[4096];
        var status = OperationStatus.NeedMoreData;
        var started = false;
        var ended = false;
        while (TryReadChunk(ref chunks, out var type, out var data))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (type.SequenceEqual("IDAT"u8))
            {
                if (ended || !TryInflate(data, decoder, scratch, ref status, ref remaining, cancellationToken))
                    return ImageUploadStatus.InvalidImage;

                started = true;
                continue;
            }

            ended = started;
            if (type.SequenceEqual("IEND"u8))
                return data.IsEmpty && chunks.IsEmpty && status == OperationStatus.Done && remaining == 0
                    ? ImageUploadStatus.Success
                    : ImageUploadStatus.InvalidImage;

            var result = ValidateOtherChunk(type, data);
            if (result != ImageUploadStatus.Success)
                return result;
        }

        return ImageUploadStatus.InvalidImage;
    }

    private static bool TryInflate(ReadOnlySpan<byte> data, ZLibDecoder decoder, Span<byte> scratch,
        ref OperationStatus status, ref long remaining, CancellationToken cancellationToken)
    {
        while (!data.IsEmpty || status == OperationStatus.DestinationTooSmall)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (status == OperationStatus.Done)
                return false;

            var output = remaining < scratch.Length ? scratch[..((int)remaining + 1)] : scratch;
            status = decoder.Decompress(data, output, out var consumed, out var written);
            if (status == OperationStatus.InvalidData || written > remaining)
                return false;

            var stalled = consumed == 0 && written == 0;
            if (stalled && (!data.IsEmpty || status == OperationStatus.DestinationTooSmall))
                return false;

            remaining -= written;
            data = data[consumed..];
        }

        return true;
    }

    private static ImageUploadStatus ValidateOtherChunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        if (type.SequenceEqual("IHDR"u8))
            return ImageUploadStatus.InvalidImage;

        if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8) ||
            type.SequenceEqual("iCCP"u8) || type.SequenceEqual("zTXt"u8) || type.SequenceEqual("gdAT"u8))
            return ImageUploadStatus.UnsupportedPng;

        if (!type.SequenceEqual("iTXt"u8))
            return ImageUploadStatus.Success;

        var keywordEnd = data.IndexOf((byte)0);
        if (keywordEnd is < 1 or > 79 || keywordEnd + 1 >= data.Length)
            return ImageUploadStatus.InvalidImage;
        return data[keywordEnd + 1] == 0 ? ImageUploadStatus.Success : ImageUploadStatus.UnsupportedPng;
    }

    private static int BitsPerPixel(byte colorType, byte depth) => colorType switch
    {
        0 when depth is 1 or 2 or 4 or 8 or 16 => depth,
        2 when depth is 8 or 16 => depth * 3,
        3 when depth is 1 or 2 or 4 or 8 => depth,
        4 when depth is 8 or 16 => depth * 2,
        6 when depth is 8 or 16 => depth * 4,
        _ => 0
    };

    private static ImageUploadStatus ValidateHeader(ReadOnlySpan<byte> header, ImageUploadLimits limits, out long filteredBytes)
    {
        filteredBytes = 0;
        var width = BinaryPrimitives.ReadInt32BigEndian(header);
        var height = BinaryPrimitives.ReadInt32BigEndian(header[4..]);
        if (width <= 0 || height <= 0)
            return ImageUploadStatus.InvalidImage;
        if (!limits.AllowsDimensions(width, height))
            return ImageUploadStatus.DimensionsExceeded;

        var bitsPerPixel = BitsPerPixel(header[9], header[8]);
        if (bitsPerPixel == 0 || header[10] != 0 || header[11] != 0 || header[12] > 1)
            return ImageUploadStatus.InvalidImage;

        // PNG sections 7 and 8. Each nonempty pass row is byte-aligned and carries one extra filter byte.
        long pixelBytes = 0;
        long filterBytes = 0;
        if (header[12] == 0)
            AddPass(0, 0, 1, 1);
        else
        {
            AddPass(0, 0, 8, 8);
            AddPass(4, 0, 8, 8);
            AddPass(0, 4, 4, 8);
            AddPass(2, 0, 4, 4);
            AddPass(0, 2, 2, 4);
            AddPass(1, 0, 2, 2);
            AddPass(0, 1, 1, 2);
        }

        if (pixelBytes > limits.MaxPixelBytes)
            return ImageUploadStatus.DimensionsExceeded;

        filteredBytes = pixelBytes + filterBytes;
        return ImageUploadStatus.Success;

        void AddPass(int x, int y, int xStep, int yStep)
        {
            if (x >= width || y >= height) return;
            var columns = ((long)width - x + xStep - 1) / xStep;
            var rows = ((long)height - y + yStep - 1) / yStep;
            pixelBytes += rows * ((columns * bitsPerPixel + 7) / 8);
            filterBytes += rows;
        }
    }

    private static bool TryReadChunk(ref ReadOnlySpan<byte> chunks, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> data)
    {
        type = data = default;
        if (chunks.Length < 12) return false;
        var length = BinaryPrimitives.ReadInt32BigEndian(chunks);
        if (length < 0 || length > chunks.Length - 12) return false;

        var crc = BinaryPrimitives.ReadUInt32BigEndian(chunks[(8 + length)..]);
        if (Crc32.HashToUInt32(chunks.Slice(4, 4 + length)) != crc) return false;

        type = chunks.Slice(4, 4);
        data = chunks.Slice(8, length);
        chunks = chunks[(12 + length)..];
        return true;
    }
}
