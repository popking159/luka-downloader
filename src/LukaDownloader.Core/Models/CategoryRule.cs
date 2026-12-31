namespace LukaDownloader.Core.Models;

public class CategoryRule
{
    public string Name { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public List<string> Extensions { get; set; } = [];

    public static List<CategoryRule> CreateDefaults(string baseDownloadFolder)
    {
        return
        [
            new CategoryRule
            {
                Name = "Videos",
                FolderPath = Path.Combine(baseDownloadFolder, "Videos"),
                Extensions = [".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts", ".m3u8", ".mpd"]
            },
            new CategoryRule
            {
                Name = "Music",
                FolderPath = Path.Combine(baseDownloadFolder, "Music"),
                Extensions = [".mp3", ".m4a", ".wav", ".flac", ".ogg", ".opus", ".aac", ".wma"]
            },
            new CategoryRule
            {
                Name = "Compressed",
                FolderPath = Path.Combine(baseDownloadFolder, "Compressed"),
                Extensions = [".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".tgz"]
            },
            new CategoryRule
            {
                Name = "Documents",
                FolderPath = Path.Combine(baseDownloadFolder, "Documents"),
                Extensions = [".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".rtf", ".csv", ".epub", ".md"]
            },
            new CategoryRule
            {
                Name = "Programs",
                FolderPath = Path.Combine(baseDownloadFolder, "Programs"),
                Extensions = [".exe", ".msi", ".msix", ".apk", ".dmg", ".deb", ".rpm", ".appimage", ".bat", ".ps1"]
            },
            new CategoryRule
            {
                Name = "Images",
                FolderPath = Path.Combine(baseDownloadFolder, "Images"),
                Extensions = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".svg", ".ico", ".tiff", ".psd"]
            },
            new CategoryRule
            {
                Name = "Torrents",
                FolderPath = Path.Combine(baseDownloadFolder, "Torrents"),
                Extensions = [".torrent"]
            }
        ];
    }
}
