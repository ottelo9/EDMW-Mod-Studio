using System.Net.Sockets;
using EDMWMapDesigner.Civilizations;
using EDMWMapDesigner.Generation;
using EDMWMapDesigner.Networking;

namespace EDMWMapDesigner.UI;

public sealed partial class MainForm
{
    private readonly DashboardDisplayLabel _modLabel = new()
    {
        AutoSize = false, TextAlign = ContentAlignment.BottomRight, Font = MedievalTheme.UiFont(9.5f, FontStyle.Bold), AutoEllipsis = true,
        BackColor = Color.Transparent, Cursor = Cursors.Hand, UseMnemonic = false, AccessibleRole = AccessibleRole.PushButton
    };

    private ModLanTransfer? _modLanTransfer;
    private ModsDialog? _modsDialog;

    private void ShowMods()
    {
        using (_modsDialog = new ModsDialog(ModLibrary.Default, FindGamePath, UseGameFolder, IsEdmwRunning, ShareModAsync)) _modsDialog.ShowDialog(this);
        _modsDialog = null;
        ShowActiveMod();
    }

    /// <summary>Receives mods together with maps; both use the same setting.</summary>
    private void StartModLanReceiver()
    {
        _modLanTransfer?.Dispose();
        _modLanTransfer = new ModLanTransfer(ReviewIncomingModAsync, Environment.MachineName);
        if (!_mapLanPreferences.ReceiveEnabled) return;
        try { _modLanTransfer.Start(); }
        catch (Exception error) when (error is SocketException or IOException or InvalidOperationException)
        { _status.Text = "Mods cannot be received over LAN: " + error.Message; }
    }

    private async Task ShareModAsync(IWin32Window owner, InstalledMod mod)
    {
        if (_modLanTransfer is not { } transfer) return;
        var package = await Task.Run(() => ModLibrary.Default.CreateShare(mod.Folder));
        if (_closingDesigner || IsDisposed) return;
        using var dialog = new LanExportStatusDialog("Share mod on LAN", (package.Version.Length > 0 ? $"{package.Name} {package.Version}" : package.Name) + $" ({package.CheckNumber})",
            transfer.DiscoverAsync, (peer, progress, token) => transfer.SendAsync(package, peer, progress, token));
        dialog.ShowDialog(owner);
    }

    private async Task<CivilizationLanDecision> ReviewIncomingModAsync(ModLanOffer offer, CancellationToken cancellationToken)
    {
        try
        {
            await _lanReviewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var completion = new TaskCompletionSource<CivilizationLanDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var closing = _onlineLifetime.Token.Register(() => completion.TrySetResult(new(CivilizationLanStatus.Denied, "Designer closed.")));
                BeginInvoke(() =>
                {
                    if (_closingDesigner || IsDisposed || cancellationToken.IsCancellationRequested)
                    {
                        completion.TrySetResult(new(CivilizationLanStatus.Denied, "Offer cancelled."));
                        return;
                    }
                    try
                    {
                        using var dialog = new ModLanReviewDialog(offer, ModLibrary.Default, FindGamePath(), IsEdmwRunning, cancellationToken);
                        // The sender gets the answer when the mod is installed, not when the user closes the window.
                        dialog.Decided += decision => completion.TrySetResult(decision);
                        dialog.ShowDialog(this);
                        completion.TrySetResult(dialog.Decision);
                        if (dialog.ChangedFolder is not { } folder) return;
                        _modsDialog?.RefreshMods();
                        if (!ModLibrary.Same(folder, FindGamePath())) return;
                        ShowActiveMod();
                        _refreshCustomMaps?.Invoke();
                        _civilizationEditorView?.LoadGameCatalog(folder);
                    }
                    catch (Exception error)
                    {
                        if (!completion.TrySetResult(new(CivilizationLanStatus.Failed, error.Message))) _status.Text = error.Message;
                    }
                });
                return await completion.Task.ConfigureAwait(false);
            }
            finally { _lanReviewGate.Release(); }
        }
        catch (OperationCanceledException) { return new(CivilizationLanStatus.Denied, "Offer cancelled."); }
        catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { return new(CivilizationLanStatus.Failed, error.Message); }
    }

    /// <summary>Shows on the start screen with which mod the game starts.</summary>
    private void ShowActiveMod()
    {
        string? name = null;
        try { if (FindGamePath() is { } folder && GameMod.IsInstalled(folder)) name = GameMod.ReadInfo(folder).Name; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { name = "not readable"; }
        _modLabel.Text = name is null ? "Without mod" : "Mod: " + name;
        _modLabel.ForeColor = name is null ? MedievalTheme.TextMuted : MedievalTheme.GoldBright;
        _modLabel.AccessibleName = _modLabel.Text;
        if (_launchButton is not null) _launchButton.ToolTipText = "Launch Empires: Dawn of the Modern World" + (name is null ? "" : $" with the mod {name}");
    }

    private void UseGameFolder(string folder)
    {
        _selectedGamePath = folder;
        try { GameInstallationLocator.SaveSelectedPath(folder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MedievalDialog.Show(this, "The folder will be used for this session.", "Preference Not Saved", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        _status.Text = "Game folder selected.";
        ShowActiveMod();
        _refreshCustomMaps?.Invoke();
        _civilizationInstalledEditsPanel?.RefreshInstalledPackages();
        // The editor keeps the folder of its project otherwise, and would install edits in the previous copy.
        _civilizationEditorView?.LoadGameCatalog(folder);
    }

    /// <summary>The mod of this PC, or null when its files cannot be read. That must not prevent the start.</summary>
    private static Task<GameModIdentity?> IdentifyModAsync(string gamePath) => Task.Run(() =>
    {
        try { return ModLibrary.Identify(gamePath); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    });

    /// <summary>
    /// Describes a different mod on another PC, or returns null. Versions of Mod Studio without this comparison send
    /// nothing, which only matters when this PC uses a mod.
    /// </summary>
    internal static string? DescribeModDifference(string player, GameModIdentity? own, GameModIdentity? other)
    {
        if (own is null) return null;
        if (other is null) return own == GameModIdentity.None ? null : $"{player} has a Mod Studio that does not report its mod; you use {own.DisplayName}.";
        return own.CheckNumber == other.CheckNumber ? null : $"{player} uses {other.DisplayName}, you use {own.DisplayName}.";
    }

    /// <summary>Asks before the game starts with another mod than the host has.</summary>
    private void ConfirmHostMod(string host, GameModIdentity? own, GameModIdentity? hostMod)
    {
        var difference = DescribeModDifference(host, own, hostMod);
        if (difference is null) return;
        if (_verificationMode || MedievalDialog.Show(this, difference + "\n\nThe match will most likely go out of sync. Start anyway?",
                "Different mods", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) return;
        throw new InvalidOperationException("The start was cancelled because the mods differ.");
    }

    internal static void VerifyModComparison()
    {
        var first = new GameModIdentity("A", "1111-1111");
        var second = new GameModIdentity("A", "2222-2222");
        if (DescribeModDifference("P", first, first) is not null || DescribeModDifference("P", GameModIdentity.None, null) is not null ||
            DescribeModDifference("P", GameModIdentity.None, GameModIdentity.None) is not null || DescribeModDifference("P", first, second) is null ||
            DescribeModDifference("P", first, null) is null || DescribeModDifference("P", GameModIdentity.None, first) is null)
            throw new InvalidOperationException("The mods of two players were compared incorrectly.");
        var launch = new OnlineGameClientLaunch(Guid.NewGuid(), "10.0.0.1", first);
        var frame = OnlineGameSessionProtocol.EncodeJson(OnlineGameSessionFrameType.LaunchClient, launch);
        if (!OnlineGameSessionProtocol.TryDecodeJson(frame, OnlineGameSessionFrameType.LaunchClient, out OnlineGameClientLaunch? read) || read != launch)
            throw new InvalidOperationException("The mod was not transferred to the other player.");
        var older = OnlineGameSessionProtocol.EncodeJson(OnlineGameSessionFrameType.LaunchClient, new { launch.SessionId, launch.HostVirtualIpv4 });
        if (!OnlineGameSessionProtocol.TryDecodeJson(older, OnlineGameSessionFrameType.LaunchClient, out read) || read!.Mod is not null)
            throw new InvalidOperationException("A message from an older Mod Studio was not read.");
    }
}
