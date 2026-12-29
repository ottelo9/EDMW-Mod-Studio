using EDMWMapDesigner.Civilizations;
using EDMWMapDesigner.Generation;

namespace EDMWMapDesigner.UI;

/// <summary>Asks before a mod from another PC in the local network is added or updated, and does it.</summary>
internal sealed class ModLanReviewDialog : Form
{
    private readonly ModLanOffer _offer;
    private readonly ModLibrary _library;
    private readonly string? _selected;
    private readonly Func<bool> _gameRunning;
    private readonly bool _verificationMode;
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "edmw-mod-" + Guid.NewGuid().ToString("N") + ".zip");
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationTokenRegistration _withdrawal;
    private readonly Label _text = new() { Dock = DockStyle.Fill, UseMnemonic = false, AutoEllipsis = true, ForeColor = MedievalTheme.Text, Margin = Padding.Empty };
    private readonly Label _status = new() { Dock = DockStyle.Fill, UseMnemonic = false, AutoEllipsis = true, ForeColor = MedievalTheme.TextSecondary, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
    private readonly Button _accept;
    private readonly Button _deny;
    private ModInstallPlan? _plan;
    private bool _working;
    private bool _finished;

    internal ModLanReviewDialog(ModLanOffer offer, ModLibrary library, string? selected, Func<bool> gameRunning,
        CancellationToken offerCancellation = default, bool verificationMode = false)
    {
        (_offer, _library, _selected, _gameRunning, _verificationMode) = (offer, library, selected, gameRunning, verificationMode);
        Text = "Mod from another PC";
        ClientSize = new Size(560, 330);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = MedievalTheme.UiFont();
        var layout = new MedievalBufferedTableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18, 14, 18, 14), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(new Label
        {
            Text = Title(offer.Package.Name, offer.Package.Version), Dock = DockStyle.Fill, ForeColor = MedievalTheme.GoldBright, Font = MedievalTheme.DisplayFont(17),
            AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty
        }, 0, 0);
        layout.Controls.Add(_text, 0, 1);
        layout.Controls.Add(_status, 0, 2);
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty, BackColor = Color.Transparent };
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
        Button Action(string text, int column, Action click)
        {
            var button = new Button { Text = text, Dock = DockStyle.Fill, Margin = new Padding(8, 6, 0, 2) };
            MedievalTheme.StyleSecondaryButton(button);
            button.Click += (_, _) => click();
            actions.Controls.Add(button, column, 0);
            return button;
        }
        _deny = Action("Deny", 1, Close);
        _accept = Action("Update", 2, () => _ = AcceptAsync());
        _accept.Enabled = false;
        layout.Controls.Add(actions, 0, 3);
        MedievalDialogFrame.Apply(this, layout);
        _text.Text = "From " + offer.SenderAddress;
        CancelButton = _deny;
        Shown += (_, _) => _ = CheckAsync();
        FormClosing += (_, args) =>
        {
            // An update takes only moments and is always finished. Copying the game can be cancelled.
            if (!_working) return;
            args.Cancel = true;
            if (_plan is { Update: false }) _lifetime.Cancel();
        };
        _withdrawal = offerCancellation.Register(() =>
        {
            try { BeginInvoke(() => { if (!_working && !_finished) Close(); }); }
            catch (InvalidOperationException) { }
        });
        if (offerCancellation.IsCancellationRequested) Shown += (_, _) => Close();
    }

    public CivilizationLanDecision Decision { get; private set; } = new(CivilizationLanStatus.Denied, "Declined.");

    public event Action<CivilizationLanDecision>? Decided;

    /// <summary>The folder of the mod that was added or updated.</summary>
    public string? ChangedFolder { get; private set; }

    protected override bool ShowWithoutActivation => _verificationMode;

    private static string Title(string name, string version) => version.Length > 0 ? $"{name} {version}" : name;

    private async Task CheckAsync()
    {
        ShowStatus("Checking…");
        try
        {
            var plan = await Task.Run(() =>
            {
                File.WriteAllBytes(_archive, _offer.Package.Archive);
                return _library.PrepareShare(_archive, _offer.Package.CheckNumber, _selected);
            });
            if (IsDisposed) { DeleteArchive(); return; }
            _plan = plan;
            var source = $"From {_offer.SenderAddress}, check number {plan.CheckNumber}\n";
            if (plan.Update && plan.InstalledCheckNumber == plan.CheckNumber)
            {
                _text.Text = source + "\nThis PC already has the same mod.";
                Finish("", new(CivilizationLanStatus.Installed, "The PC already has the same mod."));
                return;
            }
            const string trust = "A mod changes how the game runs, so only accept mods from people you trust.";
            _text.Text = plan.Update
                ? $"{source}Installed: {(plan.InstalledVersion is { Length: > 0 } version ? $"version {version}, " : "")}check number {plan.InstalledCheckNumber}\n\n" +
                  $"The files of the mod are replaced in:\n{plan.Target}\n\nSaved games and your own maps stay. {trust}"
                : $"{source}\nMod Studio copies the game for this mod, which needs {ModLibrary.FormatSize(plan.Bytes)}:\n{plan.Target}\n\n{trust}";
            _accept.Text = plan.Update ? "Update" : "Add";
            _accept.Enabled = true;
            ShowStatus("");
        }
        catch (Exception error) when (IsExpected(error)) { if (!IsDisposed) Finish(error.Message, new(CivilizationLanStatus.Failed, error.Message), true); }
    }

    private async Task AcceptAsync()
    {
        if (_working || _finished || _plan is not { } plan) return;
        if (_gameRunning())
        {
            ShowStatus("Close EDMW first.", true);
            return;
        }
        _working = true;
        _accept.Enabled = false;
        _deny.Enabled = !plan.Update;
        _deny.Text = "Cancel";
        try
        {
            if (plan.Update)
            {
                ShowStatus("Updating…");
                await Task.Run(() => _library.Update(plan));
                ChangedFolder = plan.Target;
            }
            else
            {
                var progress = new Progress<int>(percent => { if (!IsDisposed && _working) ShowStatus($"Copying the game… {percent} %"); });
                ChangedFolder = await Task.Run(() => _library.Install(plan, progress, _lifetime.Token));
            }
            _working = false;
            Finish(plan.Update ? "The mod was updated." : "The mod was added. Choose it under Mods to play with it.", new(CivilizationLanStatus.Installed));
        }
        catch (OperationCanceledException)
        {
            _working = false;
            Close();
        }
        catch (Exception error) when (IsExpected(error))
        {
            _working = false;
            Finish(error.Message, new(CivilizationLanStatus.Failed, error.Message), true);
        }
    }

    private void Finish(string text, CivilizationLanDecision decision, bool warning = false)
    {
        _finished = true;
        Decision = decision;
        ShowStatus(text, warning);
        _accept.Visible = false;
        _deny.Enabled = true;
        _deny.Text = "Close";
        Decided?.Invoke(decision);
    }

    private void ShowStatus(string text, bool warning = false)
    {
        _status.ForeColor = warning ? MedievalTheme.Error : MedievalTheme.TextSecondary;
        _status.Text = text;
    }

    private static bool IsExpected(Exception error) => error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException;

    private void DeleteArchive()
    {
        try { File.Delete(_archive); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _withdrawal.Dispose();
            DeleteArchive();
        }
        base.Dispose(disposing);
    }

    /// <summary>Lets the window add and then update a mod outside the screen, and saves pictures of it.</summary>
    internal static void Verify(ModSharePackage first, ModSharePackage second, ModLibrary library, string game, Action<Control, string> snapshot)
    {
        Run(first, "add", "Add", "The mod was added.");
        Run(second, "update", "Update", "The mod was updated.");
        Run(second, "same", null, "");

        void Run(ModSharePackage package, string name, string? button, string result)
        {
            using var dialog = new ModLanReviewDialog(new(package, "192.168.178.20"), library, game, () => false, verificationMode: true)
                { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) };
            dialog.Show();
            Pump(() => dialog._accept.Enabled || dialog._finished);
            if (button is not null && (dialog._accept.Text != button || !dialog._accept.Enabled)) throw new InvalidOperationException("The offer was not understood: " + dialog._status.Text);
            if (TextRenderer.MeasureText(dialog._text.Text, dialog._text.Font, dialog._text.ClientSize, TextFormatFlags.WordBreak).Height > dialog._text.Height)
                throw new InvalidOperationException("The text of the offer does not fit.");
            snapshot(dialog, $"mod-lan-{name}.png");
            // Outside a message loop, a direct click would continue on another thread.
            if (button is not null) dialog.BeginInvoke(dialog._accept.PerformClick);
            Pump(() => dialog._finished);
            if (dialog.Decision.Status != CivilizationLanStatus.Installed || !dialog._status.Text.StartsWith(result, StringComparison.Ordinal) ||
                (dialog.ChangedFolder is null) != (button is null)) throw new InvalidOperationException("The mod was not taken over: " + dialog._status.Text);
        }
        static void Pump(Func<bool> finished)
        {
            for (var attempt = 0; attempt < 250 && !finished(); attempt++) { Application.DoEvents(); Thread.Sleep(20); }
            if (!finished()) throw new InvalidOperationException("The window did not finish in time.");
        }
    }
}
