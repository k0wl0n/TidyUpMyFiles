using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Tests;

public sealed class ContentFactsTests : SandboxTest
{
    [Fact]
    public void Contents_ReadsDocxPdfRtfTxt()
    {
        var docx = TestDocuments.WriteDocx(Path.Combine(Inbox, "letter.docx"), "Dear client,", "please pay invoice 42.");
        var pdf = TestDocuments.WritePdf(Path.Combine(Inbox, "bill.pdf"), "invoice 42");
        var rtf = TestDocuments.WriteRtf(Path.Combine(Inbox, "contract.rtf"),
            @"{\rtf1\ansi\deff0{\fonttbl{\f0\fswiss Helvetica;}}{\colortbl;\red255\green0\blue0;}" +
            @"{\*\generator Test;}\f0\pard Contract for an \b invoice\b0\par Caf\'e9 \u8364? 5\par}");
        var txt = MakeFile("notes.txt", contents: "Please pay INVOICE 42 by Friday");

        var docxText = ContentReader.Text(docx);
        Assert.NotNull(docxText);
        Assert.Contains("Dear client,", docxText, StringComparison.Ordinal);
        Assert.Contains("please pay invoice 42.", docxText, StringComparison.Ordinal);
        Assert.DoesNotContain("<w:", docxText, StringComparison.Ordinal);

        Assert.Contains("invoice 42", ContentReader.Text(pdf), StringComparison.Ordinal);

        var rtfText = ContentReader.Text(rtf);
        Assert.NotNull(rtfText);
        Assert.Contains("Contract for an invoice", rtfText, StringComparison.Ordinal);
        Assert.Contains("Café € 5", rtfText, StringComparison.Ordinal);
        Assert.DoesNotContain("Helvetica", rtfText, StringComparison.Ordinal);
        Assert.DoesNotContain("Test;", rtfText, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\", rtfText, StringComparison.Ordinal);

        Assert.Equal("Please pay INVOICE 42 by Friday", ContentReader.Text(txt));
    }

    [Fact]
    public void Contents_CodeAndDataFilesAreText_OthersAreNot()
    {
        Assert.Equal("{\"a\": 1}", ContentReader.Text(MakeFile("data.json", contents: "{\"a\": 1}")));
        Assert.Equal("print(1)", ContentReader.Text(MakeFile("script.py", contents: "print(1)")));
        Assert.Equal("a,b", ContentReader.Text(MakeFile("table.csv", contents: "a,b")));
        Assert.Null(ContentReader.Text(MakeFile("song.mp3", contents: "invoice")));
        Assert.Null(ContentReader.Text(MakeFile("unknown.xyz", contents: "invoice")));
        Assert.Null(ContentReader.Text(MakeFile("noextension", contents: "invoice")));
    }

    [Fact]
    public void Contents_BrokenDocumentsGiveNull()
    {
        Assert.Null(ContentReader.Text(MakeFile("broken.pdf", contents: "not a pdf")));
        Assert.Null(ContentReader.Text(MakeFile("broken.docx", contents: "not a zip")));
        Assert.Null(ContentReader.Text(Path.Combine(Inbox, "missing.txt")));
    }

    [Fact]
    public void Contents_PlainTextIsBoundedToTheFirstMegabyte()
    {
        var big = MakeFile("big.log", contents: new string('a', 1_200_000));
        Assert.Equal(1_000_000, ContentReader.Text(big)?.Length);
    }

    [Fact]
    public void Contents_ReadsUtf16TextWithAByteOrderMark()
    {
        var path = Path.Combine(Inbox, "unicode.txt");
        File.WriteAllText(path, "Rechnung über 42 €", System.Text.Encoding.Unicode);
        Assert.Equal("Rechnung über 42 €", ContentReader.Text(path));
    }

    // Port of testDuplicatesKeepTheEarliestAsOriginal.
    [Fact]
    public void Duplicates_KeepTheEarliestAsOriginal()
    {
        var original = MakeFile("photo.jpg", contents: "same bytes");
        var copy = MakeFile("photo copy.jpg", contents: "same bytes");
        var other = MakeFile("other.jpg", contents: "different");
        var emptyA = MakeFile("empty-a.txt", contents: "");
        var emptyB = MakeFile("empty-b.txt", contents: "");
        File.SetCreationTimeUtc(original, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetCreationTimeUtc(copy, new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        var index = new DuplicateIndex(Directory.EnumerateFileSystemEntries(Inbox));

        Assert.Equal(original, index.OriginalFor(copy));
        Assert.Null(index.OriginalFor(original));
        Assert.Null(index.OriginalFor(other));
        Assert.Null(index.OriginalFor(emptyA));
        Assert.Null(index.OriginalFor(emptyB));
    }

    [Fact]
    public void Duplicates_SameDateFallsBackToNameOrder()
    {
        var a = MakeFile("a.txt", contents: "twin");
        var b = MakeFile("b.txt", contents: "twin");
        var date = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(a, date);
        File.SetCreationTimeUtc(b, date);
        Directory.CreateDirectory(Path.Combine(Inbox, "Folder"));

        var index = new DuplicateIndex([b, a, Path.Combine(Inbox, "Folder")]);
        Assert.Equal(a, index.OriginalFor(b));
        Assert.Null(index.OriginalFor(a));
        Assert.Null(index.OriginalFor(Path.Combine(Inbox, "Folder")));
    }

    [Fact]
    public void Duplicates_SameSizeDifferentContentAreNotDuplicates()
    {
        var a = MakeFile("a.txt", contents: "abcd");
        var b = MakeFile("b.txt", contents: "wxyz");
        var index = new DuplicateIndex([a, b]);
        Assert.Null(index.OriginalFor(a));
        Assert.Null(index.OriginalFor(b));
    }

    [Fact]
    public void Contents_HugeDocxTextIsBoundedAndNeverThrows()
    {
        var path = Path.Combine(Inbox, "bomb.docx");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("word/document.xml", System.IO.Compression.CompressionLevel.SmallestSize);
            using var writer = new StreamWriter(entry.Open());
            writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>");
            var chunk = new string('a', 1_000_000);
            for (var index = 0; index < 50; index++)
            {
                writer.Write(chunk);
            }
            writer.Write("</w:t></w:r></w:p></w:body></w:document>");
        }
        Assert.True(new FileInfo(path).Length < 1_000_000, "the test file stays small on disk");

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var text = ContentReader.Text(path);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Assert.NotNull(text);
        Assert.True(text.Length <= ContentReader.MaxCharacters, $"got {text.Length} characters");
        Assert.True(allocated < 20_000_000, $"reading allocated {allocated:N0} bytes; the whole text node was loaded");
        Assert.StartsWith("aaaa", text, StringComparison.Ordinal);
    }
}
