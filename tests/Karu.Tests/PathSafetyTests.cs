namespace Karu.Tests;

public class PathSafetyTests
{
    [Fact]
    public void IsUnderRoot_accepts_child_and_rejects_sibling()
    {
        var root = Path.Combine(Path.GetTempPath(), "karu-path-root", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var child = Path.Combine(root, "Aces");
            Directory.CreateDirectory(child);
            var sibling = Path.Combine(Path.GetTempPath(), "karu-path-sibling-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sibling);

            Assert.True(PathSafety.IsUnderRoot(root, child));
            Assert.True(PathSafety.IsUnderRoot(root, Path.Combine(child, "x.mp4")));
            Assert.False(PathSafety.IsUnderRoot(root, sibling));
            Assert.False(PathSafety.IsUnderRoot(root, Path.Combine(sibling, "x.mp4")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void TryEnsureWritableDirectory_succeeds_for_temp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "karu-writable-" + Guid.NewGuid().ToString("N"));
        Assert.True(PathSafety.TryEnsureWritableDirectory(dir, out var full, out var error));
        Assert.True(Directory.Exists(full));
        Assert.Null(error);
        Directory.Delete(full, true);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("PRN")]
    [InlineData("AUX")]
    [InlineData("NUL")]
    [InlineData("COM1")]
    [InlineData("COM9")]
    [InlineData("LPT1")]
    [InlineData("LPT9")]
    [InlineData("prn.mp4")]
    [InlineData("aux .txt")]
    [InlineData("nul.json")]
    public void SanitizeFolderName_prefixes_all_windows_reserved_device_names(string reserved)
    {
        var result = PathSafety.SanitizeFolderName(reserved);
        Assert.StartsWith("_", result);
    }

    [Fact]
    public void SanitizeFolderName_trims_dots_spaces_traversal_and_bounds_length()
    {
        Assert.Equal("Aces", PathSafety.SanitizeFolderName("  .Aces.  "));
        Assert.DoesNotContain("..", PathSafety.SanitizeFolderName("..\\..\\escape"));
        Assert.True(PathSafety.SanitizeFolderName(new string('x', 120)).Length <= 64);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("C:\\Clips\0bad")]
    [InlineData("C:\\Clips\r\nbad")]
    public void NormalizeDirectory_rejects_blank_or_control_paths(string raw)
    {
        Assert.Throws<ArgumentException>(() => PathSafety.NormalizeDirectory(raw));
    }

    [Fact]
    public void IsUnderRoot_and_EnsureUnderRoot_block_traversal_prefix_tricks_and_empty_inputs()
    {
        var root = Path.Combine(Path.GetTempPath(), "karu-root-" + Guid.NewGuid().ToString("N"));
        var prefixTrap = root + "-evil";
        Directory.CreateDirectory(root);
        try
        {
            Assert.True(PathSafety.IsUnderRoot(root, root));
            Assert.False(PathSafety.IsUnderRoot(root, prefixTrap));
            Assert.False(PathSafety.IsUnderRoot(root, Path.Combine(root, "..", Path.GetFileName(prefixTrap), "a.mp4")));
            Assert.False(PathSafety.IsUnderRoot("", root));
            Assert.False(PathSafety.IsUnderRoot(root, ""));
            Assert.False(PathSafety.IsUnderRoot(root, @"\\server\share\clip.mp4"));

            PathSafety.EnsureUnderRoot(root, Path.Combine(root, "sub", "clip.mp4"));
            Assert.Throws<UnauthorizedAccessException>(() => PathSafety.EnsureUnderRoot(root, prefixTrap));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("https://github.com/owner/repo/releases", true)]
    [InlineData("https://github.com/owner/repo/releases/tag/v1.2.3", true)]
    [InlineData("https://github.com:8443/owner/repo/releases/latest", false)]
    [InlineData("https://user:pass@github.com/owner/repo/releases/latest", false)]
    [InlineData("ftp://github.com/owner/repo/releases", false)]
    [InlineData("data:text/html,<script>alert(1)</script>", false)]
    [InlineData(@"\\evil-server\share\setup.exe", false)]
    [InlineData("file:///etc/passwd", false)]
    public void IsTrustedGitHubReleaseUrl_rejects_unc_non_https_ports_and_userinfo(string url, bool expected)
    {
        Assert.Equal(expected, PathSafety.IsTrustedGitHubReleaseUrl(url, "owner", "repo"));
    }

    [Fact]
    public void FriendlyIoMessage_maps_common_exception_types()
    {
        Assert.Contains("refusé", PathSafety.FriendlyIoMessage(new UnauthorizedAccessException()));
        Assert.Contains("introuvable", PathSafety.FriendlyIoMessage(new DirectoryNotFoundException()));
        Assert.Contains("Disque", PathSafety.FriendlyIoMessage(new DriveNotFoundException()));
        Assert.Contains("long", PathSafety.FriendlyIoMessage(new PathTooLongException()));
        Assert.Contains("plein", PathSafety.FriendlyIoMessage(new IOException("disk full")));
        Assert.Contains("disque", PathSafety.FriendlyIoMessage(new IOException("generic")));
        Assert.Contains("invalide", PathSafety.FriendlyIoMessage(new ArgumentException("bad")));
        Assert.Equal("boom", PathSafety.FriendlyIoMessage(new InvalidOperationException("boom")));
    }
}
