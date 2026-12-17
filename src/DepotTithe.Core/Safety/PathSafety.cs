namespace DepotTithe.Core.Safety;

public static class PathSafety
{
    private static readonly char[] InvalidSegmentChars =
        Path.GetInvalidFileNameChars()
            .Where(c => c != Path.DirectorySeparatorChar && c != Path.AltDirectorySeparatorChar)
            .ToArray();

    public static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);

        if (!string.IsNullOrEmpty(root) && string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
        {
            return fullPath;
        }

        return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool IsPathWithinRoot(string candidatePath, string rootPath, bool allowEqual = false)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootPath))
        {
            return false;
        }

        string normalizedCandidate;
        string normalizedRoot;
        try
        {
            normalizedCandidate = NormalizePath(candidatePath);
            normalizedRoot = NormalizePath(rootPath);
        }
        catch (Exception)
        {
            return false;
        }

        if (string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return allowEqual;
        }

        string rootWithSeparator = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;

        return normalizedCandidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryResolveSafeRelativeSubpath(
        string rootPath,
        string? untrustedRelativePath,
        out string resolvedPath,
        out string? rejectionReason)
    {
        resolvedPath = string.Empty;
        rejectionReason = null;

        if (string.IsNullOrWhiteSpace(rootPath))
        {
            rejectionReason = "Root path is empty.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(untrustedRelativePath))
        {
            rejectionReason = "Relative path is empty.";
            return false;
        }

        string trimmed = untrustedRelativePath.Trim();
        if (trimmed.Contains('\0'))
        {
            rejectionReason = "Path contains null character.";
            return false;
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.StartsWith(@"\", StringComparison.Ordinal) ||
            trimmed.StartsWith("/", StringComparison.Ordinal))
        {
            rejectionReason = "Path must be relative, not rooted or UNC.";
            return false;
        }

        if (trimmed.Length >= 2 && trimmed[1] == ':')
        {
            rejectionReason = "Path must not contain a drive qualifier.";
            return false;
        }

        if (Path.IsPathRooted(trimmed))
        {
            rejectionReason = "Path must be relative.";
            return false;
        }

        string[] segments = trimmed.Split(['\\', '/'], StringSplitOptions.None);
        if (segments.Length == 0)
        {
            rejectionReason = "Path contains no segments.";
            return false;
        }

        foreach (string segment in segments)
        {
            if (string.IsNullOrEmpty(segment))
            {
                rejectionReason = "Path contains empty segments or trailing separators.";
                return false;
            }

            if (segment is "." or "..")
            {
                rejectionReason = "Path contains directory traversal segments.";
                return false;
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                rejectionReason = $"Path segment '{segment}' ends with a trailing dot or space.";
                return false;
            }

            if (segment.IndexOfAny(InvalidSegmentChars) >= 0)
            {
                rejectionReason = $"Path segment '{segment}' contains invalid filename characters.";
                return false;
            }

            foreach (char ch in segment)
            {
                if (char.IsControl(ch))
                {
                    rejectionReason = $"Path segment '{segment}' contains control characters.";
                    return false;
                }
            }
        }

        try
        {
            string normalizedRoot = NormalizePath(rootPath);
            string combined = Path.Combine([normalizedRoot, .. segments]);
            string normalizedCandidate = NormalizePath(combined);

            if (!IsPathWithinRoot(normalizedCandidate, normalizedRoot, allowEqual: false))
            {
                rejectionReason = "Resolved path escapes the expected root directory.";
                return false;
            }

            resolvedPath = normalizedCandidate;
            return true;
        }
        catch (Exception ex)
        {
            rejectionReason = $"Path normalization failed: {ex.Message}";
            return false;
        }
    }

    public static bool TryValidateDisposableTestRoot(
        string candidateRoot,
        IEnumerable<string>? protectedRoots,
        out string normalizedRoot,
        out string? rejectionReason)
    {
        normalizedRoot = string.Empty;
        rejectionReason = null;

        if (string.IsNullOrWhiteSpace(candidateRoot))
        {
            rejectionReason = "Disposable test root cannot be empty.";
            return false;
        }

        try
        {
            normalizedRoot = NormalizePath(candidateRoot);
        }
        catch (Exception ex)
        {
            rejectionReason = $"Invalid path: {ex.Message}";
            return false;
        }

        string? volumeRoot = Path.GetPathRoot(normalizedRoot);
        if (string.IsNullOrEmpty(volumeRoot) ||
            string.Equals(normalizedRoot, volumeRoot, StringComparison.OrdinalIgnoreCase))
        {
            rejectionReason = "Refusing to use a drive or volume root as a disposable test directory.";
            return false;
        }

        if (normalizedRoot.Contains("steamapps", StringComparison.OrdinalIgnoreCase))
        {
            rejectionReason = "Refusing to run mutating test operations inside a path containing 'steamapps'.";
            return false;
        }

        string?[] systemProtected =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ];

        foreach (string? sysPath in systemProtected)
        {
            if (string.IsNullOrWhiteSpace(sysPath))
            {
                continue;
            }

            string normalizedSys = NormalizePath(sysPath);
            if (string.Equals(normalizedRoot, normalizedSys, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = $"Refusing to use protected system or profile root '{normalizedSys}'.";
                return false;
            }

            bool isUserProfile = string.Equals(
                normalizedSys,
                NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                StringComparison.OrdinalIgnoreCase);

            // Allow %TEMP% inside UserProfile, but block Windows/ProgramFiles subtrees outright.
            if (!isUserProfile && IsPathWithinRoot(normalizedRoot, normalizedSys, allowEqual: true))
            {
                rejectionReason = $"Refusing to run mutating test operations under protected directory '{normalizedSys}'.";
                return false;
            }
        }

        if (protectedRoots is not null)
        {
            foreach (string protectedRoot in protectedRoots)
            {
                if (string.IsNullOrWhiteSpace(protectedRoot))
                {
                    continue;
                }

                if (IsPathWithinRoot(normalizedRoot, protectedRoot, allowEqual: true) ||
                    IsPathWithinRoot(protectedRoot, normalizedRoot, allowEqual: true))
                {
                    rejectionReason = $"Refusing to run mutating test operations overlapping protected root '{protectedRoot}'.";
                    return false;
                }
            }
        }

        return true;
    }
}
