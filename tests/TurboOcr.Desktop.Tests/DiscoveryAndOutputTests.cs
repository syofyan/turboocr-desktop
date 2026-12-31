using System.Text;
using TurboOcr.Desktop.Application;
using TurboOcr.Desktop.Domain;
using Xunit;

namespace TurboOcr.Desktop.Tests;

public class DiscoveryAndOutputTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), $"turbo-ocr-test-{Guid.NewGuid():N}");

    public DiscoveryAndOutputTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    void Touch(string relative, int bytes = 10)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    [Fact]
    public void Discover_NonRecursive_OnlyTopLevelPdfSorted()
    {
        Touch("b.PDF");
        Touch("a.pdf");
        Touch("note.txt");
        Touch("sub/c.pdf");

        var files = InputFileDiscovery.Discover(_root, includeSubfolders: false, maxBytes: 1024);

        Assert.Equal(new[] { "a.pdf", "b.PDF" }, files.Select(f => f.RelativePath));
        Assert.All(files, f => Assert.False(f.IsOversized));
    }

    [Fact]
    public void Discover_Recursive_PreservesRelativeSubfolders()
    {
        Touch("a.pdf");
        Touch("sub/c.pdf");
        Touch("sub/deep/d.pdf");

        var files = InputFileDiscovery.Discover(_root, includeSubfolders: true, maxBytes: 1024);

        Assert.Equal(new[] { "a.pdf", "sub/c.pdf", "sub/deep/d.pdf" }, files.Select(f => f.RelativePath));
    }

    [Fact]
    public void Discover_IncludesImagesAndPdfWithKindsAndCaseInsensitiveExtensions()
    {
        Touch("doc.pdf");
        Touch("scan.PNG");
        Touch("photo.jpg");
        Touch("sub/flyer.JPEG");
        Touch("notes.txt");
        Touch("archive.zip");

        var files = InputFileDiscovery.Discover(_root, includeSubfolders: true, maxBytes: 1024);

        Assert.Equal(new[] { "doc.pdf", "photo.jpg", "scan.PNG", "sub/flyer.JPEG" }, files.Select(f => f.RelativePath));
        Assert.Equal(InputFileKind.Pdf, files.Single(f => f.RelativePath == "doc.pdf").Kind);
        Assert.All(files.Where(f => f.RelativePath != "doc.pdf"), f => Assert.Equal(InputFileKind.Image, f.Kind));
    }

    [Fact]
    public void Discover_SupportsAllDocumentedImageExtensions()
    {
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff" })
            Touch("img" + ext);

        var files = InputFileDiscovery.Discover(_root, includeSubfolders: false, maxBytes: 1024);

        Assert.Equal(7, files.Count);
        Assert.All(files, f => Assert.Equal(InputFileKind.Image, f.Kind));
    }

    [Fact]
    public void Discover_MarksFilesOver50MbLimitAsOversized()
    {
        const long max = InputFileDiscovery.MaxFileBytes;
        Touch("ok.pdf");
        using (var fs = File.Create(Path.Combine(_root, "big.pdf"))) fs.SetLength(max + 1);

        var files = InputFileDiscovery.Discover(_root, includeSubfolders: false);

        Assert.Equal(50L * 1024 * 1024, max);
        Assert.True(files.Single(f => f.RelativePath == "big.pdf").IsOversized);
        Assert.False(files.Single(f => f.RelativePath == "ok.pdf").IsOversized);
    }

    [Fact]
    public void Discover_MissingDirectory_Throws()
    {
        var missing = Path.Combine(_root, "nope");
        Assert.Throws<DirectoryNotFoundException>(() => InputFileDiscovery.Discover(missing, includeSubfolders: false));
    }

    [Fact]
    public void OutputLayout_Both_CreatesJsonAndMarkdownSubfoldersAndPreservesRelativePath()
    {
        var layout = new OcrOutputLayout(_root, OutputFormat.Both);
        layout.EnsureDirectories();

        Assert.True(Directory.Exists(Path.Combine(_root, "json")));
        Assert.True(Directory.Exists(Path.Combine(_root, "markdown")));
        Assert.Equal(
            Path.Combine(_root, "json", "sub", "doc.json"),
            layout.JsonPathFor("sub/doc.pdf"));
        Assert.Equal(
            Path.Combine(_root, "markdown", "sub", "doc.md"),
            layout.MarkdownPathFor("sub/doc.pdf"));
    }

    [Fact]
    public void OutputLayout_JsonOnly_DoesNotCreateMarkdownFolder()
    {
        var layout = new OcrOutputLayout(_root, OutputFormat.Json);
        layout.EnsureDirectories();

        Assert.True(Directory.Exists(Path.Combine(_root, "json")));
        Assert.False(Directory.Exists(Path.Combine(_root, "markdown")));
    }

    [Fact]
    public void OutputLayout_ImagePath_ReplacesImageExtension()
    {
        var layout = new OcrOutputLayout(_root, OutputFormat.Both);
        layout.EnsureDirectories();

        Assert.Equal(Path.Combine(_root, "json", "sub", "photo.json"), layout.JsonPathFor("sub/photo.png"));
        Assert.Equal(Path.Combine(_root, "markdown", "sub", "photo.md"), layout.MarkdownPathFor("sub/photo.PNG"));
    }

    [Fact]
    public async Task WriteJsonAndMarkdown_CreateParentFoldersAndUtf8WithoutBom()
    {
        var layout = new OcrOutputLayout(_root, OutputFormat.Both);
        var jsonPath = layout.JsonPathFor("nested/doc.pdf");
        var mdPath = layout.MarkdownPathFor("nested/doc.pdf");

        await OcrOutputLayout.WriteTextAsync(jsonPath, "{\"pages\":[]}");
        await OcrOutputLayout.WriteTextAsync(mdPath, "# Halo\n");

        var jsonBytes = await File.ReadAllBytesAsync(jsonPath);
        Assert.Equal((byte)'{', jsonBytes[0]);
        Assert.Equal("{\"pages\":[]}", Encoding.UTF8.GetString(jsonBytes));
        Assert.Equal("# Halo\n", await File.ReadAllTextAsync(mdPath));
    }

    [Fact]
    public async Task PdfInspector_CountsPageObjectsExcludingPagesTree()
    {
        const string pdf = "%PDF-1.7\n1 0 obj << /Type /Pages /Count 3 /Kids [2 0 R 3 0 R] >> endobj\n" +
                           "2 0 obj << /Type /Page /Parent 1 0 R >> endobj\n" +
                           "3 0 obj << /Type/Page >> endobj\n" +
                           "4 0 obj << /Type\n/Page >> endobj\n";

        var count = await PdfInspector.CountPagesAsync(new MemoryStream(Encoding.ASCII.GetBytes(pdf)));

        Assert.Equal(3, count);
    }

    public static IEnumerable<object[]> ChunkSizes => new[]
    {
        new object[] { 1 }, new object[] { 7 }, new object[] { 64 }, new object[] { 4096 },
    };

    [Theory]
    [MemberData(nameof(ChunkSizes))]
    public async Task PdfInspector_HandlesPageMarkerAcrossChunkBoundaries(int chunkSize)
    {
        const string pdf = "%PDF-1.4\n<< /Type /Page >>\nfoo /Type /Pages bar /Type\n/Page\n/Type/Page";
        var stream = new ChunkedReadStream(Encoding.ASCII.GetBytes(pdf), chunkSize);

        var count = await PdfInspector.CountPagesAsync(stream);

        Assert.Equal(3, count);
    }

    [Fact]
    public async Task PdfInspector_NoPageMarkers_ReturnsZero()
    {
        var count = await PdfInspector.CountPagesAsync(new MemoryStream(Encoding.ASCII.GetBytes("not a pdf")));
        Assert.Equal(0, count);
    }

    sealed class ChunkedReadStream : Stream
    {
        readonly byte[] _data;
        readonly int _chunk;
        int _pos;
        public ChunkedReadStream(byte[] data, int chunk) { _data = data; _chunk = chunk; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(Math.Min(count, _chunk), _data.Length - _pos);
            Array.Copy(_data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = Math.Min(Math.Min(buffer.Length, _chunk), _data.Length - _pos);
            _data.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
