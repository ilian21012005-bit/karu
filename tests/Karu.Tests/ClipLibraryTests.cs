namespace Karu.Tests;

public class ClipLibraryTests
{
    [Fact]
    public void Register_writes_sidecar_and_lists_clip()
    {
        var dir = CreateTempDir();
        try
        {
            var video = Path.Combine(dir, "Valorant_2026-10-08_12-00-00.mp4");
            File.WriteAllBytes(video, new byte[] { 0 });

            var library = new ClipLibrary();
            var meta = library.Register(video, ClipTag.Triple);

            Assert.Equal(ClipTag.Triple, meta.Tag);
            Assert.True(File.Exists(ClipMetadata.SidecarPathFor(video)));

            var listed = library.List(dir, ClipFilter.Triple);
            Assert.Single(listed);
            Assert.Equal(video, listed[0].VideoPath);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Filter_favorites_only_returns_starred()
    {
        var dir = CreateTempDir();
        try
        {
            var a = Path.Combine(dir, "a.mp4");
            var b = Path.Combine(dir, "b.mp4");
            File.WriteAllBytes(a, new byte[] { 1 });
            File.WriteAllBytes(b, new byte[] { 1 });
            var library = new ClipLibrary();
            library.Register(a, ClipTag.Manual);
            library.Register(b, ClipTag.Ace);
            library.SetFavorite(b, true);

            var favs = library.List(dir, ClipFilter.Favorites);
            Assert.Single(favs);
            Assert.Equal(b, favs[0].VideoPath);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Delete_removes_video_and_sidecar()
    {
        var dir = CreateTempDir();
        try
        {
            var video = Path.Combine(dir, "clip.mp4");
            File.WriteAllBytes(video, new byte[] { 1 });
            var library = new ClipLibrary();
            library.Register(video, ClipTag.Manual);
            library.Delete(dir, video);

            Assert.False(File.Exists(video));
            Assert.False(File.Exists(ClipMetadata.SidecarPathFor(video)));
            Assert.Empty(library.List(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LoadOrCreate_defaults_missing_sidecar_to_manual()
    {
        var dir = CreateTempDir();
        try
        {
            var video = Path.Combine(dir, "orphan.mp4");
            File.WriteAllBytes(video, new byte[] { 1 });
            var meta = ClipMetadataStore.LoadOrCreate(video);
            Assert.Equal(ClipTag.Manual, meta.Tag);
            Assert.Equal(video, meta.VideoPath);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("{ broken json !!!")]
    [InlineData("")]
    [InlineData("null")]
    public void LoadOrCreate_recovers_from_corrupted_or_empty_sidecar_json(string payload)
    {
        var dir = CreateTempDir();
        try
        {
            var video = Path.Combine(dir, "clip.mp4");
            File.WriteAllBytes(video, new byte[] { 1 });
            ClipArtifactPaths.EnsureMetaDirectory(video);
            File.WriteAllText(ClipMetadata.SidecarPathFor(video), payload);

            var meta = ClipMetadataStore.LoadOrCreate(video);

            Assert.Equal(ClipTag.Manual, meta.Tag);
            Assert.False(meta.Favorite);
            Assert.Equal(video, meta.VideoPath);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Save_rejects_blank_video_path_and_leaves_no_temp_files()
    {
        Assert.Throws<ArgumentException>(() => ClipMetadataStore.Save(new ClipMetadata { VideoPath = "   " }));

        var dir = CreateTempDir();
        try
        {
            var video = Path.Combine(dir, "save_check.mp4");
            File.WriteAllBytes(video, new byte[] { 1 });
            ClipMetadataStore.Save(new ClipMetadata { VideoPath = video, Tag = ClipTag.Quad, Favorite = true });

            var metaDir = Path.GetDirectoryName(ClipMetadata.SidecarPathFor(video))!;
            Assert.Empty(Directory.GetFiles(metaDir, "*.tmp"));

            var loaded = ClipMetadataStore.LoadOrCreate(video);
            Assert.Equal(ClipTag.Quad, loaded.Tag);
            Assert.True(loaded.Favorite);
            Assert.Equal("save_check.mp4", loaded.FileName);
            Assert.Equal("save_check", loaded.DisplayName);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Register_and_MoveClip_support_unicode_names_and_folders()
    {
        var dir = CreateTempDir();
        try
        {
            var library = new ClipLibrary();
            var folder = library.CreateFolder(dir, "Été_日本語_Ace");
            var video = Path.Combine(dir, "Clip_éàü_クリップ.mp4");
            File.WriteAllBytes(video, new byte[] { 1, 2, 3 });

            library.Register(video, ClipTag.Ace);
            var moved = library.MoveClip(dir, video, folder.FullPath);

            Assert.True(File.Exists(moved));
            Assert.True(File.Exists(ClipMetadata.SidecarPathFor(moved)));
            var listed = library.List(folder.FullPath, ClipFilter.Ace);
            Assert.Single(listed);
            Assert.Equal("Clip_éàü_クリップ", listed[0].DisplayName);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void List_and_ListFolders_handle_missing_directory_and_hidden_folders()
    {
        var library = new ClipLibrary();
        var missing = Path.Combine(Path.GetTempPath(), "karu-missing-" + Guid.NewGuid().ToString("N"));

        Assert.Empty(library.List(missing));
        Assert.Empty(library.ListFolders(missing));

        var dir = CreateTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, ".karu"));
            library.CreateFolder(dir, "Ranked");

            var folders = library.ListFolders(dir);
            Assert.Equal(2, folders.Count);
            Assert.DoesNotContain(folders, f => f.Name.StartsWith('.'));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Folder_operations_enforce_root_bounds_duplicates_and_clip_preservation()
    {
        var dir = CreateTempDir();
        var outside = CreateTempDir();
        try
        {
            var library = new ClipLibrary();
            Assert.Throws<ArgumentException>(() => library.CreateFolder(dir, "   "));
            var aces = library.CreateFolder(dir, "Aces");
            Assert.Throws<InvalidOperationException>(() => library.CreateFolder(dir, "Aces"));

            var video = Path.Combine(aces.FullPath, "ace.mp4");
            File.WriteAllBytes(video, new byte[] { 1 });

            Assert.Throws<InvalidOperationException>(() => library.DeleteFolder(dir, dir, deleteClips: false));
            Assert.Throws<UnauthorizedAccessException>(() => library.DeleteFolder(dir, outside, deleteClips: false));

            library.RenameFolder(dir, aces.FullPath, "Highlights");
            var renamed = Path.Combine(dir, "Highlights");
            Assert.True(Directory.Exists(renamed));
            library.RenameFolder(dir, renamed, "Highlights");

            library.DeleteFolder(dir, renamed, deleteClips: false);
            Assert.False(Directory.Exists(renamed));
            Assert.True(File.Exists(Path.Combine(dir, "ace.mp4")));

            Assert.Throws<UnauthorizedAccessException>(() => library.Delete(dir, Path.Combine(outside, "evil.mp4")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void MoveClip_handles_missing_source_same_directory_and_name_collision()
    {
        var dir = CreateTempDir();
        try
        {
            var library = new ClipLibrary();
            var folder = library.CreateFolder(dir, "Clutches");
            var missing = Path.Combine(dir, "missing.mp4");
            Assert.Throws<FileNotFoundException>(() => library.MoveClip(dir, missing, folder.FullPath));

            var src = Path.Combine(dir, "dup.mp4");
            var existing = Path.Combine(folder.FullPath, "dup.mp4");
            File.WriteAllBytes(src, new byte[] { 1 });
            File.WriteAllBytes(existing, new byte[] { 2 });

            Assert.Equal(src, library.MoveClip(dir, src, dir));

            var moved = library.MoveClip(dir, src, folder.FullPath);
            Assert.Equal("dup_2.mp4", Path.GetFileName(moved));
            Assert.True(File.Exists(existing));
            Assert.True(File.Exists(moved));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void List_filters_by_every_clip_tag()
    {
        var dir = CreateTempDir();
        try
        {
            var library = new ClipLibrary();
            var m = Path.Combine(dir, "m.mp4");
            var t = Path.Combine(dir, "t.mp4");
            var q = Path.Combine(dir, "q.mp4");
            var a = Path.Combine(dir, "a.mp4");
            foreach (var p in new[] { m, t, q, a }) File.WriteAllBytes(p, new byte[] { 1 });

            library.Register(m, ClipTag.Manual);
            library.Register(t, ClipTag.Triple);
            library.Register(q, ClipTag.Quad);
            library.Register(a, ClipTag.Ace);
            library.SetTag(m, ClipTag.Manual);

            Assert.Equal(4, library.List(dir, ClipFilter.All).Count);
            Assert.Equal(m, Assert.Single(library.List(dir, ClipFilter.Manual)).VideoPath);
            Assert.Equal(t, Assert.Single(library.List(dir, ClipFilter.Triple)).VideoPath);
            Assert.Equal(q, Assert.Single(library.List(dir, ClipFilter.Quad)).VideoPath);
            Assert.Equal(a, Assert.Single(library.List(dir, ClipFilter.Ace)).VideoPath);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "clipbuffer-lib-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
