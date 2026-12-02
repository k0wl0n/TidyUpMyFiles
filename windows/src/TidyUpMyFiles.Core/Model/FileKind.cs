namespace TidyUpMyFiles.Core.Model;

public enum FileKind
{
    Image, Pdf, Archive, Installer, Document, Spreadsheet, Presentation, Code, Ebook, Font, Video, Audio, Folder, Other,
}

public static class FileKinds
{
    private static readonly (FileKind Kind, HashSet<string> Extensions)[] ExtensionsByKind =
    [
        (FileKind.Pdf, ["pdf"]),
        (FileKind.Image, ["png", "jpg", "jpeg", "gif", "heic", "heif", "tif", "tiff", "bmp", "webp", "svg",
                          "avif", "ico", "psd", "raw", "cr2", "cr3", "nef", "arw", "dng"]),
        (FileKind.Archive, ["zip", "tar", "gz", "tgz", "bz2", "tbz", "xz", "txz", "7z", "rar", "zst", "lz", "lzma"]),
        (FileKind.Installer, ["dmg", "pkg", "mpkg", "exe", "msi", "msix", "appx", "appinstaller"]),
        (FileKind.Video, ["mp4", "mov", "m4v", "avi", "mkv", "webm", "wmv", "flv", "mpg", "mpeg", "3gp"]),
        (FileKind.Audio, ["mp3", "m4a", "aac", "wav", "flac", "aif", "aiff", "ogg", "opus", "wma", "caf"]),
        (FileKind.Document, ["doc", "docx", "pages", "txt", "rtf", "rtfd", "md", "odt", "tex", "dotx"]),
        (FileKind.Spreadsheet, ["xls", "xlsx", "xlsm", "numbers", "csv", "tsv", "ods"]),
        (FileKind.Presentation, ["ppt", "pptx", "key", "odp"]),
        (FileKind.Code, ["json", "xml", "yaml", "yml", "toml", "ini", "sql", "log", "py", "js", "ts", "tsx", "jsx", "html", "htm",
                         "css", "swift", "java", "kt", "c", "h", "cpp", "hpp", "cs", "go", "rs", "rb", "php", "sh", "zsh",
                         "ipynb", "r", "lua", "pl", "graphql", "proto", "env"]),
        (FileKind.Ebook, ["epub", "mobi", "azw", "azw3", "fb2"]),
        (FileKind.Font, ["ttf", "otf", "woff", "woff2", "ttc"]),
    ];

    /// <summary>Words people use for each kind, for labels.</summary>
    public static string Title(this FileKind kind) => kind switch
    {
        FileKind.Pdf => "PDF",
        FileKind.Document => "Word & text",
        FileKind.Code => "Code & data",
        FileKind.Ebook => "E-book",
        _ => kind.ToString(),
    };

    public static FileKind Classify(string fileName, bool isDirectory)
    {
        var extension = ExtensionOf(fileName);
        if (isDirectory)
        {
            // Packages such as .rtfd or .pages bundles still count as their document kind.
            return KindForExtension(extension) ?? FileKind.Folder;
        }
        return KindForExtension(extension) ?? FileKind.Other;
    }

    private static FileKind? KindForExtension(string extension)
    {
        if (extension.Length == 0)
        {
            return null;
        }
        foreach (var (kind, extensions) in ExtensionsByKind)
        {
            if (extensions.Contains(extension))
            {
                return kind;
            }
        }
        return null;
    }

    // A leading dot (".bashrc") or a trailing dot is not an extension.
    private static string ExtensionOf(string fileName)
    {
        var dot = fileName.LastIndexOf('.');
        return dot <= 0 || dot == fileName.Length - 1 ? "" : fileName[(dot + 1)..].ToLowerInvariant();
    }
}
