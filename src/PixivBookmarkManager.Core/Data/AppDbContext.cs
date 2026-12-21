using Microsoft.EntityFrameworkCore;
using PixivBookmarkManager.Core.Entities;

namespace PixivBookmarkManager.Core.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<Artist> Artists => Set<Artist>();
    public DbSet<Illust> Illusts => Set<Illust>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<IllustTag> IllustTags => Set<IllustTag>();
    public DbSet<DownloadedFile> DownloadedFiles => Set<DownloadedFile>();
    public DbSet<AppConfig> AppConfigs => Set<AppConfig>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Artist>(entity =>
        {
            entity.HasKey(a => a.UserId);
            entity.Property(a => a.UserId).ValueGeneratedNever();
            entity.Property(a => a.UserName).IsRequired().HasMaxLength(200);
            entity.Property(a => a.FolderName).HasMaxLength(260);
        });

        modelBuilder.Entity<Illust>(entity =>
        {
            entity.HasKey(i => i.IllustId);
            entity.Property(i => i.IllustId).ValueGeneratedNever();
            entity.Property(i => i.Title).IsRequired().HasMaxLength(500);
            entity.Property(i => i.Visibility).IsRequired().HasMaxLength(16);
            entity.Property(i => i.ThumbUrl).IsRequired().HasMaxLength(1000);

            entity.HasOne(i => i.Artist)
                .WithMany(a => a.Illusts)
                .HasForeignKey(i => i.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(i => new { i.Visibility, i.XRestrict, i.IsDownloaded, i.UserId });
            entity.HasIndex(i => i.BookmarkId);
        });

        modelBuilder.Entity<Tag>(entity =>
        {
            entity.HasKey(t => t.TagId);
            entity.Property(t => t.Name).IsRequired().HasMaxLength(200);
            entity.Property(t => t.NameZh).HasMaxLength(200);
            entity.Property(t => t.NameEn).HasMaxLength(200);
            entity.Property(t => t.SearchText).IsRequired().HasMaxLength(650);

            entity.HasIndex(t => t.Name).IsUnique();
        });

        modelBuilder.Entity<IllustTag>(entity =>
        {
            entity.HasKey(it => new { it.IllustId, it.TagId });

            entity.HasOne(it => it.Illust)
                .WithMany(i => i.IllustTags)
                .HasForeignKey(it => it.IllustId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(it => it.Tag)
                .WithMany(t => t.IllustTags)
                .HasForeignKey(it => it.TagId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(it => new { it.TagId, it.IllustId });
        });

        modelBuilder.Entity<DownloadedFile>(entity =>
        {
            entity.HasKey(f => f.Id);
            entity.Property(f => f.RelativePath).IsRequired().HasMaxLength(1000);

            entity.HasOne(f => f.Illust)
                .WithMany(i => i.DownloadedFiles)
                .HasForeignKey(f => f.IllustId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(f => new { f.IllustId, f.PageIndex });
        });

        modelBuilder.Entity<AppConfig>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).ValueGeneratedNever();
            entity.Property(c => c.PhpSessId).IsRequired();
            entity.Property(c => c.ProxyUrl).IsRequired();
            entity.Property(c => c.DownloadRoot).IsRequired();
            entity.Property(c => c.FolderTemplate).IsRequired();
            entity.Property(c => c.FileTemplate).IsRequired();
            entity.Property(c => c.FfmpegPath).IsRequired();
            entity.Property(c => c.UgoiraFormat).IsRequired();
        });
    }
}
