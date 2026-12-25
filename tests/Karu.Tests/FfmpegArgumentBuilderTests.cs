namespace Karu.Tests;

public class FfmpegArgumentBuilderTests
{
    [Fact]
    public void Capture_uses_ddagrab_nvenc_and_mpegts_segments()
    {
        var args = FfmpegArgumentBuilder.BuildCaptureArgs(@"C:\buf", outputIndex: 0, fps: 60);

        Assert.Contains("ddagrab=", args);
        Assert.Contains("output_idx=0", args);
        Assert.Contains("framerate=60", args);
        Assert.Contains("h264_nvenc", args);
        Assert.Contains("preset p1", args);
        Assert.Contains("-f s16le", args);
        Assert.Contains("-i pipe:0", args);
        Assert.Contains("-f segment", args);
        Assert.Contains("-segment_time 5", args);
        Assert.Contains("mpegts", args);
        Assert.Contains(@"C:\buf\seg_%05d.ts", args);
    }

    [Fact]
    public void Concat_copies_without_reencoding()
    {
        var args = FfmpegArgumentBuilder.BuildConcatArgs(@"C:\tmp\list.txt", @"D:\Clips\out.mp4");
        Assert.Contains("-f concat", args);
        Assert.Contains("-safe 0", args);
        Assert.Contains(@"C:\tmp\list.txt", args);
        Assert.Contains("-c copy", args);
        Assert.Contains("aac_adtstoasc", args);
        Assert.Contains("faststart", args);
        Assert.Contains(@"D:\Clips\out.mp4", args);
    }

    [Fact]
    public void Probe_lists_encoders()
    {
        var args = FfmpegArgumentBuilder.BuildNvencProbeArgs();
        Assert.Contains("-encoders", args);
        Assert.Equal(new[] { "-hide_banner", "-encoders" }, FfmpegArgumentBuilder.BuildNvencProbeArgumentList());
    }

    [Fact]
    public void Capture_argument_list_sets_audio_video_codecs_and_isolates_spaces_and_quotes()
    {
        var dir = @"C:\Users\Player Name\Videos\My ""Karu"" Buffer";
        var args = FfmpegArgumentBuilder.BuildCaptureArgumentList(dir, outputIndex: 2, fps: 120);

        Assert.Contains("ddagrab=output_idx=2:framerate=120", args);
        Assert.Contains("h264_nvenc", args);
        Assert.Contains("aac", args);
        Assert.Contains("160k", args);
        Assert.Contains("48000", args);
        Assert.Contains("pipe:0", args);
        Assert.Equal(Path.Combine(PathSafety.NormalizeDirectory(dir), "seg_%05d.ts"), args[^1]);
    }

    [Fact]
    public void Capture_clamps_out_of_range_index_and_fps()
    {
        var low = FfmpegArgumentBuilder.BuildCaptureArgumentList(@"C:\buf", outputIndex: -10, fps: 1);
        Assert.Contains("ddagrab=output_idx=0:framerate=15", low);

        var high = FfmpegArgumentBuilder.BuildCaptureArgumentList(@"C:\buf", outputIndex: 99, fps: 500);
        Assert.Contains("ddagrab=output_idx=16:framerate=240", high);
    }

    [Fact]
    public void Trim_reencode_uses_nvenc_aac_and_clamps_min_duration()
    {
        var input = @"C:\Clips\Ace ""One""\input clip.mp4";
        var output = @"C:\Clips\Out\trimmed clip.mp4";
        var args = FfmpegArgumentBuilder.BuildTrimReencodeArgumentList(input, output, 5.25, 4.0);
        var list = args.ToList();

        Assert.Equal(input, list[list.IndexOf("-i") + 1]);
        Assert.Equal("5.25", list[list.IndexOf("-ss") + 1]);
        Assert.Equal("0.05", list[list.IndexOf("-t") + 1]);
        Assert.Equal("h264_nvenc", list[list.IndexOf("-c:v") + 1]);
        Assert.Equal("aac", list[list.IndexOf("-c:a") + 1]);
        Assert.Equal(output, args[^1]);

        var display = FfmpegArgumentBuilder.BuildTrimReencodeArgs(input, output, 1.5, 6.5);
        Assert.Contains("\\\"One\\\"", display);
    }

    [Fact]
    public void Trim_copy_preserves_spaces_and_quotes_as_single_arguments()
    {
        var input = @"C:\Clips\with space & 'quote'\clip.mp4";
        var output = @"C:\Clips\out folder\trim.mp4";
        var args = FfmpegArgumentBuilder.BuildTrimCopyArgumentList(input, output, 2.0, 9.75);
        var list = args.ToList();

        Assert.Equal(input, list[list.IndexOf("-i") + 1]);
        Assert.Equal("7.75", list[list.IndexOf("-t") + 1]);
        Assert.Equal("copy", list[list.IndexOf("-c") + 1]);
        Assert.Equal(output, args[^1]);
    }

    [Fact]
    public void Thumbnail_clamps_dimensions_quality_and_disables_audio()
    {
        var input = @"C:\Clips\my clip.mp4";
        var thumb = @"C:\Clips\.karu\my clip.jpg";
        var args = FfmpegArgumentBuilder.BuildThumbnailArgumentList(input, thumb, width: 10, height: 9999, quality: 100);

        Assert.Contains("-an", args);
        Assert.Contains("scale=64:2160", args);
        Assert.Contains("31", args);
        Assert.Equal(thumb, args[^1]);

        var autoHeight = FfmpegArgumentBuilder.BuildThumbnailArgumentList(input, thumb, width: 9999, height: -1, quality: 0);
        Assert.Contains("scale=3840:-1", autoHeight);
        Assert.Contains("2", autoHeight);
    }

    [Fact]
    public void Concat_argument_list_and_concat_list_handle_quotes_and_spaces()
    {
        var concatPath = @"C:\Temp\karu list\concat.txt";
        var outPath = @"C:\Clips\My Clips\out.mp4";
        var args = FfmpegArgumentBuilder.BuildConcatArgumentList(concatPath, outPath);
        var list = args.ToList();

        Assert.Equal(concatPath, list[list.IndexOf("-i") + 1]);
        Assert.Equal("aac_adtstoasc", list[list.IndexOf("-bsf:a") + 1]);
        Assert.Equal("+faststart", list[list.IndexOf("-movflags") + 1]);
        Assert.Equal(outPath, args[^1]);

        var concatText = FfmpegArgumentBuilder.BuildConcatList(new[]
        {
            @"C:\buf\it's a seg.ts"
        });
        Assert.Equal(@"file 'C:/buf/it'\''s a seg.ts'", concatText);
    }
}
