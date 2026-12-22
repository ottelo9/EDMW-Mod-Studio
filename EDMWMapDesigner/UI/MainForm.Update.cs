using System.Diagnostics;
using System.Text.Json;
using EDMWMapDesigner.Networking;

namespace EDMWMapDesigner.UI;

public sealed partial class MainForm
{
    private const string ReleasePage = "https://github.com/ottelo9/EDMW-Mod-Studio/releases/latest";

    private readonly DashboardDisplayLabel _versionLabel = new()
    {
        AutoSize = false,
        TextAlign = ContentAlignment.BottomLeft,
        Font = MedievalTheme.UiFont(9.5f, FontStyle.Bold),
        ForeColor = MedievalTheme.TextMuted,
        BackColor = Color.Transparent,
        Cursor = Cursors.Hand,
        AccessibleRole = AccessibleRole.PushButton
    };
    private readonly ToolTip _versionTip = new();
    private AppRelease? _availableUpdate;
    private CancellationTokenSource? _updateDownload;
    private bool _checkingForUpdate;
    private string? _downloadedUpdate;

    private void InitializeVersionLabel(Control parent)
    {
        parent.Controls.Add(_versionLabel);
        ShowVersion();
        _versionLabel.Click += async (_, _) => await UpdateFromVersionLabelAsync();
        FormClosing += (_, e) => { if (!e.Cancel) _updateDownload?.Cancel(); };
        FormClosed += (_, _) =>
        {
            _versionTip.Dispose();
            if (_downloadedUpdate is null) return;
            try { AppUpdater.StartInstallation(_downloadedUpdate); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                MessageBox.Show("The update could not be started. " + error.Message, "EDMW Mod Studio", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
    }

    private void ShowVersion(string? note = null)
    {
        var version = "Version " + AppUpdater.CurrentVersion;
        _versionLabel.Text = note ?? (_availableUpdate is null ? version : $"{version} · Update to {_availableUpdate.Version}");
        _versionLabel.ForeColor = _availableUpdate is null ? MedievalTheme.TextMuted : MedievalTheme.GoldBright;
        _versionLabel.AccessibleName = _versionLabel.Text;
        _versionTip.SetToolTip(_versionLabel, _updateDownload is not null ? "Cancel the download"
            : _availableUpdate is null ? "Check for updates" : "Download and install the update");
    }

    /// <summary>Quietly looks for an update after the start. Nothing is downloaded without a click.</summary>
    private async Task CheckForUpdateAtStartAsync()
    {
        _ = AppUpdater.CleanUpAsync();
        try { await FindUpdateAsync(); }
        catch (Exception error) when (IsUpdateFailure(error)) { /* Being offline is not worth a message. */ }
    }

    private async Task FindUpdateAsync()
    {
        if (_checkingForUpdate) return;
        _checkingForUpdate = true;
        try { _availableUpdate = await AppUpdater.CheckAsync(_onlineLifetime.Token); }
        finally
        {
            _checkingForUpdate = false;
            if (!_closingDesigner && !IsDisposed) ShowVersion();
        }
    }

    private async Task UpdateFromVersionLabelAsync()
    {
        if (_updateDownload is not null) { _updateDownload.Cancel(); return; }
        if (_checkingForUpdate || _closingDesigner) return;
        try
        {
            if (_availableUpdate is null)
            {
                ShowVersion("Checking for updates…");
                await FindUpdateAsync();
                if (_closingDesigner || IsDisposed) return;
                if (_availableUpdate is null)
                {
                    MedievalDialog.Show(this, $"Version {AppUpdater.CurrentVersion} is the latest version.", "No Update Available");
                    return;
                }
            }
            await InstallUpdateAsync(_availableUpdate);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsUpdateFailure(error))
        {
            if (!_closingDesigner && !IsDisposed)
                MedievalDialog.Show(this, "The update failed. " + error.Message, "Update", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task InstallUpdateAsync(AppRelease release)
    {
        if (!AppUpdater.CanInstall)
        {
            if (MedievalDialog.Show(this, $"Version {release.Version} is available, but this development build cannot update itself. Open the download page?",
                    "Update Available", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                using (Process.Start(new ProcessStartInfo(ReleasePage) { UseShellExecute = true })) { }
            return;
        }
        if (MedievalDialog.Show(this, $"Version {release.Version} is available. You have version {AppUpdater.CurrentVersion}.\n\n" +
                $"Download it ({release.Size / 1_000_000} MB) and restart Mod Studio?", "Update Available",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        string downloaded;
        using (var download = CancellationTokenSource.CreateLinkedTokenSource(_onlineLifetime.Token))
        {
            _updateDownload = download;
            try
            {
                ShowVersion("Downloading… 0 %");
                var progress = new Progress<int>(percent =>
                {
                    if (_updateDownload == download && !_closingDesigner) ShowVersion($"Downloading… {percent} %");
                });
                downloaded = await Task.Run(() => AppUpdater.DownloadAsync(release, progress, download.Token), download.Token);
            }
            finally
            {
                _updateDownload = null;
                if (!_closingDesigner && !IsDisposed) ShowVersion();
            }
        }
        if (_closingDesigner || IsDisposed) return;
        // Closing Mod Studio would end the network of a running online game.
        while (IsEdmwRunning())
            if (MedievalDialog.Show(this, "The update is ready. Close EDMW, then choose OK to restart Mod Studio.", "Update Ready",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
        if (_activeView != AppView.Home && MedievalDialog.Show(this, "The update is ready. Restart Mod Studio now?", "Update Ready",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _downloadedUpdate = downloaded;
        Close();
        // Still open when the user kept unsaved changes.
        if (!_closingDesigner) _downloadedUpdate = null;
    }

    private static bool IsUpdateFailure(Exception error) => error is HttpRequestException or IOException or UnauthorizedAccessException or
        InvalidDataException or InvalidOperationException or JsonException or KeyNotFoundException or OperationCanceledException;
}
