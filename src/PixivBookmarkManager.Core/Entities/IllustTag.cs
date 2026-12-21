namespace PixivBookmarkManager.Core.Entities;

public class IllustTag
{
    public long IllustId { get; set; }
    public Illust Illust { get; set; } = null!;

    public int TagId { get; set; }
    public Tag Tag { get; set; } = null!;
}
