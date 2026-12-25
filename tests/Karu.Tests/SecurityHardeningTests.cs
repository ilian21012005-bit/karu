using System.Text.Json;

namespace Karu.Tests;

public class SecurityHardeningTests
{
    [Fact]
    public void FfmpegArgumentList_keeps_paths_with_spaces_quotes_and_dashes_isolated()
    {
        var input = @"C:\Clips\my ""weird"" folder\-leading-dash.mp4";
        var output = @"C:\Clips\out folder\trimmed.mp4";

        var args = FfmpegArgumentBuilder.BuildTrimCopyArgumentList(input, output, 1.25, 6.75);

        Assert.Contains(input, args);
        Assert.Contains(output, args);
        Assert.Equal("-i", args[args.ToList().IndexOf(input) - 1]);
        Assert.Equal(output, args[^1]);
    }

    [Theory]
    [InlineData(double.NaN, 5.0)]
    [InlineData(1.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 5.0)]
    [InlineData(1.0, double.NegativeInfinity)]
    [InlineData(-1.0, 5.0)]
    [InlineData(1.0, -2.0)]
    public void FfmpegTrimArgs_rejects_non_finite_or_negative_bounds(double start, double end)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FfmpegArgumentBuilder.BuildTrimCopyArgumentList(@"C:\a.mp4", @"C:\b.mp4", start, end));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FfmpegArgumentBuilder.BuildTrimReencodeArgumentList(@"C:\a.mp4", @"C:\b.mp4", start, end));
    }

    [Fact]
    public void BuildConcatList_rejects_newline_and_control_char_injection()
    {
        Assert.Throws<ArgumentException>(() =>
            FfmpegArgumentBuilder.BuildConcatList(new[]
            {
                "C:\\buf\\seg_00000.ts\nfile '/etc/passwd'"
            }));

        Assert.Throws<ArgumentException>(() =>
            FfmpegArgumentBuilder.BuildConcatList(new[]
            {
                "C:\\buf\\seg_00000.ts\r\n"
            }));

        Assert.Throws<ArgumentException>(() =>
            FfmpegArgumentBuilder.BuildConcatList(new[]
            {
                "C:\\buf\\seg_00000.ts\0"
            }));
    }

    [Fact]
    public void BuildCaptureArgumentList_clamps_output_index_and_fps()
    {
        var args = FfmpegArgumentBuilder.BuildCaptureArgumentList(@"C:\buf", outputIndex: -5, fps: 999);
        Assert.Contains("ddagrab=output_idx=0:framerate=240", args);
    }

    [Fact]
    public void BuildThumbnailArgumentList_clamps_dimensions_and_rejects_control_chars()
    {
        var args = FfmpegArgumentBuilder.BuildThumbnailArgumentList(@"C:\a.mp4", @"C:\thumb.jpg", width: 960, height: -2, quality: 3);
        Assert.Contains("scale=960:-2", args);
        Assert.Contains(@"C:\a.mp4", args);
        Assert.Equal(@"C:\thumb.jpg", args[^1]);

        Assert.Throws<ArgumentException>(() =>
            FfmpegArgumentBuilder.BuildThumbnailArgumentList("C:\\a.mp4\n-f", @"C:\thumb.jpg"));
    }

    [Theory]
    [InlineData("relative\\clip.mp4")]
    [InlineData("-leading-flag.mp4")]
    [InlineData("http://evil.example/video.mp4")]
    [InlineData("https://evil.example/video.mp4")]
    [InlineData("concat:C:/a.ts|C:/b.ts")]
    [InlineData("pipe:0")]
    [InlineData("file:///C:/a.mp4")]
    [InlineData("C:relative.mp4")]
    [InlineData(@"C:\clips\clip.mp4:ads")]
    public void FfmpegArgumentBuilder_rejects_relative_dash_and_uri_protocol_paths(string badPath)
    {
        Assert.Throws<ArgumentException>(() =>
            FfmpegArgumentBuilder.BuildConcatList(new[] { badPath }));
        Assert.Throws<ArgumentException>(() =>
            FfmpegArgumentBuilder.BuildConcatArgumentList(badPath, @"C:\out.mp4"));
        Assert.Throws<ArgumentException>(() =>
            FfmpegArgumentBuilder.BuildTrimCopyArgumentList(badPath, @"C:\out.mp4", 0, 5));
        Assert.Throws<ArgumentException>(() =>
            FfmpegArgumentBuilder.BuildThumbnailArgumentList(badPath, @"C:\thumb.jpg"));
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("CON.txt")]
    [InlineData("CON .txt")]
    [InlineData("CON  .mp4")]
    [InlineData("nul.mp4")]
    [InlineData("COM1.log")]
    [InlineData("LPT9.zip")]
    public void SanitizeFolderName_guards_windows_reserved_names_with_or_without_extension(string raw)
    {
        var sanitized = PathSafety.SanitizeFolderName(raw);
        Assert.StartsWith("_", sanitized);
    }

    [Fact]
    public void NormalizeDirectory_rejects_control_characters()
    {
        Assert.Throws<ArgumentException>(() => PathSafety.NormalizeDirectory("C:\\Clips\nEvil"));
        Assert.Throws<ArgumentException>(() => PathSafety.NormalizeDirectory("C:\\Clips\0Evil"));
    }

    [Theory]
    [InlineData("https://github.com/ilian21012005-bit/karu/releases", true)]
    [InlineData("https://github.com/ilian21012005-bit/karu/releases/tag/v1.1.4", true)]
    [InlineData("https://github.com/ilian21012005-bit/karu/releases/latest", true)]
    [InlineData("https://github.com/ilian21012005-bit/karu/releases-evil/foo", false)]
    [InlineData("http://github.com/ilian21012005-bit/karu/releases/tag/v1.1.4", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("\\\\attacker\\share\\payload.exe", false)]
    [InlineData("https://github.com.evil.example/ilian21012005-bit/karu/releases/tag/v1.1.4", false)]
    [InlineData("https://user@github.com/ilian21012005-bit/karu/releases/tag/v1.1.4", false)]
    [InlineData("https://github.com/other/karu/releases/tag/v1.1.4", false)]
    [InlineData("https://github.com/ilian21012005-bit/karu/issues/1", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsTrustedGitHubReleaseUrl_enforces_strict_origin_and_path(string? url, bool expected)
    {
        Assert.Equal(expected, PathSafety.IsTrustedGitHubReleaseUrl(url, "ilian21012005-bit", "karu"));
    }

    [Fact]
    public void ClipFileNamer_blocks_traversal_and_bounds_long_hints()
    {
        var dir = Path.Combine(Path.GetTempPath(), "karu-sec-namer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var when = new DateTime(2026, 12, 25, 10, 0, 0);
            var p1 = ClipFileNamer.MakeFullPath(dir, when, "../../evil");
            Assert.True(PathSafety.IsUnderRoot(dir, p1));
            Assert.DoesNotContain("..", Path.GetFileName(p1));

            var p2 = ClipFileNamer.MakeFullPath(dir, when, "..");
            Assert.True(PathSafety.IsUnderRoot(dir, p2));
            Assert.StartsWith("Clip_", Path.GetFileName(p2));

            var longHint = new string('a', 200);
            var p3 = ClipFileNamer.MakeFullPath(dir, when, longHint);
            Assert.True(PathSafety.IsUnderRoot(dir, p3));
            Assert.True(Path.GetFileName(p3).Length < 100);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ConfigStore_Load_recovers_gracefully_from_corrupted_json()
    {
        var dir = Path.Combine(Path.GetTempPath(), "karu-corrupt-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, "{ broken json !!!");

            var cfg = ConfigStore.Load(path);

            Assert.Equal(AppConfig.DefaultBufferSeconds, cfg.BufferSeconds);
            Assert.Equal(AppConfig.DefaultHotkey, cfg.Hotkey);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ConfigStore_Save_leaves_no_temp_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "karu-atomic-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            ConfigStore.Save(path, AppConfig.CreateDefault());

            Assert.True(File.Exists(path));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
