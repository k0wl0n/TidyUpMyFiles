using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Ports SelfMoveTests from the macOS tests (the AI part comes with the AI sorter).</summary>
public sealed class SelfMoveTests : SandboxTest
{
    [Fact]
    public void AFolderIsNeverMovedIntoItself()
    {
        var folder = Path.Combine(Inbox, "Archives");
        MakeFile("old.txt", folder);
        var rule = new Rule("Into itself", new Condition.All([]),
            [new RuleAction.Move(folder, CreateFolders: true, ConflictPolicy.Rename)]);

        var outcome = Run(rule, folder);

        Assert.Equal([ActivityStatus.Skipped], outcome.Records.Select(record => record.Status));
        Assert.Equal("A folder can't be moved, copied or packed into itself", outcome.Records[0].Message);
        Assert.True(File.Exists(Path.Combine(folder, "old.txt")), "nothing moved");
        Assert.False(Directory.Exists(Path.Combine(folder, "Archives")));
    }

    [Fact]
    public void AFolderIsNeverCopiedIntoItself()
    {
        var folder = Path.Combine(Inbox, "Archives");
        MakeFile("old.txt", folder);
        var rule = new Rule("Into itself", new Condition.All([]),
            [new RuleAction.Copy(Path.Combine(folder, "Backup"), CreateFolders: true, ConflictPolicy.Rename)]);

        var outcome = Run(rule, folder);

        Assert.Equal([ActivityStatus.Skipped], outcome.Records.Select(record => record.Status));
        Assert.False(Directory.Exists(Path.Combine(folder, "Backup")));
    }
}
