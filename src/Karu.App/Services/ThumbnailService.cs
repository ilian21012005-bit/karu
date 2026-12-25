using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Karu.Core;

namespace Karu.App.Services;

public sealed class ThumbnailService : IDisposable
{
    private readonly string _ffmpegPath;
    private readonly ClipLibrary _library = new();
    private readonly object _gate = new();
    private readonly HashSet<string> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _queue = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _waiters =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<string?>> _heroJobs =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;
    private readonly List<Process> _children = new();
    private bool _disposed;

    public ThumbnailService(string ffmpegPath)
    {
        _ffmpegPath = ffmpegPath;
        _worker = Task.Run(() => WorkerLoopAsync(_cts.Token));
    }

    public static string ThumbPathFor(string videoPath) =>
        ClipArtifactPaths.ThumbnailPathFor(videoPath);

    public Task GenerateAsync(string videoPath, CancellationToken cancellationToken = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(videoPath))
        {
            return Task.CompletedTask;
        }

        if (File.Exists(ThumbPathFor(videoPath)))
        {
            return Task.CompletedTask;
        }

        var tcs = _waiters.GetOrAdd(
            videoPath,
            _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        Enqueue(videoPath);
        return cancellationToken.CanBeCanceled
            ? tcs.Task.WaitAsync(cancellationToken)
            : tcs.Task;
    }

    public Task<string?> GenerateHeroAsync(string videoPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath) || !File.Exists(_ffmpegPath))
        {
            return Task.FromResult<string?>(null);
        }

        return _heroJobs.GetOrAdd(videoPath, path => Task.Run(() =>
        {
            var res = GenerateHero(path);
            if (res is null)
            {
                _heroJobs.TryRemove(path, out _);
            }

            return res;
        }));
    }

    private string? GenerateHero(string videoPath)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(videoPath))));
        var cacheDirectory = Path.Combine(Path.GetTempPath(), "Karu", "HeroThumbnails");
        var cachedThumbnail = Path.Combine(cacheDirectory, key + ".jpg");
        var temporaryThumbnail = Path.Combine(cacheDirectory, key + ".tmp.jpg");

        try
        {
            if (File.Exists(cachedThumbnail))
            {
                return cachedThumbnail;
            }

            Directory.CreateDirectory(cacheDirectory);
            Thread.CurrentThread.Priority = ThreadPriority.Lowest;
            var start = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            foreach (var arg in FfmpegArgumentBuilder.BuildThumbnailArgumentList(videoPath, temporaryThumbnail, width: 960, height: -2, quality: 3))
            {
                start.ArgumentList.Add(arg);
            }

            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            Attach(process);
            try
            {
                var stderrTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30_000))
                {
                    try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                    return null;
                }

                _ = stderrTask.GetAwaiter().GetResult();
            }
            finally
            {
                Detach(process);
            }

            if (process.ExitCode != 0 || !File.Exists(temporaryThumbnail) || new FileInfo(temporaryThumbnail).Length == 0)
            {
                return null;
            }

            File.Move(temporaryThumbnail, cachedThumbnail, overwrite: true);
            return cachedThumbnail;
        }
        catch (Exception ex)
        {
            AppLog.Write("hero thumb: " + ex.Message);
            return null;
        }
        finally
        {
            try { if (File.Exists(temporaryThumbnail)) File.Delete(temporaryThumbnail); } catch { /* ignore */ }
        }
    }

    public Task GenerateMissingAsync(IEnumerable<string> videoPaths, CancellationToken cancellationToken = default)
    {
        foreach (var path in videoPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Enqueue(path);
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        Process[] children;
        lock (_gate)
        {
            children = _children.ToArray();
        }

        foreach (var process in children)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // ignore
            }
        }

        try { _signal.Release(); } catch { /* ignore */ }
        var finished = false;
        try { finished = _worker.Wait(200); } catch { finished = _worker.IsCompleted; }
        foreach (var waiter in _waiters.Values)
        {
            waiter.TrySetCanceled();
        }

        _waiters.Clear();
        if (finished)
        {
            _cts.Dispose();
            _signal.Dispose();
        }
    }

    private void Attach(Process process)
    {
        ChildProcessJob.Assign(process);
        var killNow = false;
        lock (_gate)
        {
            _children.Add(process);
            killNow = _disposed;
        }

        if (killNow)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
        }
    }

    private void Detach(Process process)
    {
        lock (_gate)
        {
            _children.Remove(process);
        }
    }

    private void Enqueue(string videoPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(videoPath))
        {
            return;
        }

        if (!File.Exists(videoPath))
        {
            CompleteWaiter(videoPath, false);
            return;
        }

        if (File.Exists(ThumbPathFor(videoPath)))
        {
            CompleteWaiter(videoPath, true);
            return;
        }

        lock (_gate)
        {
            if (_failed.Contains(videoPath))
            {
                CompleteWaiter(videoPath, false);
                return;
            }

            if (_inFlight.Contains(videoPath))
            {
                return;
            }
        }

        _queue.Enqueue(videoPath);
        _signal.Release();
    }

    private async Task WorkerLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await _signal.WaitAsync(token).ConfigureAwait(false);
                while (_queue.TryDequeue(out var path))
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    Generate(path);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutdown
        }
    }

    private void Generate(string videoPath)
    {
        try
        {
            if (!File.Exists(videoPath) || !File.Exists(_ffmpegPath))
            {
                CompleteWaiter(videoPath, false);
                return;
            }

            var thumb = ThumbPathFor(videoPath);
            lock (_gate)
            {
                if (_failed.Contains(videoPath) || !_inFlight.Add(videoPath))
                {
                    return;
                }
            }

            try
            {
                if (File.Exists(thumb))
                {
                    _library.SetThumbnail(videoPath, thumb);
                    CompleteWaiter(videoPath, true);
                    return;
                }

                Thread.CurrentThread.Priority = ThreadPriority.Lowest;
                ClipArtifactPaths.EnsureMetaDirectory(videoPath);
                ClipArtifactPaths.MigrateLegacyIfNeeded(videoPath);

                var start = new ProcessStartInfo
                {
                    FileName = _ffmpegPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                };
                foreach (var arg in FfmpegArgumentBuilder.BuildThumbnailArgumentList(videoPath, thumb, width: 320, height: -1, quality: 4))
                {
                    start.ArgumentList.Add(arg);
                }

                using var process = Process.Start(start);
                if (process is null)
                {
                    MarkFailed(videoPath);
                    CompleteWaiter(videoPath, false);
                    return;
                }

                Attach(process);
                string stderr;
                try
                {
                    var stderrTask = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(30_000))
                    {
                        try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                        MarkFailed(videoPath);
                        CompleteWaiter(videoPath, false);
                        AppLog.Write("thumb timeout: " + videoPath);
                        return;
                    }

                    stderr = stderrTask.GetAwaiter().GetResult();
                }
                finally
                {
                    Detach(process);
                }

                if (process.ExitCode == 0 && File.Exists(thumb) && new FileInfo(thumb).Length > 0)
                {
                    _library.SetThumbnail(videoPath, thumb);
                    CompleteWaiter(videoPath, true);
                    AppLog.Write("thumb ok: " + Path.GetFileName(thumb));
                }
                else
                {
                    MarkFailed(videoPath);
                    CompleteWaiter(videoPath, false);
                    AppLog.Write("thumb fail: " + Path.GetFileName(videoPath) + " " + stderr);
                    try { if (File.Exists(thumb)) File.Delete(thumb); } catch { /* ignore */ }
                }
            }
            finally
            {
                lock (_gate)
                {
                    _inFlight.Remove(videoPath);
                }
            }
        }
        catch (Exception ex)
        {
            MarkFailed(videoPath);
            CompleteWaiter(videoPath, false);
            AppLog.Write("thumb ex: " + ex.Message);
        }
    }

    private void MarkFailed(string videoPath)
    {
        lock (_gate)
        {
            _failed.Add(videoPath);
        }
    }

    private void CompleteWaiter(string videoPath, bool ok)
    {
        if (_waiters.TryRemove(videoPath, out var tcs))
        {
            tcs.TrySetResult(ok);
        }
    }
}
