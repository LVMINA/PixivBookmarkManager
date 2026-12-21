namespace PixivBookmarkManager.Core.Entities;

public class AppConfig
{
    public int Id { get; set; } = 1;
    public string PhpSessId { get; set; } = string.Empty;
    public string ProxyUrl { get; set; } = string.Empty;
    public string DownloadRoot { get; set; } = string.Empty;
    public string FolderTemplate { get; set; } = "{UserId}_{UserName}";
    public string FileTemplate { get; set; } = "{IllustId}_p{PageIndex}";
    public string FfmpegPath { get; set; } = "ffmpeg";
    public string UgoiraFormat { get; set; } = "mp4";
    public int DownloadConcurrency { get; set; } = 2;
    public int SyncDelayMinMs { get; set; } = 800;
    public int SyncDelayMaxMs { get; set; } = 1600;
    public int ListenPort { get; set; } = 18765;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
