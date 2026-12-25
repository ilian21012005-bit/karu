using System.Windows;
using System.Windows.Media;
using Karu.Core;

namespace Karu.App;

public partial class MainWindow
{
    public void SetStatus(string status)
    {
        StatusText.Text = status;
        var lower = status.ToLowerInvariant();
        var isError = lower.Contains("erreur") || lower.Contains("introuvable") ||
                      lower.Contains("indisponible") || lower.Contains("échoué") ||
                      lower.Contains("interrompue");
        var isWarning = lower.Contains("pause") || lower.Contains("focus") ||
                        lower.Contains("pseudo manquant") || lower.Contains("vérification");
        OcrHealthDot.Fill = isError
            ? (Brush)Application.Current.Resources["DangerBrush"]
            : isWarning
                ? new SolidColorBrush(Color.FromRgb(0xF0, 0xA0, 0x30))
                : status.StartsWith("Buffer actif", StringComparison.OrdinalIgnoreCase)
                    ? new SolidColorBrush(Color.FromRgb(0x3D, 0xC2, 0x72))
                    : new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
        UpdateStatusTooltip();
    }

    private void UpdateStatusTooltip()
    {
        var status = StatusText.Text;
        var hint = status switch
        {
            CaptureStatusText.WaitingForValorant => "Démarre Valorant. Karu lancera le buffer automatiquement.",
            CaptureStatusText.BufferActive => "Le buffer tourne. Appuie sur F9 pour enregistrer les dernières minutes.",
            CaptureStatusText.BufferDetectionOn => "Le buffer tourne et les clips automatiques sont prêts. F9 fonctionne aussi à tout moment.",
            CaptureStatusText.BufferNeedFocus => "Le buffer continue. Passe Valorant au premier plan pour activer la détection automatique.",
            CaptureStatusText.BufferMissingPlayer => "F9 reste disponible. Pour les clips automatiques, ajoute ton pseudo exact dans Réglages → Highlights.",
            CaptureStatusText.BufferPausedBattery => "Le buffer est suspendu pour économiser la batterie. Branche le PC ou désactive cette option dans Réglages → Capture.",
            "Encodeur introuvable" => "Karu ne trouve pas FFmpeg. Réinstalle Karu depuis la dernière version publiée, puis relance l’application.",
            "Encodeur indisponible" => "Vérifie que ton PC possède une carte NVIDIA compatible NVENC et que son pilote est à jour.",
            "Vérification du PC…" => "Karu vérifie que l’encodeur vidéo requis est disponible. Cela ne prend que quelques secondes.",
            _ when status.StartsWith("Buffer actif", StringComparison.OrdinalIgnoreCase) => "Le buffer tourne. Appuie sur F9 pour enregistrer les dernières minutes.",
            _ => "Détail : " + status
        };
        var ocr = OcrHealthText.Text;
        StatusIndicator.ToolTip = string.IsNullOrWhiteSpace(ocr) ? hint : hint + Environment.NewLine + Environment.NewLine + ocr;
    }

    public void SetPlayerNameBanner(bool show)
    {
        PlayerNameBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetOcrHealth(string line, DateTime utc)
    {
        var age = DateTime.UtcNow - utc;
        var fresh = age.TotalSeconds < 8;
        var preview = string.IsNullOrWhiteSpace(line)
            ? "(vide)"
            : line.Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (preview.Length > 48)
        {
            preview = preview[..45] + "…";
        }

        OcrHealthText.Text = fresh
            ? $"Killfeed : {preview}"
            : $"Killfeed : dernière lecture {FormatAgeShort(age)}";
        UpdateStatusTooltip();
    }

    public void RunKillfeedCalibration()
    {
        var win = new CalibrationWindow();
        win.ShowDialog();
        if (!win.Confirmed)
        {
            return;
        }

        _killX = win.NormX;
        _killY = win.NormY;
        _killW = win.NormW;
        _killH = win.NormH;
        CalibrationInfo.Text =
            $"Zone killfeed : {_killX:0%} , {_killY:0%} · {_killW:0%} × {_killH:0%}";
        RaiseSettingsChanged();
    }

    private static string FormatAgeShort(TimeSpan age)
    {
        if (age.TotalSeconds < 60) return $"il y a {(int)age.TotalSeconds}s";
        if (age.TotalMinutes < 60) return $"il y a {(int)age.TotalMinutes} min";
        return "il y a un moment";
    }

    private void Calibrate_OnClick(object sender, RoutedEventArgs e) => RunKillfeedCalibration();
}
