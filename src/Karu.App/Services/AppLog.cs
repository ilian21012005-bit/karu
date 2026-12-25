using System.IO;

namespace Karu.App.Services;

internal static class AppLog
{
    private const long MaxLogBytes = 1024 * 1024; // 1 MiB
    private static readonly object Gate = new();
    private static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Karu",
        "log.txt");
    private static readonly string BackupPathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Karu",
        "log.old.txt");

    /// <summary>Toujours écrit (Release inclus) — utile pour diagnostiquer les crashs de lancement.</summary>
    public static void Write(string message) => WriteAlways(message);

    public static void WriteAlways(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
                if (File.Exists(PathName) && new FileInfo(PathName).Length > MaxLogBytes)
                {
                    File.Move(PathName, BackupPathName, overwrite: true);
                }

                File.AppendAllText(PathName, DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
            }
        }
        catch
        {
            // ignore
        }
    }
}
