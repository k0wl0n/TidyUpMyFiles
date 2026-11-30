using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Tests;

public sealed class FileTagsTests : SandboxTest
{
    private static bool StreamExists(string path, string stream)
    {
        try
        {
            File.ReadAllBytes($"{path}:{stream}");
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    [Fact]
    public void Tags_RoundTripOnTxtThroughStream()
    {
        var file = MakeFile("notes.txt");
        var modified = new DateTime(2024, 3, 9, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, modified);

        FileTags.Write(file, ["Work", "Taxes 2026"]);

        Assert.Equal(["Work", "Taxes 2026"], FileTags.Read(file));
        Assert.Equal(["Work", "Taxes 2026"], FileFactsReader.Read(file).Tags);
        Assert.True(StreamExists(file, "TidyUpMyFiles.Tags"));
        Assert.Empty(PropertyStore.ReadKeywords(file));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(file));
        Assert.Equal("hello", File.ReadAllText(file));

        FileTags.Write(file, []);
        Assert.Empty(FileTags.Read(file));
        Assert.False(StreamExists(file, "TidyUpMyFiles.Tags"));
    }

    [Fact]
    public void Tags_RoundTripOnJpgThroughKeywords()
    {
        var photo = TestDocuments.WriteJpeg(Path.Combine(Inbox, "holiday.jpg"));
        File.WriteAllText(photo + ":TidyUpMyFiles.Tags", "Stale");

        FileTags.Write(photo, ["Beach", "Family"]);

        Assert.Equal(["Beach", "Family"], PropertyStore.ReadKeywords(photo));
        Assert.Equal(["Beach", "Family"], FileTags.Read(photo));
        Assert.Equal(["Beach", "Family"], FileFactsReader.Read(photo).Tags);
        Assert.False(StreamExists(photo, "TidyUpMyFiles.Tags"), "the stale stream is removed");
    }

    [Fact]
    public void Tags_ReadFromStreamWhenKeywordsAreEmpty()
    {
        var photo = TestDocuments.WriteJpeg(Path.Combine(Inbox, "holiday.jpg"));
        File.WriteAllText(photo + ":TidyUpMyFiles.Tags", "Old\nTags\n");
        Assert.Equal(["Old", "Tags"], FileTags.Read(photo));
    }

    [Fact]
    public void Color_RoundTripsThroughStream()
    {
        var file = MakeFile("report.pdf");
        Assert.Equal(ColorLabel.None, FileTags.ReadColor(file));

        FileTags.WriteColor(file, ColorLabel.Red);
        Assert.Equal(ColorLabel.Red, FileTags.ReadColor(file));
        Assert.Equal(ColorLabel.Red, FileFactsReader.Read(file).ColorLabel);

        FileTags.WriteColor(file, ColorLabel.None);
        Assert.Equal(ColorLabel.None, FileTags.ReadColor(file));
        Assert.False(StreamExists(file, "TidyUpMyFiles.Color"));
    }

    [Fact]
    public void Color_UnreadableValueIsNone()
    {
        var file = MakeFile("report.pdf");
        File.WriteAllText(file + ":TidyUpMyFiles.Color", "purple-ish");
        Assert.Equal(ColorLabel.None, FileTags.ReadColor(file));
        File.WriteAllText(file + ":TidyUpMyFiles.Color", "42");
        Assert.Equal(ColorLabel.None, FileTags.ReadColor(file));
    }

    [Fact]
    public void Tags_AndColorWorkOnFolders()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Inbox, "Projects")).FullName;
        FileTags.Write(folder, ["Work"]);
        FileTags.WriteColor(folder, ColorLabel.Blue);
        Assert.Equal(["Work"], FileTags.Read(folder));
        Assert.Equal(ColorLabel.Blue, FileTags.ReadColor(folder));
    }

    [Fact]
    public void PropertyStore_FailedReadsGiveNothing()
    {
        var missing = Path.Combine(Inbox, "missing.jpg");
        Assert.Empty(PropertyStore.ReadKeywords(missing));
        Assert.Null(PropertyStore.ReadDateTaken(missing));
        Assert.Null(PropertyStore.ReadDateTaken(MakeFile("fake.jpg", contents: "not a jpeg")));
    }
}
