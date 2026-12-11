using PdfDesk.Opening;
using Xunit;

namespace PdfDesk.Core.Tests;

public sealed class CommandLineFileTests : IDisposable
{
    private readonly string _root;

    public CommandLineFileTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "PdfDesk-arg-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best effort: a leftover temp folder must not fail the test.
        }
    }

    private string CreatePdf(string name)
    {
        string path = Path.Combine(_root, name);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(path, new byte[] { 0x25, 0x50, 0x44, 0x46 });
        return path;
    }

    [Fact]
    public void FindsQuotedPathWithSpaces()
    {
        string path = CreatePdf(Path.Combine("FW notes", "FW Release Note - P0.0.B.pdf"));

        Assert.Equal(path, CommandLineFile.FindPdfPath($"\"{path}\""));
    }

    [Fact]
    public void FindsUnquotedPathWithSpaces()
    {
        string path = CreatePdf(Path.Combine("FW notes", "Release Note.pdf"));

        Assert.Equal(path, CommandLineFile.FindPdfPath(path));
    }

    [Fact]
    public void FindsQuotedPathAfterOtherArguments()
    {
        string path = CreatePdf(Path.Combine("中文 目录", "FW Release Note.pdf"));

        Assert.Equal(path, CommandLineFile.FindPdfPath($"PdfDesk.exe --restore \"{path}\""));
    }

    [Fact]
    public void IgnoresMissingFiles()
    {
        Assert.Null(CommandLineFile.FindPdfPath($"\"{Path.Combine(_root, "missing.pdf")}\""));
    }

    [Fact]
    public void MatchesPdfExtensionCaseInsensitively()
    {
        string path = CreatePdf("Release.PDF");

        Assert.Equal(path, CommandLineFile.FindPdfPath($"\"{path}\""));
    }

    [Fact]
    public void SkipsNonPdfArguments()
    {
        Assert.Null(CommandLineFile.FindPdfPath("PdfDesk.exe --restore --diagnostics"));
        Assert.Null(CommandLineFile.FindPdfPath(string.Empty));
        Assert.Null(CommandLineFile.FindPdfPath((string?)null));
    }

    [Fact]
    public void SplitArgumentsOverloadSkipsProgramName()
    {
        string path = CreatePdf(Path.Combine("a b", "x.pdf"));
        string[] arguments = ["C:\\Apps\\PdfDesk.exe", "--restore", path];

        Assert.Equal(path, CommandLineFile.FindPdfPath(arguments.Skip(1)));
    }

    [Fact]
    public void LeadingQuoteKeepsTheSpacedPathTogether()
    {
        string path = CreatePdf(Path.Combine("FW notes", "Release Note.pdf"));

        Assert.Equal(path, CommandLineFile.FindPdfPath($"\"{path}"));
    }
}
