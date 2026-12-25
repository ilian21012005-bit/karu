using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Karu.Core;
using Timer = System.Threading.Timer;

namespace Karu.App.Services;

public sealed class ReplayBufferService : IDisposable
{
    /// <summary>Taille max du buffer audio PCM (~20 ms à 48 kHz stéréo 16-bit).</summary>
    private const int AudioChunkBytes = 48000 * 2 * 2 / 50;

    private readonly string _ffmpegPath;
    private readonly string _segmentDirectory;
    private readonly object _gate = new();
    private Process? _ffmpeg;
    private AudioCaptureService? _audio;
    private CancellationTokenSource? _audioCts;
    private Task? _audioPump;
    private Timer? _pruneTimer;
    private int _bufferSeconds;
    private int _disposed;
    private int _saving;
    private int _prunePaused;
    private int _stopping;
    private readonly StringBuilder _stderrTail = new();
    private string _lastStderr = "";

    public ReplayBufferService(string ffmpegPath, string segmentDirectory)
    {
        _ffmpegPath = ffmpegPath;
        _segmentDirectory = PathSafety.NormalizeDirectory(segmentDirectory);
        _bufferSeconds = AppConfig.DefaultBufferSeconds;
    }

    public bool IsRunning { get; private set; }
    public bool IsPausedForPower { get; private set; }
    public string Status { get; private set; } = "Arrêté";
    public string? LastError { get; private set; }

    public event Action? StatusChanged;
    public event Action<string, ClipTag>? ClipSaved;
    public event Action<string>? SaveFailed;

    public void SetBufferSeconds(int seconds)
    {
        Volatile.Write(ref _bufferSeconds, Math.Clamp(seconds, AppConfig.MinBufferSeconds, AppConfig.MaxBufferSeconds));
        PruneSegments();
    }

    /// <summary>Suspendu volontairement (batterie) — Stop + flag.</summary>
    public void PauseForPower()
    {
        lock (_gate)
        {
            if (!IsRunning && IsPausedForPower)
            {
                return;
            }
        }

        Stop();
        IsPausedForPower = true;
        SetStatus("En pause (batterie)");
    }

    public void ResumeFromPower()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        IsPausedForPower = false;
        if (!IsRunning)
        {
            Start();
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Hors lock : tue les ffmpeg orphelins (même binaire) qui bloquent ddagrab / le pipe audio.
        ChildProcessJob.KillStaleFrom(_ffmpegPath);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (IsRunning)
            {
                return;
            }

            Interlocked.Exchange(ref _stopping, 0);
            IsPausedForPower = false;
            Directory.CreateDirectory(_segmentDirectory);
            foreach (var leftover in Directory.EnumerateFiles(_segmentDirectory, "seg_*.ts"))
            {
                TryDelete(leftover);
            }

            var start = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            foreach (var arg in FfmpegArgumentBuilder.BuildCaptureArgumentList(_segmentDirectory))
            {
                start.ArgumentList.Add(arg);
            }

            lock (_stderrTail)
            {
                _stderrTail.Clear();
                _lastStderr = "";
            }

            Process? ffmpeg = null;
            AudioCaptureService? audio = null;
            CancellationTokenSource? audioCts = null;
            try
            {
                ffmpeg = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg n'a pas démarré.");
                ChildProcessJob.Assign(ffmpeg);
                ffmpeg.EnableRaisingEvents = true;
                ffmpeg.Exited += OnFfmpegExited;
                _ = DrainStderrAsync(ffmpeg.StandardError);
                _ = DrainAsync(ffmpeg.StandardOutput);

                audio = new AudioCaptureService();
                audio.Start();
                audioCts = new CancellationTokenSource();
                var stdin = ffmpeg.StandardInput.BaseStream;
                var token = audioCts.Token;

                _ffmpeg = ffmpeg;
                _audio = audio;
                _audioCts = audioCts;
                _audioPump = Task.Run(() => PumpAudio(ffmpeg, audio, stdin, token));

                _pruneTimer = new Timer(_ => PruneSegments(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
                IsRunning = true;
                SetStatus("Buffer actif");
                AppLog.WriteAlways("buffer started pid=" + ffmpeg.Id);
            }
            catch
            {
                try { audioCts?.Cancel(); } catch { /* ignore */ }
                audioCts?.Dispose();
                audio?.Dispose();
                if (ffmpeg is not null)
                {
                    try { ffmpeg.Exited -= OnFfmpegExited; } catch { /* ignore */ }
                    try { if (!ffmpeg.HasExited) ffmpeg.Kill(entireProcessTree: true); } catch { /* ignore */ }
                    ffmpeg.Dispose();
                }

                _ffmpeg = null;
                _audio = null;
                _audioCts = null;
                _audioPump = null;
                _pruneTimer?.Dispose();
                _pruneTimer = null;
                IsRunning = false;
                throw;
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!IsRunning)
            {
                return;
            }

            Interlocked.Exchange(ref _stopping, 1);
            _pruneTimer?.Dispose();
            _pruneTimer = null;
            _audioCts?.Cancel();
            // Débloque stdin.Write avant d'attendre : Cancel seul laisse la pompe coincée
            // jusqu'au timeout de 1 s.
            try
            {
                if (_ffmpeg is { HasExited: false })
                {
                    _ffmpeg.StandardInput.Close();
                }
            }
            catch
            {
                // ignore
            }

            try { _audioPump?.Wait(1000); } catch { /* ignore */ }
            _audioPump = null;
            _audioCts?.Dispose();
            _audioCts = null;
            _audio?.Dispose();
            _audio = null;

            try
            {
                if (_ffmpeg is not null)
                {
                    _ffmpeg.Exited -= OnFfmpegExited;
                    if (!_ffmpeg.HasExited)
                    {
                        // ddagrab n'a pas de fin de flux : fermer le pipe audio ne fait pas
                        // sortir ffmpeg, donc l'attente de 1,5 s partait toujours en timeout.
                        try { _ffmpeg.Kill(entireProcessTree: true); } catch { /* ignore */ }
                        _ffmpeg.WaitForExit(2000);
                    }
                }
            }
            catch
            {
                // ignore
            }

            _ffmpeg?.Dispose();
            _ffmpeg = null;
            IsRunning = false;
            SetStatus("Arrêté");
        }
    }

    public Task SaveClipAsync(string saveDirectory, string gameHint = "Valorant") =>
        SaveClipAsync(saveDirectory, ClipTag.Manual, gameHint);

    public Task SaveClipAsync(string saveDirectory, ClipTag tag, string gameHint = "Valorant") =>
        SaveClipCoreAsync(saveDirectory, tag, window: null, gameHint);

    public Task SaveClipAsync(string saveDirectory, HighlightClipRequest request, string gameHint = "Valorant") =>
        SaveClipCoreAsync(
            saveDirectory,
            request.Tag,
            (request.WindowStartUtc, request.WindowEndUtc),
            gameHint);

    private async Task SaveClipCoreAsync(
        string saveDirectory,
        ClipTag tag,
        (DateTime StartUtc, DateTime EndUtc)? window,
        string gameHint)
    {
        if (Interlocked.Exchange(ref _saving, 1) == 1)
        {
            return;
        }

        Interlocked.Exchange(ref _prunePaused, 1);
        try
        {
            bool running;
            lock (_gate)
            {
                running = IsRunning;
            }

            if (!running)
            {
                SaveFailed?.Invoke("Le buffer n'est pas actif.");
                return;
            }

            if (!PathSafety.TryEnsureWritableDirectory(saveDirectory, out var destDir, out var ioError))
            {
                SaveFailed?.Invoke(ioError ?? "Dossier de sauvegarde inaccessible.");
                return;
            }

            SetStatus("Sauvegarde…");

            string[] files;
            try
            {
                files = Directory.GetFiles(_segmentDirectory, "seg_*.ts");
            }
            catch (Exception ex)
            {
                SaveFailed?.Invoke(PathSafety.FriendlyIoMessage(ex));
                return;
            }

            var writing = files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).LastOrDefault();
            var bufferSec = Volatile.Read(ref _bufferSeconds);
            IReadOnlyList<string> selected;
            if (window is { } w)
            {
                selected = SegmentRetention.FilesToSaveInWindow(files, w.StartUtc, w.EndUtc, writing);
                if (selected.Count == 0)
                {
                    // Filet : fenêtrage trop strict / timestamps → buffer classique
                    selected = SegmentRetention.FilesToSave(files, bufferSec, writing);
                }
            }
            else
            {
                selected = SegmentRetention.FilesToSave(files, bufferSec, writing);
            }

            if (selected.Count == 0)
            {
                SaveFailed?.Invoke("Pas encore assez de replay. Attends quelques secondes.");
                return;
            }

            var output = ClipFileNamer.MakeFullPath(destDir, DateTime.Now, gameHint);
            var workDir = Path.Combine(
                Path.GetTempPath(),
                "Karu",
                Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(workDir);
                var copied = new List<string>(selected.Count);
                foreach (var file in selected)
                {
                    var dest = Path.Combine(workDir, Path.GetFileName(file));
                    File.Copy(file, dest, overwrite: true);
                    copied.Add(dest);
                }

                var listPath = Path.Combine(workDir, "list.txt");
                await File.WriteAllTextAsync(
                    listPath,
                    FfmpegArgumentBuilder.BuildConcatList(copied),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                var concat = new ProcessStartInfo
                {
                    FileName = _ffmpegPath,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                foreach (var arg in FfmpegArgumentBuilder.BuildConcatArgumentList(listPath, output))
                {
                    concat.ArgumentList.Add(arg);
                }

                using var process = Process.Start(concat)
                                    ?? throw new InvalidOperationException("FFmpeg concat n'a pas démarré.");
                ChildProcessJob.Assign(process);
                using var concatTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var stderrTask = process.StandardError.ReadToEndAsync();
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                try
                {
                    await process.WaitForExitAsync(concatTimeout.Token);
                }
                catch (OperationCanceledException)
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                    try { if (File.Exists(output)) File.Delete(output); } catch { /* ignore */ }
                    SaveFailed?.Invoke("Délai dépassé lors de la sauvegarde du clip.");
                    AppLog.Write("concat timeout");
                    return;
                }

                var stderr = await stderrTask;
                _ = await stdoutTask;
                if (process.ExitCode != 0 || !File.Exists(output))
                {
                    SaveFailed?.Invoke(string.IsNullOrWhiteSpace(stderr)
                        ? "Échec de la sauvegarde du clip."
                        : "Échec FFmpeg lors de la sauvegarde.");
                    AppLog.Write("concat fail: " + stderr);
                    return;
                }

                ClipSaved?.Invoke(output, tag);
            }
            finally
            {
                try { Directory.Delete(workDir, recursive: true); } catch { /* ignore */ }
            }
        }
        catch (Exception ex)
        {
            SaveFailed?.Invoke(PathSafety.FriendlyIoMessage(ex));
            AppLog.Write("save: " + ex);
        }
        finally
        {
            Interlocked.Exchange(ref _prunePaused, 0);
            Interlocked.Exchange(ref _saving, 0);
            if (IsRunning)
            {
                SetStatus("Buffer actif");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Stop();
        try
        {
            if (Directory.Exists(_segmentDirectory))
            {
                foreach (var leftover in Directory.EnumerateFiles(_segmentDirectory, "seg_*.ts"))
                {
                    TryDelete(leftover);
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    private void OnFfmpegExited(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _stopping) != 0)
        {
            return;
        }

        var code = -1;
        try { code = (sender as Process)?.ExitCode ?? -1; } catch { /* ignore */ }
        string stderrSnapshot;
        lock (_stderrTail)
        {
            _lastStderr = _stderrTail.ToString();
            stderrSnapshot = _lastStderr;
        }

        AppLog.WriteAlways("ffmpeg exited code=" + code + " " + stderrSnapshot);
        ThreadPool.QueueUserWorkItem(_ => HandleUnexpectedFfmpegExit());
    }

    private void HandleUnexpectedFfmpegExit()
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _stopping) != 0)
        {
            return;
        }

        lock (_gate)
        {
            if (!IsRunning)
            {
                return;
            }
        }

        try { Stop(); } catch { /* ignore */ }

        if (Volatile.Read(ref _disposed) == 0 && !IsPausedForPower)
        {
            string stderrSnapshot;
            lock (_stderrTail)
            {
                stderrSnapshot = _lastStderr;
            }

            LastError = string.IsNullOrWhiteSpace(stderrSnapshot) ? "FFmpeg s'est arrêté." : stderrSnapshot.Trim();
            SetStatus("Capture interrompue");
            AppLog.WriteAlways("buffer unexpected stop: " + LastError);
        }
    }

    private void PumpAudio(Process ffmpeg, AudioCaptureService audio, Stream stdin, CancellationToken token)
    {
        var buffer = new byte[AudioChunkBytes];
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (ffmpeg.HasExited)
                {
                    break;
                }

                var read = audio.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    Array.Clear(buffer, 0, buffer.Length);
                    read = buffer.Length;
                }

                stdin.Write(buffer, 0, read);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LastError = ex.Message;
                AppLog.WriteAlways("audio pump: " + ex.Message);
                var exited = false;
                try { exited = ffmpeg.HasExited; } catch { exited = true; }
                if (ex is IOException or ObjectDisposedException || exited)
                {
                    if (IsRunning && Volatile.Read(ref _stopping) == 0 && !IsPausedForPower)
                    {
                        SetStatus("Erreur capture (pipe)");
                    }

                    break;
                }

                Thread.Sleep(20);
            }
        }
    }

    private void PruneSegments()
    {
        if (Volatile.Read(ref _prunePaused) != 0 || Volatile.Read(ref _saving) != 0)
        {
            return;
        }

        try
        {
            if (!Directory.Exists(_segmentDirectory))
            {
                return;
            }

            var files = Directory.GetFiles(_segmentDirectory, "seg_*.ts");
            if (files.Length == 0)
            {
                return;
            }

            var writing = files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).Last();
            foreach (var doomed in SegmentRetention.FilesToDelete(files, Volatile.Read(ref _bufferSeconds), writing))
            {
                TryDelete(doomed);
            }
        }
        catch
        {
            // ignore
        }
    }

    private void SetStatus(string status)
    {
        Status = status;
        StatusChanged?.Invoke();
    }

    private async Task DrainStderrAsync(StreamReader reader)
    {
        try
        {
            var buffer = new char[512];
            int n;
            while ((n = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                lock (_stderrTail)
                {
                    _stderrTail.Append(buffer, 0, n);
                    if (_stderrTail.Length > 2000)
                    {
                        _stderrTail.Remove(0, _stderrTail.Length - 1500);
                    }
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        try
        {
            var buffer = new char[1024];
            while (await reader.ReadAsync(buffer, 0, buffer.Length) > 0)
            {
                // discard
            }
        }
        catch
        {
            // ignore
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* still being written */ }
    }
}
