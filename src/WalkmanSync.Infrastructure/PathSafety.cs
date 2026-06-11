namespace WalkmanSync.Infrastructure;

internal static class PathSafety
{
    public static string SafeSegment(string value, int maxLength = 100)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var result = new string(value
            .Select(character => invalid.Contains(character) || char.IsControl(character) ? '_' : character)
            .ToArray())
            .Trim()
            .TrimEnd('.');
        if (string.IsNullOrWhiteSpace(result))
        {
            result = "_";
        }

        return result.Length <= maxLength ? result : result[..maxLength].TrimEnd();
    }

    public static string CombineUnderRoot(string root, string relativePath)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Resolved path escapes the selected storage root.");
        }

        return fullPath;
    }
}
