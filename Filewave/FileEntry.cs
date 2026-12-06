using System.Globalization;
using Avalonia;
using Avalonia.Media;

namespace Voltrix.Filewave;

/// <summary>One row of the folder listing (bound by both the grid and the details view).</summary>
public sealed class FileEntry : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private Avalonia.Media.Imaging.Bitmap? _thumbnail;
    /// <summary>Preview picture, filled in later by <see cref="Thumbnails"/>.</summary>
    public Avalonia.Media.Imaging.Bitmap? Thumbnail
    {
        get => _thumbnail;
        set
        {
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new(nameof(Thumbnail)));
            PropertyChanged?.Invoke(this, new(nameof(HasThumbnail)));
            PropertyChanged?.Invoke(this, new(nameof(NoThumbnail)));
        }
    }
    /// <summary>Transparent pictures (SVG icons, PNG, ICO...) sit on a light backdrop so dark artwork stays visible.</summary>
    public IBrush ThumbnailBackground => Extension is ".svg" or ".svgz" or ".png" or ".ico" or ".webp" or ".gif" or ".avif" ? LightBackdrop : DarkBackdrop;
    private static readonly IBrush LightBackdrop = new SolidColorBrush(Color.Parse("#D9DCE6"));
    private static readonly IBrush DarkBackdrop = new SolidColorBrush(Color.Parse("#14141B"));
    public bool HasThumbnail => _thumbnail is not null;
    public bool NoThumbnail => _thumbnail is null;

    /// <summary>Global display toggle controlled by Filewave preferences ("Show file extensions").</summary>
    public static bool ShowFileExtensions { get; set; } = true;

    public FileEntry(string fullPath)
    {
        FullPath = fullPath;
        Name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar));
        if (Name.Length == 0) Name = fullPath;
        try
        {
            var info = new FileInfo(fullPath);
            var attributes = info.Attributes;
            IsSymlink = info.LinkTarget is not null;
            IsDirectory = Directory.Exists(fullPath);
            IsHidden = Name.StartsWith('.');
            Modified = IsDirectory ? Directory.GetLastWriteTime(fullPath) : info.LastWriteTime;
            Created = IsDirectory ? Directory.GetCreationTime(fullPath) : info.CreationTime;
            Accessed = IsDirectory ? Directory.GetLastAccessTime(fullPath) : info.LastAccessTime;
            Size = IsDirectory ? -1 : (info.Exists ? info.Length : 0);
            _ = attributes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            IsDirectory = Directory.Exists(fullPath);
        }
        Extension = IsDirectory ? "" : Path.GetExtension(Name).ToLowerInvariant();
        (IconKey, TypeText) = Classify();
    }

    public string FullPath { get; }
    public string Name { get; }
    public string DisplayName
    {
        get
        {
            if (ShowFileExtensions || IsDirectory || string.IsNullOrEmpty(Extension)) return Name;
            var stem = Path.GetFileNameWithoutExtension(Name);
            return stem.Length == 0 ? Name : stem;
        }
    }
    public void NotifyDisplayNameChanged() => PropertyChanged?.Invoke(this, new(nameof(DisplayName)));
    public bool IsDirectory { get; }
    public bool IsHidden { get; }
    public bool IsSymlink { get; }
    public DateTime Modified { get; }
    public DateTime Created { get; }
    public DateTime Accessed { get; }
    public long Size { get; }
    public string Extension { get; }
    public string IconKey { get; }
    public string TypeText { get; }

    public double ItemOpacity => IsHidden ? 0.6 : 1;
    public string SizeText => Size < 0 ? "—" : FormatSize(Size);
    public string ModifiedText => Modified == default ? "" : Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
    public string IconSource => VoltrixIcons.FileIcons.Svg(IconKey);
    public IBrush IconBrush => IsDirectory ? Voltrix.Shared.AccentTheme.Solid() : FileBrush;

    private static readonly IBrush FileBrush = new SolidColorBrush(Color.Parse("#9AA3B8"));

    private (string Icon, string Type) Classify()
    {
        if (IsDirectory) return ("IconFolder", "Folder");
        return Extension switch
        {
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".svg" or ".bmp" or ".ico" or ".avif" => ("IconImage", "Image"),
            ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" or ".opus" => ("IconMusic", "Audio"),
            ".mp4" or ".mkv" or ".webm" or ".mov" or ".avi" => ("IconVideo", "Video"),
            ".xoarx" or ".zip" or ".tar" or ".gz" or ".xz" or ".bz2" or ".7z" or ".rar" or ".zst" => ("IconArchive", "Archive"),
            ".cs" or ".rs" or ".py" or ".js" or ".ts" or ".json" or ".xml" or ".axaml" or ".toml" or ".yaml" or ".yml"
                or ".sh" or ".c" or ".h" or ".cpp" or ".html" or ".css" or ".md" => ("IconCode", "Source or markup"),
            ".pdf" or ".doc" or ".docx" or ".odt" or ".txt" or ".rtf" => ("IconDocument", "Document"),
            "" => ("IconFile", "File"),
            _ => ("IconFile", Extension.TrimStart('.').ToUpperInvariant() + " file")
        };
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{size:0.#} {units[unit]}";
    }
}
