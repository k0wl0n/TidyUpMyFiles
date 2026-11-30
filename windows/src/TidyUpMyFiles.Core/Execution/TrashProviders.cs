using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Execution;

/// <summary>Moves items to the Recycle Bin and says where they ended up. Swappable so tests never touch the real one.</summary>
public interface ITrashProvider
{
    /// <summary>Returns where the item went. Throws (and leaves the item alone) when it can't be recycled.</summary>
    string Trash(string path);
}

/// <summary>The real Recycle Bin. Never deletes: a drive without a Recycle Bin gives <see cref="NoRecycleBinException"/>.</summary>
public sealed class SystemTrash : ITrashProvider
{
    public string Trash(string path) => RecycleBin.Recycle(path);
}

/// <summary>A Recycle Bin that is just a folder (demo mode): items are moved in with a free name and can be moved back.</summary>
public sealed class FolderTrash(string folder) : ITrashProvider
{
    public string Folder { get; } = folder;

    public string Trash(string path)
    {
        Directory.CreateDirectory(Folder);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var destination = Path.Combine(Folder, name);
        for (var counter = 2; File.Exists(destination) || Directory.Exists(destination); counter++)
        {
            destination = Path.Combine(Folder, PathTools.Numbered(name, counter));
        }

        if (Directory.Exists(path))
        {
            Directory.Move(path, destination);
        }
        else
        {
            File.Move(path, destination);
        }

        return destination;
    }
}

public interface IFileOpener
{
    void Open(string path);
}
