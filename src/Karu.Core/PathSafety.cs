namespace Karu.Core;

/// <summary>Validation de chemins pour éviter traversal / écriture hors racine.</summary>
public static class PathSafety
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string NormalizeDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Chemin de dossier vide.", nameof(path));
        }

        var trimmed = path.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                throw new ArgumentException("Caractère de contrôle interdit dans le chemin.", nameof(path));
            }
        }

        var full = Path.GetFullPath(trimmed);
        if (full.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            throw new ArgumentException("Chemin de dossier invalide.", nameof(path));
        }

        return full;
    }

    public static bool IsUnderRoot(string rootDirectory, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        string root;
        string candidate;
        try
        {
            root = NormalizeForPrefix(ResolveExistingLinkTargets(Path.GetFullPath(rootDirectory)));
            candidate = NormalizeForPrefix(ResolveExistingLinkTargets(Path.GetFullPath(candidatePath)));
        }
        catch
        {
            return false;
        }

        if (string.Equals(root, candidate, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeForPrefix(string fullPath)
    {
        if (fullPath.Length > 3)
        {
            return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return fullPath;
    }

    private static string ResolveExistingLinkTargets(string fullPath)
    {
        if (File.Exists(fullPath))
        {
            var target = File.ResolveLinkTarget(fullPath, returnFinalTarget: true);
            return target is not null ? Path.GetFullPath(target.FullName) : fullPath;
        }

        if (Directory.Exists(fullPath))
        {
            var target = Directory.ResolveLinkTarget(fullPath, returnFinalTarget: true);
            return target is not null ? Path.GetFullPath(target.FullName) : fullPath;
        }

        // Si le chemin final n'existe pas encore, résoudre les liens symboliques sur l'ancêtre existant le plus proche.
        var pending = new Stack<string>();
        var current = fullPath;
        while (!string.IsNullOrEmpty(current) && !Directory.Exists(current) && !File.Exists(current))
        {
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                return fullPath;
            }

            pending.Push(Path.GetFileName(current));
            current = parent;
        }

        if (Directory.Exists(current))
        {
            var target = Directory.ResolveLinkTarget(current, returnFinalTarget: true);
            var resolved = target is not null ? Path.GetFullPath(target.FullName) : current;
            while (pending.Count > 0)
            {
                resolved = Path.Combine(resolved, pending.Pop());
            }

            return Path.GetFullPath(resolved);
        }

        return fullPath;
    }

    public static void EnsureUnderRoot(string rootDirectory, string candidatePath, string paramName = "path")
    {
        if (!IsUnderRoot(rootDirectory, candidatePath))
        {
            throw new UnauthorizedAccessException(
                $"Chemin hors du dossier autorisé ({paramName}).");
        }
    }

    public static string SanitizeFolderName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            trimmed = trimmed.Replace(c, '_');
        }

        trimmed = trimmed.Replace("..", "_", StringComparison.Ordinal);
        trimmed = trimmed.Trim('.', ' ', '\t');
        if (trimmed.Length > 64)
        {
            trimmed = trimmed[..64].TrimEnd('.', ' ');
        }

        var stem = trimmed.Split('.', 2)[0].TrimEnd(' ', '\t');
        if (ReservedNames.Contains(trimmed) || ReservedNames.Contains(stem))
        {
            trimmed = "_" + trimmed;
        }

        return trimmed;
    }

    public static bool IsTrustedGitHubReleaseUrl(string? url, string owner, string repo)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            string.IsNullOrWhiteSpace(owner) ||
            string.IsNullOrWhiteSpace(repo))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var expectedPrefix = $"/{owner}/{repo}/releases";
        var path = uri.AbsolutePath;
        return string.Equals(path, expectedPrefix, StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(expectedPrefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryEnsureWritableDirectory(string path, out string fullPath, out string? error)
    {
        fullPath = "";
        error = null;
        try
        {
            fullPath = NormalizeDirectory(path);
            Directory.CreateDirectory(fullPath);

            var probe = Path.Combine(fullPath, $".karu_write_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = FriendlyIoMessage(ex);
            return false;
        }
    }

    public static string FriendlyIoMessage(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Accès refusé au dossier. Choisis un autre emplacement.",
        DirectoryNotFoundException => "Dossier introuvable. Il a peut-être été supprimé.",
        DriveNotFoundException => "Disque introuvable.",
        PathTooLongException => "Chemin trop long.",
        IOException io when IsDiskFull(io) => "Disque plein. Libère de l'espace puis réessaie.",
        IOException => "Erreur d'écriture disque. Vérifie le dossier et l'espace disponible.",
        ArgumentException => "Chemin invalide.",
        _ => ex.Message
    };

    private static bool IsDiskFull(IOException ex)
    {
        const int errorHandleDiskFull = unchecked((int)0x80070027);
        const int errorDiskFull = unchecked((int)0x80070070);
        return ex.HResult is errorHandleDiskFull or errorDiskFull
               || ex.Message.Contains("disk", StringComparison.OrdinalIgnoreCase)
               || ex.Message.Contains("plein", StringComparison.OrdinalIgnoreCase);
    }
}
