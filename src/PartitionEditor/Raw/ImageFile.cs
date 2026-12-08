using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace PartitionEditor.Raw;

/// <summary>Sidecar written next to every image ("image.img.json"): what the image holds and its SHA-256.</summary>
public sealed class ImageMeta
{
    public string Format { get; set; } = "Partition Editor image";
    public int Version { get; set; } = 1;
    /// <summary>Uncompressed length in bytes (the size the image occupies on a disk).</summary>
    public long Length { get; set; }
    /// <summary>SHA-256 of the uncompressed image data, lower-case hex.</summary>
    public string Sha256 { get; set; } = "";
    public bool Compressed { get; set; }
    /// <summary>Unused filesystem clusters were stored as zeros (smaller compressed image, identical files).</summary>
    public bool Compacted { get; set; }
    public int SectorSize { get; set; }
    public string Source { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
}

/// <summary>Reads raw (.img) and gzip-compressed (.img.gz) images uniformly.</summary>
public static class ImageFile
{
    public static string MetaPath(string image) => image + ".json";

    public static ImageMeta? ReadMeta(string image)
    {
        try { return File.Exists(MetaPath(image)) ? JsonSerializer.Deserialize<ImageMeta>(File.ReadAllText(MetaPath(image))) : null; }
        catch { return null; }
    }

    public static void WriteMeta(string image, ImageMeta meta) =>
        File.WriteAllText(MetaPath(image), JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));

    public static bool IsCompressed(string image, ImageMeta? meta) =>
        meta?.Compressed ?? image.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);

    /// <summary>Uncompressed length. Compressed images need their sidecar, because gzip does not record sizes above 4 GiB.</summary>
    public static long GetLength(string image)
    {
        var meta = ReadMeta(image);
        if (meta != null && meta.Length > 0) return meta.Length;
        if (IsCompressed(image, meta)) throw new InvalidOperationException($"The compressed image has no '{Path.GetFileName(MetaPath(image))}' next to it, so its size is unknown.");
        return new FileInfo(image).Length;
    }

    public static Stream OpenRead(string image)
    {
        var fs = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return IsCompressed(image, ReadMeta(image)) ? new GZipStream(fs, CompressionMode.Decompress) : fs;
    }

    /// <summary>Re-reads the whole image and compares its SHA-256 with the sidecar. Returns (ok, actual, expected).</summary>
    public static (bool Ok, string Actual, string? Expected) Verify(string image, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var meta = ReadMeta(image);
        long len = GetLength(image);
        using var s = OpenRead(image);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[4 << 20];
        long done = 0;
        int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buf, 0, n);
            done += n;
            progress?.Report(new ToolProgress(len > 0 ? Math.Min(1, (double)done / len) : 0, $"Verifying… {Core.Units.Format(done)} of {Core.Units.Format(len)}"));
        }
        string actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        bool ok = meta != null && !string.IsNullOrEmpty(meta.Sha256) && actual == meta.Sha256 && done == meta.Length;
        return (ok, actual, meta?.Sha256);
    }
}
