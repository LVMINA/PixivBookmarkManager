namespace PixivBookmarkManager.Core.Entities;

public class Artist
{
    public long UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string? FolderName { get; set; }
    public DateTime UpdatedAt { get; set; }

    public ICollection<Illust> Illusts { get; set; } = new List<Illust>();
}
