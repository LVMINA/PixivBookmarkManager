namespace PixivBookmarkManager.Core.Entities;

public class Illust
{
    public long IllustId { get; set; }
    public long UserId { get; set; }
    public Artist Artist { get; set; } = null!;

    public string Title { get; set; } = string.Empty;
    public int IllustType { get; set; } // 0=illust, 1=manga, 2=ugoira
    public int PageCount { get; set; } = 1;
    public int XRestrict { get; set; } // 0=all, 1=R18, 2=R18G
    public string Visibility { get; set; } = "show"; // "show" | "hide"
    public long BookmarkId { get; set; }
    public string ThumbUrl { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public bool IsAvailable { get; set; } = true;
    public bool IsDownloaded { get; set; }
    public DateTime CreateDate { get; set; }
    public DateTime SyncedAt { get; set; }

    public ICollection<IllustTag> IllustTags { get; set; } = new List<IllustTag>();
    public ICollection<DownloadedFile> DownloadedFiles { get; set; } = new List<DownloadedFile>();
}
