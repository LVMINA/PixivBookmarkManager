namespace PixivBookmarkManager.Core.Entities;

public class DownloadedFile
{
    public long Id { get; set; }
    public long IllustId { get; set; }
    public Illust Illust { get; set; } = null!;

    public int PageIndex { get; set; }
    public string RelativePath { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public DateTime DownloadedAt { get; set; }
}
