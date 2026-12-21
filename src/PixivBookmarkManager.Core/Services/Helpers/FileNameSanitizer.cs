using System.Text;

namespace PixivBookmarkManager.Core.Services.Helpers;

public static class FileNameSanitizer
{
    private static readonly HashSet<char> IllegalChars = new(new[]
    {
        '<', '>', ':', '"', '/', '\\', '|', '?', '*'
    });

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string SanitizeSegment(string input, int maxLength = 60, string fallback = "unknown")
    {
        if (maxLength < 1)
        {
            maxLength = 1;
        }

        if (string.IsNullOrWhiteSpace(input))
        {
            return SanitizeFallback(fallback, maxLength);
        }

        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (ch < 32 || IllegalChars.Contains(ch))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        var cleaned = sb.ToString().Trim().TrimEnd('.', ' ');

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return SanitizeFallback(fallback, maxLength);
        }

        // Guard against Windows reserved device names (with or without trailing spaces/extension, e.g. "CON   .txt")
        cleaned = GuardReservedDeviceName(cleaned, maxLength, enforceMaxLength: false);

        cleaned = Truncate(cleaned, maxLength).Trim().TrimEnd('.', ' ');

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return SanitizeFallback(fallback, maxLength);
        }

        // Re-check reserved name after truncation
        cleaned = GuardReservedDeviceName(cleaned, maxLength, enforceMaxLength: true);

        return cleaned;
    }

    private static string GuardReservedDeviceName(string value, int maxLength, bool enforceMaxLength)
    {
        var dotIndex = value.IndexOf('.');
        var rawStem = dotIndex > 0 ? value[..dotIndex] : value;
        var trimmedStem = rawStem.TrimEnd();

        if (!ReservedDeviceNames.Contains(trimmedStem))
        {
            return value;
        }

        var suffix = dotIndex > 0 ? value[dotIndex..] : string.Empty;
        var candidate = trimmedStem + "_" + suffix;

        if (!enforceMaxLength || candidate.Length <= maxLength)
        {
            return candidate;
        }

        if (maxLength > 1)
        {
            return Truncate(trimmedStem, maxLength - 1) + "_";
        }

        return "_";
    }

    private static string SanitizeFallback(string fallback, int maxLength)
    {
        var candidate = string.IsNullOrWhiteSpace(fallback) ? "unknown" : fallback.Trim();
        var sb = new StringBuilder(candidate.Length);
        foreach (var ch in candidate)
        {
            sb.Append(ch < 32 || IllegalChars.Contains(ch) ? '_' : ch);
        }

        var cleaned = Truncate(sb.ToString().Trim().TrimEnd('.', ' '), maxLength);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return "_";
        }

        return GuardReservedDeviceName(cleaned, maxLength, enforceMaxLength: true);
    }

    public static string FormatFolderName(string template, long userId, string userName)
    {
        var effectiveTemplate = string.IsNullOrWhiteSpace(template)
            ? "{UserId}_{UserName}"
            : template;

        var safeName = SanitizeSegment(userName, maxLength: 60, fallback: userId.ToString());
        var formatted = effectiveTemplate
            .Replace("{UserId}", userId.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{UserName}", safeName, StringComparison.OrdinalIgnoreCase);

        return SanitizeSegment(formatted, maxLength: 100, fallback: userId.ToString());
    }

    public static string FormatFileName(
        string template,
        long illustId,
        int pageIndex,
        string title,
        long userId,
        string userName,
        string ext)
    {
        var effectiveTemplate = string.IsNullOrWhiteSpace(template)
            ? "{IllustId}_p{PageIndex}"
            : template;

        var safeTitle = SanitizeSegment(title, maxLength: 60, fallback: illustId.ToString());
        var safeUserName = SanitizeSegment(userName, maxLength: 40, fallback: userId.ToString());

        var formatted = effectiveTemplate
            .Replace("{IllustId}", illustId.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{PageIndex}", pageIndex.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{Title}", safeTitle, StringComparison.OrdinalIgnoreCase)
            .Replace("{UserId}", userId.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{UserName}", safeUserName, StringComparison.OrdinalIgnoreCase);

        var safeFileBase = SanitizeSegment(formatted, maxLength: 120, fallback: $"{illustId}_p{pageIndex}");
        var cleanExt = SanitizeExtension(ext);
        if (string.IsNullOrEmpty(cleanExt))
        {
            return safeFileBase;
        }

        return $"{safeFileBase}.{cleanExt}";
    }

    private static string SanitizeExtension(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext))
        {
            return string.Empty;
        }

        var trimmed = ext.Trim().TrimStart('.');
        var sb = new StringBuilder(trimmed.Length);
        foreach (var ch in trimmed)
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_')
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else if (ch is '?' or '#' or '/' or '\\')
            {
                break;
            }
        }

        return Truncate(sb.ToString(), 16);
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        // Avoid splitting a UTF-16 surrogate pair (e.g. emoji) at the boundary.
        var cutLength = maxLength;
        if (cutLength > 0 && char.IsHighSurrogate(value[cutLength - 1]))
        {
            cutLength--;
        }

        return cutLength > 0 ? value[..cutLength] : string.Empty;
    }
}
