using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using DRN.Framework.Utils.Validators;
using SkiaSharp;
using static DRN.Framework.Utils.Validators.ImageUploadStatus;

namespace DRN.Test.Unit.Tests.Framework.Utils.Validators;

public class PngUploadTests
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly ImageUploadLimits Limits = new(maxFileSize: 100 * 1024, maxDimension: 2048, maxPixelBytes: 16 * 1024 * 1024);

    [Theory]
    [DataMemberUnit(nameof(PngCases))]
    public Task ProcessAsync_Should_Only_Return_Valid_Bounded_Pngs(string scenario, byte[] png, ImageUploadStatus expected)
        => AssertPngAsync(scenario, png, Limits, expected);

    [Theory]
    [DataInlineUnit(7, DimensionsExceeded)]
    [DataInlineUnit(8, Success)]
    public Task ProcessAsync_Should_Only_Count_Rgba16_Pixel_Bytes(int maxPixelBytes, ImageUploadStatus expected)
    {
        var limits = new ImageUploadLimits(maxFileSize: 1024, maxDimension: 1, maxPixelBytes: maxPixelBytes);
        var png = Png(Compress(new byte[9]), depth: 16);
        return AssertPngAsync("one RGBA16 pixel and one filter byte", png, limits, expected);
    }

    [Fact]
    public void Process_Should_Preserve_Palette_Transparency_Including_Implicit_Opaque_Entries()
    {
        using var png = new MemoryStream();
        WriteHeader(png, 3, 1, depth: 2, colorType: 3);
        WriteChunk(png, "PLTE"u8, [255, 0, 0, 0, 255, 0, 0, 0, 255]);
        WriteChunk(png, "tRNS"u8, [0, 128]);
        WriteChunk(png, "IDAT"u8, Compress([0, 0b00011000])); // Indices 0, 1, 2 and two padding bits.
        WriteChunk(png, "IEND"u8, []);

        var result = ImageUploadProcessor.Process(png.ToArray(), Limits);

        result.Status.Should().Be(Success);
        using var decoded = SKBitmap.Decode(result.ImageData);
        Assert.NotNull(decoded);
        decoded.GetPixel(0, 0).Alpha.Should().Be(0);
        decoded.GetPixel(1, 0).Alpha.Should().Be(128);
        decoded.GetPixel(1, 0).Green.Should().Be(255);
        decoded.GetPixel(2, 0).Should().Be(SKColors.Blue);
    }

    [Fact]
    public void Process_Should_Unpack_Grayscale_Adam7_Rows_With_Independent_Byte_Padding()
    {
        using var png = new MemoryStream();
        WriteHeader(png, 9, 8, depth: 1, colorType: 0, interlace: 1);
        // The first six passes have 11 one-byte rows. Pass seven has four nine-pixel rows.
        // In the bottom row, only the ninth pixel is white.
        var rows = new byte[11 * 2 + 4 * 3];
        rows[^1] = 0x80;
        WriteChunk(png, "IDAT"u8, Compress(rows));
        WriteChunk(png, "IEND"u8, []);

        var result = ImageUploadProcessor.Process(png.ToArray(), Limits);

        result.Status.Should().Be(Success);
        using var decoded = SKBitmap.Decode(result.ImageData);
        Assert.NotNull(decoded);
        decoded.GetPixel(7, 7).Should().Be(SKColors.Black);
        decoded.GetPixel(8, 6).Should().Be(SKColors.Black);
        decoded.GetPixel(8, 7).Should().Be(SKColors.White);
    }

    [Fact]
    public void Process_Should_Discard_Png_Exif_And_Keep_The_Pixels()
    {
        // Little-endian TIFF directory with an orientation tag in the PNG eXIf chunk.
        var png = Png(Compress([0, 255, 0, 0, 255, 0, 0, 255, 255]), "eXIf"u8,
            [73, 73, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0], width: 2);

        var result = ImageUploadProcessor.Process(png, Limits);

        result.Status.Should().Be(Success);
        result.ImageData.AsSpan().IndexOf("eXIf"u8).Should().Be(-1);
        using var decoded = SKBitmap.Decode(result.ImageData);
        Assert.NotNull(decoded);
        decoded.GetPixel(0, 0).Should().Be(SKColors.Red);
        decoded.GetPixel(decoded.Width - 1, decoded.Height - 1).Should().Be(SKColors.Blue);
    }

    [Fact]
    public void Process_Should_Convert_Linear_Pixels_To_Srgb_Before_Discarding_Gamma()
    {
        // gAMA stores gamma multiplied by 100000. Linear 128/255 maps to sRGB 188/255.
        var png = Png(Compress([0, 128, 128, 128, 255]), "gAMA"u8, [0, 1, 0x86, 0xA0]);

        var result = ImageUploadProcessor.Process(png, Limits);

        result.Status.Should().Be(Success);
        using var decoded = SKBitmap.Decode(result.ImageData);
        Assert.NotNull(decoded);
        Assert.InRange((int)decoded.GetPixel(0, 0).Red, 186, 190);
        ImageUploadProcessor.Process(result.ImageData, Limits).Status.Should().Be(Success);
    }

    [Fact]
    public async Task ProcessAsync_Should_Accept_The_Full_Rgba_Pixel_Budget_Plus_Row_Filters()
    {
        using var compressed = new MemoryStream();
        var row = new byte[1 + 2048 * 4];
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var i = 0; i < 2048; i++)
                zlib.Write(row);
        }

        var png = Png(compressed.ToArray(), width: 2048, height: 2048);
        await AssertPngAsync("2048 by 2048 RGBA pixels", png, Limits, Success);
    }

    [Theory]
    [DataInlineUnit(1364, 3)] // 4095 filtered bytes
    [DataInlineUnit(1023, 4)] // 4096
    [DataInlineUnit(240, 17)] // 4097
    public async Task ProcessAsync_Should_Decode_One_Byte_Idats_Around_The_Inflation_Buffer_Size(int width, int height)
    {
        using var png = new MemoryStream();
        WriteHeader(png, width, height, depth: 8, colorType: 0);
        var compressed = Compress(new byte[(width + 1) * height]);
        for (var i = 0; i < compressed.Length; i++)
            WriteChunk(png, "IDAT"u8, compressed.AsSpan(i, 1));
        WriteChunk(png, "IEND"u8, []);

        await AssertPngAsync("one compressed byte per IDAT", png.ToArray(), Limits, Success);
    }

    [Fact]
    public void Process_Should_Reject_Nonconsecutive_Idats()
    {
        using var png = new MemoryStream();
        WriteHeader(png, 1, 1, depth: 8, colorType: 6);
        var compressed = Compress([0, 10, 20, 30, 255]);
        WriteChunk(png, "IDAT"u8, compressed.AsSpan(0, 1));
        WriteChunk(png, "tEXt"u8, "key\0value"u8);
        WriteChunk(png, "IDAT"u8, compressed.AsSpan(1));
        WriteChunk(png, "IEND"u8, []);

        ImageUploadProcessor.Process(png.ToArray(), Limits).Status.Should().Be(InvalidImage);
    }

    private static async Task AssertPngAsync(string scenario, byte[] png, ImageUploadLimits limits, ImageUploadStatus expected)
    {
        using var stream = new MemoryStream(png);

        var result = await ImageUploadProcessor.ProcessAsync(stream, limits);

        result.Status.Should().Be(expected, "the PNG contains {0}", scenario);
        if (expected == Success)
            result.ImageData.Should().StartWith(Signature);
        else
            result.ImageData.Should().BeEmpty();
    }

    public static IEnumerable<object[]> PngCases()
    {
        var row = Compress([0, 10, 20, 30, 255]);
        yield return ["a chunk larger than the remaining input", (byte[])[.. Signature, 0x7F, 0xFF, 0xFF, 0xFF, .. "IHDR"u8, 0, 0, 0, 0], InvalidImage];
        yield return ["a chunk with the length high bit set", (byte[])[.. Signature, 0x80, 0, 0, 0, .. "IHDR"u8, 0, 0, 0, 0], InvalidImage];
        yield return ["a split zlib header", Png(row), Success];
        yield return ["a short row", Png(Compress(new byte[4])), InvalidImage];
        yield return ["an extra inflated byte", Png(Compress(new byte[6])), InvalidImage];
        yield return ["an invalid row filter", Png(Compress([5, 0, 0, 0, 0])), InvalidImage];
        yield return ["a truncated zlib trailer", Png(row.AsSpan(..^1)), InvalidImage];
        yield return ["data after the zlib stream", Png([.. row, 0]), InvalidImage];

        var badChecksum = row.ToArray();
        badChecksum[^1] ^= 1;
        yield return ["a bad zlib checksum with valid chunk CRCs", Png(badChecksum), InvalidImage];
        var badCrc = Png(row);
        badCrc[^1] ^= 1;
        yield return ["a bad IEND CRC", badCrc, InvalidImage];
        var badIdatCrc = Png(row);
        badIdatCrc[^13] ^= 1;
        yield return ["a bad IDAT CRC", badIdatCrc, InvalidImage];
        yield return ["no IEND", Png(row)[..^12], InvalidImage];
        yield return ["data after IEND", (byte[])[.. Png(row), 0], InvalidImage];

        var text = Compress("value"u8);
        yield return ["plain iTXt", Png(row, "iTXt"u8, "key\0\0\0\0\0value"u8), Success];
        yield return ["compressed iTXt", Png(row, "iTXt"u8, [.. "key\0"u8, 1, 0, 0, 0, .. text]), UnsupportedPng];
        yield return ["zTXt", Png(row, "zTXt"u8, [.. "key\0\0"u8, .. text]), UnsupportedPng];
        yield return ["iCCP", Png(row, "iCCP"u8, [.. "icc\0\0"u8, .. text]), UnsupportedPng];
        yield return ["animation control", Png(row, "acTL"u8, [0, 0, 0, 1, 0, 0, 0, 0]), UnsupportedPng];
        yield return ["late zTXt", Png(row, "zTXt"u8, [.. "key\0\0"u8, .. text], afterIdat: true), UnsupportedPng];
        yield return ["late frame control", Png(row, "fcTL"u8, new byte[26], afterIdat: true), UnsupportedPng];
        yield return ["late frame data", Png(row, "fdAT"u8, [0, 0, 0, 1, .. row], afterIdat: true), UnsupportedPng];
        yield return ["gain map data", Png(row, "gdAT"u8, row, afterIdat: true), UnsupportedPng];

        // Only Adam7 passes 1, 6 and 7 contain pixels, with one filter byte per pass.
        yield return ["a 2x2 Adam7 image", Png(Compress(new byte[19]), width: 2, height: 2, interlace: 1), Success];
        yield return ["zero width", Png(row, width: 0), InvalidImage];
        yield return ["zero height", Png(row, height: 0), InvalidImage];
        yield return ["the maximum width", Png(Compress(new byte[1 + 2048 * 4]), width: 2048), Success];
        yield return ["excess width", Png(Compress(new byte[1 + 2049 * 4]), width: 2049), DimensionsExceeded];
        yield return ["the maximum height", Png(Compress(new byte[2048 * 5]), height: 2048), Success];
        yield return ["excess height", Png(Compress(new byte[2049 * 5]), height: 2049), DimensionsExceeded];
        yield return ["over 16 MiB of RGBA16 pixels", Png(row, width: 2048, height: 1025, depth: 16), DimensionsExceeded];
    }

    private static byte[] Compress(ReadOnlySpan<byte> source)
    {
        using var stream = new MemoryStream();
        using (var zlib = new ZLibStream(stream, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(source);
        return stream.ToArray();
    }

    private static byte[] Png(ReadOnlySpan<byte> compressed, ReadOnlySpan<byte> chunk = default,
        ReadOnlySpan<byte> data = default, int width = 1, int height = 1, byte depth = 8, byte interlace = 0,
        bool afterIdat = false)
    {
        using var png = new MemoryStream();
        WriteHeader(png, width, height, depth, colorType: 6, interlace: interlace);
        if (!chunk.IsEmpty && !afterIdat) WriteChunk(png, chunk, data);
        WriteChunk(png, "IDAT"u8, compressed[..1]);
        WriteChunk(png, "IDAT"u8, compressed[1..]);
        if (afterIdat) WriteChunk(png, chunk, data);
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteHeader(MemoryStream png, int width, int height, byte depth, byte colorType, byte interlace = 0)
    {
        png.Write(Signature);
        Span<byte> header = [0, 0, 0, 0, 0, 0, 0, 0, depth, colorType, 0, 0, interlace];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        WriteChunk(png, "IHDR"u8, header);
    }

    private static void WriteChunk(MemoryStream png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        png.Write(word);
        var start = (int)png.Position;
        png.Write(type);
        png.Write(data);
        var crc = Crc32.HashToUInt32(png.GetBuffer().AsSpan(start, type.Length + data.Length));
        BinaryPrimitives.WriteUInt32BigEndian(word, crc);
        png.Write(word);
    }
}
