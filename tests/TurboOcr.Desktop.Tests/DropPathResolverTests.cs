using TurboOcr.Desktop.Views;
using Xunit;

namespace TurboOcr.Desktop.Tests;

public class DropPathResolverTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), $"turbo-ocr-drop-{Guid.NewGuid():N}");

    public DropPathResolverTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void ResolveFolder_DirectoryDrop_ReturnsThatDirectory()
    {
        var folder = Path.Combine(_root, "invoices");
        Directory.CreateDirectory(folder);

        var result = DropPathResolver.ResolveFolder(new[] { folder });

        Assert.Equal(Path.GetFullPath(folder), result);
    }

    [Fact]
    public void ResolveFolder_FileDrop_ReturnsItsContainingDirectory()
    {
        var file = Path.Combine(_root, "doc.pdf");
        File.WriteAllText(file, "x");

        var result = DropPathResolver.ResolveFolder(new[] { file });

        Assert.Equal(Path.GetFullPath(_root), result);
    }

    [Fact]
    public void ResolveFolder_MultiplePaths_PrefersDirectoryOverFile()
    {
        var folder = Path.Combine(_root, "folder");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(_root, "file.pdf");
        File.WriteAllText(file, "x");

        var result = DropPathResolver.ResolveFolder(new[] { file, folder });

        Assert.Equal(Path.GetFullPath(folder), result);
    }

    [Fact]
    public void ResolveFolder_EmptyNullAndMissing_ReturnsNull()
    {
        Assert.Null(DropPathResolver.ResolveFolder(Array.Empty<string?>()));
        Assert.Null(DropPathResolver.ResolveFolder(new string?[] { null, "", "   " }));
        Assert.Null(DropPathResolver.ResolveFolder(new[] { Path.Combine(_root, "does-not-exist") }));
    }
}
