namespace PixivBookmarkManager.Core.Entities;

public class Tag
{
    public int TagId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? NameZh { get; set; }
    public string? NameEn { get; set; }
    public string SearchText { get; set; } = string.Empty;

    public ICollection<IllustTag> IllustTags { get; set; } = new List<IllustTag>();
}
