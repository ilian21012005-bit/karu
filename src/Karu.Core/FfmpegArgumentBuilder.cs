using System.Globalization;

namespace Karu.Core;

public static class FfmpegArgumentBuilder
{
    public static IReadOnlyList<string> BuildCaptureArgumentList(string segmentDirectory, int outputIndex = 0, int fps = 60)
    {
        var dir = PathSafety.NormalizeDirectory(segmentDirectory);
        var safeIdx = Math.Clamp(outputIndex, 0, 16);
        var safeFps = Math.Clamp(fps, 15, 240);
        var pattern = Path.Combine(dir, "seg_%05d.ts");
        EnsureValidFilePath(pattern, nameof(segmentDirectory));

        return
        [
            "-hide_banner",
            "-loglevel", "warning",
            "-fflags", "+genpts",
            "-f", "lavfi",
            "-i", $"ddagrab=output_idx={safeIdx}:framerate={safeFps}",
            "-f", "s16le",
            "-ar", "48000",
            "-ac", "2",
            "-i", "pipe:0",
            "-map", "0:v:0",
            "-map", "1:a:0",
            "-c:v", "h264_nvenc",
            "-preset", "p1",
            "-tune", "ll",
            "-rc", "constqp",
            "-qp", "28",
            "-bf", "0",
            "-g", "30",
            "-c:a", "aac",
            "-b:a", "160k",
            "-ar", "48000",
            "-ac", "2",
            "-f", "segment",
            "-segment_time", SegmentRetention.SegmentSeconds.ToString(CultureInfo.InvariantCulture),
            "-reset_timestamps", "1",
            "-segment_format", "mpegts",
            pattern
        ];
    }

    public static string BuildCaptureArgs(string segmentDirectory, int outputIndex = 0, int fps = 60) =>
        JoinArgsForDisplay(BuildCaptureArgumentList(segmentDirectory, outputIndex, fps));

    public static IReadOnlyList<string> BuildConcatArgumentList(string concatListPath, string outputPath)
    {
        EnsureValidFilePath(concatListPath, nameof(concatListPath));
        EnsureValidFilePath(outputPath, nameof(outputPath));

        return
        [
            "-hide_banner",
            "-loglevel", "warning",
            "-y",
            "-f", "concat",
            "-safe", "0",
            "-i", concatListPath,
            "-map", "0:v:0",
            "-map", "0:a:0?",
            "-c", "copy",
            // AAC en MPEG-TS → MP4 : requis pour MediaElement / Media Foundation
            "-bsf:a", "aac_adtstoasc",
            "-movflags", "+faststart",
            outputPath
        ];
    }

    public static string BuildConcatArgs(string concatListPath, string outputPath) =>
        JoinArgsForDisplay(BuildConcatArgumentList(concatListPath, outputPath));

    /// <summary>Trim léger (stream copy). Uniquement à l’export, pas en jeu.</summary>
    public static IReadOnlyList<string> BuildTrimCopyArgumentList(
        string inputPath,
        string outputPath,
        double startSeconds,
        double endSeconds)
    {
        EnsureValidFilePath(inputPath, nameof(inputPath));
        EnsureValidFilePath(outputPath, nameof(outputPath));
        var (start, duration) = ValidateTrimWindow(startSeconds, endSeconds);

        return
        [
            "-hide_banner",
            "-loglevel", "warning",
            "-y",
            "-ss", start.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", inputPath,
            "-t", duration.ToString("0.###", CultureInfo.InvariantCulture),
            "-map", "0:v:0",
            "-map", "0:a:0?",
            "-c", "copy",
            "-movflags", "+faststart",
            outputPath
        ];
    }

    public static string BuildTrimCopyArgs(string inputPath, string outputPath, double startSeconds, double endSeconds) =>
        JoinArgsForDisplay(BuildTrimCopyArgumentList(inputPath, outputPath, startSeconds, endSeconds));

    /// <summary>Filet si le copy échoue (keyframes).</summary>
    public static IReadOnlyList<string> BuildTrimReencodeArgumentList(
        string inputPath,
        string outputPath,
        double startSeconds,
        double endSeconds)
    {
        EnsureValidFilePath(inputPath, nameof(inputPath));
        EnsureValidFilePath(outputPath, nameof(outputPath));
        var (start, duration) = ValidateTrimWindow(startSeconds, endSeconds);

        return
        [
            "-hide_banner",
            "-loglevel", "warning",
            "-y",
            "-ss", start.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", inputPath,
            "-t", duration.ToString("0.###", CultureInfo.InvariantCulture),
            "-map", "0:v:0",
            "-map", "0:a:0?",
            "-c:v", "h264_nvenc",
            "-preset", "p4",
            "-rc", "constqp",
            "-qp", "28",
            "-c:a", "aac",
            "-b:a", "160k",
            "-movflags", "+faststart",
            outputPath
        ];
    }

    public static string BuildTrimReencodeArgs(string inputPath, string outputPath, double startSeconds, double endSeconds) =>
        JoinArgsForDisplay(BuildTrimReencodeArgumentList(inputPath, outputPath, startSeconds, endSeconds));

    public static IReadOnlyList<string> BuildThumbnailArgumentList(
        string videoPath,
        string outputThumbPath,
        int width = 320,
        int height = -1,
        int quality = 4)
    {
        EnsureValidFilePath(videoPath, nameof(videoPath));
        EnsureValidFilePath(outputThumbPath, nameof(outputThumbPath));
        var safeWidth = Math.Clamp(width, 64, 3840);
        var safeHeight = height is -1 or -2 ? height : Math.Clamp(height, 64, 2160);
        var safeQuality = Math.Clamp(quality, 2, 31);

        return
        [
            "-hide_banner",
            "-loglevel", "error",
            "-y",
            "-i", videoPath,
            "-an",
            "-frames:v", "1",
            "-vf", $"scale={safeWidth}:{safeHeight}",
            "-q:v", safeQuality.ToString(CultureInfo.InvariantCulture),
            outputThumbPath
        ];
    }

    public static IReadOnlyList<string> BuildNvencProbeArgumentList() =>
        ["-hide_banner", "-encoders"];

    public static string BuildNvencProbeArgs() => "-hide_banner -encoders";

    public static string BuildConcatList(IEnumerable<string> segmentPaths) =>
        string.Join(
            "\n",
            segmentPaths.Select(path =>
            {
                EnsureValidFilePath(path, nameof(segmentPaths));
                var slashPath = path.Replace('\\', '/');
                return $"file '{slashPath.Replace("'", @"'\''")}'";
            }));

    private static (double Start, double Duration) ValidateTrimWindow(double startSeconds, double endSeconds)
    {
        if (!double.IsFinite(startSeconds) || !double.IsFinite(endSeconds))
        {
            throw new ArgumentOutOfRangeException(nameof(startSeconds), "Bornes de trim non finies.");
        }

        if (startSeconds < 0 || endSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startSeconds), "Bornes de trim négatives.");
        }

        var duration = Math.Max(0.05, endSeconds - startSeconds);
        return (startSeconds, duration);
    }

    private static void EnsureValidFilePath(string path, string paramName)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Chemin de fichier vide.", paramName);
        }

        EnsureNoControlChars(path, paramName);

        var trimmed = path.Trim();
        if (trimmed.StartsWith('-'))
        {
            throw new ArgumentException("Chemin commençant par '-' interdit.", paramName);
        }

        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            throw new ArgumentException("Schéma URI interdit dans un chemin local.", paramName);
        }

        if (!Path.IsPathRooted(trimmed))
        {
            throw new ArgumentException("Chemin absolu requis.", paramName);
        }

        var colonIdx = trimmed.IndexOf(':');
        if (colonIdx >= 0)
        {
            var isWindowsDrive = colonIdx == 1
                                 && char.IsAsciiLetter(trimmed[0])
                                 && trimmed.Length >= 3
                                 && (trimmed[2] == '\\' || trimmed[2] == '/');
            if (!isWindowsDrive || trimmed.IndexOf(':', colonIdx + 1) >= 0)
            {
                throw new ArgumentException("Protocole ou flux alternatif interdit dans le chemin.", paramName);
            }
        }
    }

    private static void EnsureNoControlChars(string value, string paramName)
    {
        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                throw new ArgumentException("Caractère de contrôle interdit dans le chemin.", paramName);
            }
        }
    }

    private static string JoinArgsForDisplay(IReadOnlyList<string> args) =>
        string.Join(' ', args.Select(QuoteArg));

    private static string QuoteArg(string arg)
    {
        if (arg.Length == 0)
        {
            return "\"\"";
        }

        var needsQuotes = arg.Any(c => char.IsWhiteSpace(c) || c is '"' or '=' or '\\')
                          && !arg.StartsWith('-');
        if (!needsQuotes)
        {
            return arg;
        }

        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }
}
