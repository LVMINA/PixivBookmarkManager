using PixivBookmarkManager.Core.Services.Helpers;
using Xunit;

namespace PixivBookmarkManager.Core.Tests;

public class ArtistFolderResolverTests : IDisposable
{
    private readonly string _tempRoot;

    public ArtistFolderResolverTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"pbm_resolver_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ResolveFolderName_ReusesRecordedFolderWhenExists()
    {
        var recorded = "12345_CustomRecorded";
        Directory.CreateDirectory(Path.Combine(_tempRoot, recorded));

        var resolved = ArtistFolderResolver.ResolveFolderName(
            _tempRoot,
            userId: 12345,
            userName: "NewName",
            recordedFolderName: recorded,
            folderTemplate: "{UserId}_{UserName}");

        Assert.Equal(recorded, resolved);
    }

    [Fact]
    public void ResolveFolderName_ReusesExistingPrefixFolderWhenArtistRenamed()
    {
        var oldFolder = "67890_OldName";
        Directory.CreateDirectory(Path.Combine(_tempRoot, oldFolder));

        var resolved = ArtistFolderResolver.ResolveFolderName(
            _tempRoot,
            userId: 67890,
            userName: "NewName",
            recordedFolderName: null,
            folderTemplate: "{UserId}_{UserName}");

        Assert.Equal(oldFolder, resolved);
    }

    [Fact]
    public void ResolveFolderName_ReusesExactUserIdFolder()
    {
        Directory.CreateDirectory(Path.Combine(_tempRoot, "555"));

        var resolved = ArtistFolderResolver.ResolveFolderName(
            _tempRoot,
            userId: 555,
            userName: "SomeArtist",
            recordedFolderName: null,
            folderTemplate: "{UserId}_{UserName}");

        Assert.Equal("555", resolved);
    }

    [Fact]
    public void ResolveFolderName_DoesNotConfuseSimilarUserIdPrefix()
    {
        Directory.CreateDirectory(Path.Combine(_tempRoot, "1234_OtherArtist"));

        var resolved = ArtistFolderResolver.ResolveFolderName(
            _tempRoot,
            userId: 123,
            userName: "RealArtist",
            recordedFolderName: null,
            folderTemplate: "{UserId}_{UserName}");

        Assert.Equal("123_RealArtist", resolved);
    }

    [Fact]
    public void ResolveFolderName_CreatesFormattedNameWhenAbsent()
    {
        var resolved = ArtistFolderResolver.ResolveFolderName(
            _tempRoot,
            userId: 9999,
            userName: "Fresh:Artist",
            recordedFolderName: "9999_DeletedRecorded",
            folderTemplate: "{UserId}_{UserName}");

        Assert.Equal("9999_Fresh_Artist", resolved);
    }

    [Fact]
    public void ResolveFolderName_RejectsPathTraversalInRecordedFolderName()
    {
        var resolved = ArtistFolderResolver.ResolveFolderName(
            _tempRoot,
            userId: 777,
            userName: "SafeArtist",
            recordedFolderName: "..\\escape",
            folderTemplate: "{UserId}_{UserName}");

        Assert.Equal("777_SafeArtist", resolved);
    }

    [Fact]
    public void ResolveFolderName_MatchesSuffixTemplateAndSortsDeterministically()
    {
        Directory.CreateDirectory(Path.Combine(_tempRoot, "PainterName_4242"));
        var resolvedSuffix = ArtistFolderResolver.ResolveFolderName(
            _tempRoot,
            userId: 4242,
            userName: "NewName",
            recordedFolderName: null,
            folderTemplate: "{UserName}_{UserId}");
        Assert.Equal("PainterName_4242", resolvedSuffix);

        Directory.CreateDirectory(Path.Combine(_tempRoot, "888_Zeta"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "888_Alpha"));
        var resolvedSorted = ArtistFolderResolver.ResolveFolderName(
            _tempRoot,
            userId: 888,
            userName: "Other",
            recordedFolderName: null,
            folderTemplate: "{UserId}_{UserName}");
        Assert.Equal("888_Alpha", resolvedSorted);
    }
}
