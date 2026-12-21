namespace PixivBookmarkManager.Core.Services.Helpers;

public static class ArtistFolderResolver
{
    public static string ResolveFolderName(
        string downloadRoot,
        long userId,
        string userName,
        string? recordedFolderName,
        string folderTemplate)
    {
        if (!string.IsNullOrWhiteSpace(downloadRoot))
        {
            var rootFull = Path.GetFullPath(downloadRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;

            // 1. Reuse recorded folder if it is a safe single directory segment and still exists on disk.
            if (IsSafeSingleFolderSegment(recordedFolderName))
            {
                var recordedPath = Path.GetFullPath(Path.Combine(downloadRoot, recordedFolderName!));
                if (recordedPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(recordedPath))
                {
                    return recordedFolderName!;
                }
            }

            // 2. Scan top-level directories deterministically for "{userId}", "{userId}_*", "*_{userId}", or "*_{userId}_*".
            if (Directory.Exists(downloadRoot))
            {
                var idStr = userId.ToString();
                var prefix = idStr + "_";
                var suffix = "_" + idStr;
                var infix = "_" + idStr + "_";

                var matchingDirs = Directory.EnumerateDirectories(downloadRoot)
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrEmpty(name))
                    .Cast<string>()
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var exactMatch = matchingDirs.FirstOrDefault(
                    name => string.Equals(name, idStr, StringComparison.OrdinalIgnoreCase));
                if (exactMatch is not null)
                {
                    return exactMatch;
                }

                var prefixMatch = matchingDirs.FirstOrDefault(
                    name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (prefixMatch is not null)
                {
                    return prefixMatch;
                }

                var suffixMatch = matchingDirs.FirstOrDefault(
                    name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
                if (suffixMatch is not null)
                {
                    return suffixMatch;
                }

                var infixMatch = matchingDirs.FirstOrDefault(
                    name => name.Contains(infix, StringComparison.OrdinalIgnoreCase));
                if (infixMatch is not null)
                {
                    return infixMatch;
                }
            }
        }

        // 3. Fall back to template formatting.
        return FileNameSanitizer.FormatFolderName(folderTemplate, userId, userName);
    }

    private static bool IsSafeSingleFolderSegment(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (name is "." or ".." ||
            name.Contains(Path.DirectorySeparatorChar) ||
            name.Contains(Path.AltDirectorySeparatorChar) ||
            name.Contains("..", StringComparison.Ordinal) ||
            Path.IsPathRooted(name))
        {
            return false;
        }

        return true;
    }
}
