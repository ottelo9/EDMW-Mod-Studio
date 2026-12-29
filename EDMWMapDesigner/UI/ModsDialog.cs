using EDMWMapDesigner.Generation;

namespace EDMWMapDesigner.UI;

/// <summary>Lists the original game and the copies with a mod, and chooses which of them Mod Studio uses.</summary>
internal sealed class ModsDialog : Form
{
    private readonly ModLibrary _library;
    private readonly Func<string?> _selected;
    private readonly Action<string> _select;
    private readonly Func<bool> _gameRunning;
    private readonly Func<IWin32Window, InstalledMod, Task>? _share;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, AccessibleName = "Installed mods", Margin = Padding.Empty, ShowItemToolTips = true
    };
    private readonly Label _details = new() { Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false, ForeColor = MedievalTheme.TextMuted, Margin = new Padding(0, 8, 0, 0) };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false, ForeColor = MedievalTheme.TextSecondary, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
    private readonly Button _use;
    private readonly Button _addZip;
    private readonly Button _addFolder;
    private readonly Button _remove;
    private readonly Button _shareLan;
    private bool _busy;
    private bool _verificationMode;

    /// <param name="selected">The game folder that Mod Studio uses now.</param>
    /// <param name="select">Makes a folder the game folder.</param>
    /// <param name="share">Offers a mod to the other PCs in the local network.</param>
    internal ModsDialog(ModLibrary library, Func<string?> selected, Action<string> select, Func<bool> gameRunning,
        Func<IWin32Window, InstalledMod, Task>? share = null)
    {
        (_library, _selected, _select, _gameRunning, _share) = (library, selected, select, gameRunning, share);
        Text = "Mods";
        ClientSize = new Size(680, 430);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = MedievalTheme.UiFont();
        var layout = new MedievalBufferedTableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18, 14, 18, 14), ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(new Label
        {
            Text = "Each mod has its own copy of the game; the original game stays unchanged. In a multiplayer match, all players need the same mod with the same check number.",
            Dock = DockStyle.Fill, ForeColor = MedievalTheme.TextMuted, Margin = Padding.Empty
        }, 0, 0);
        _list.Columns.Add("Mod", 280);
        _list.Columns.Add("Version", 90);
        _list.Columns.Add("Check number", 130);
        _list.Columns.Add("In use", 100);
        MedievalDialogFrame.StyleListView(_list);
        layout.Controls.Add(_list, 0, 1);
        layout.Controls.Add(_details, 0, 2);
        layout.Controls.Add(_status, 0, 3);
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Margin = Padding.Empty, BackColor = Color.Transparent };
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (var width in new[] { 112, 122, 98, 140 }) actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122));
        Button Action(string text, int column, Action click)
        {
            var button = new Button { Text = text, Dock = DockStyle.Fill, Margin = new Padding(0, 6, column == 5 ? 0 : 8, 2) };
            MedievalTheme.StyleSecondaryButton(button);
            button.Click += (_, _) => click();
            actions.Controls.Add(button, column, 0);
            return button;
        }
        _addZip = Action("Add ZIP…", 0, () => _ = AddZipAsync());
        _addFolder = Action("Add folder…", 1, AddFolder);
        _remove = Action("Remove", 2, Remove);
        _shareLan = Action("Share on LAN…", 3, () => _ = ShareAsync());
        _use = Action("Use", 5, UseSelected);
        layout.Controls.Add(actions, 0, 4);
        _list.SelectedIndexChanged += (_, _) => ShowDetails();
        _list.ItemActivate += (_, _) => UseSelected();
        FormClosing += (_, _) => _lifetime.Cancel();
        MedievalDialogFrame.Apply(this, layout);
        // List columns are not part of the control tree that is scaled.
        foreach (ColumnHeader column in _list.Columns) column.Width = MedievalTheme.Scaled(column.Width);
        // Without this, Windows paints the rest of the header in white.
        void FillWidth()
        {
            var width = _list.ClientSize.Width - _list.Columns.Cast<ColumnHeader>().Skip(1).Sum(column => column.Width);
            if (width > 0 && _list.Columns[0].Width != width) _list.Columns[0].Width = width;
        }
        _list.ClientSizeChanged += (_, _) => FillWidth();
        FillWidth();
        Reload(_selected());
    }

    // The original game has no mod in its tag.
    private InstalledMod? SelectedMod => _list.SelectedItems.Count == 0 ? null : _list.SelectedItems[0].Tag as InstalledMod;
    private string? SelectedFolder => _list.SelectedItems.Count == 0 ? null : SelectedMod?.Folder ?? _library.GameFolder;

    private void Reload(string? highlight)
    {
        IReadOnlyList<InstalledMod> mods;
        var active = _selected();
        try { mods = _library.Load(active); }
        catch (Exception error) when (IsExpected(error))
        {
            ShowStatus(error.Message, true);
            mods = [];
        }
        _list.BeginUpdate();
        _list.Items.Clear();
        Add("Without mod", "", _library.GameFolder, null);
        foreach (var mod in mods) Add(mod.Name, mod.Version, mod.Folder, mod);
        _list.EndUpdate();
        ShowDetails();
        _ = ShowCheckNumbersAsync([.. _list.Items.Cast<ListViewItem>().Where(item => item.Tag is InstalledMod { Usable: true })]);

        void Add(string name, string version, string? folder, InstalledMod? mod)
        {
            var item = new ListViewItem([name, version, "", ModLibrary.Same(folder, active) ? "Yes" : ""]) { Tag = mod };
            if (mod is { Usable: false } || folder is null) item.ForeColor = MedievalTheme.TextMuted;
            _list.Items.Add(item);
            if (ModLibrary.Same(folder, highlight)) item.Selected = true;
        }
    }

    private async Task ShowCheckNumbersAsync(ListViewItem[] items)
    {
        foreach (var item in items)
        {
            var folder = ((InstalledMod)item.Tag!).Folder;
            string number;
            try { number = (await Task.Run(() => ModLibrary.Identify(folder))).CheckNumber; }
            catch (Exception error) when (IsExpected(error)) { number = "Not readable"; }
            if (IsDisposed) return;
            item.SubItems[2].Text = number;
        }
    }

    private void ShowDetails()
    {
        var mod = SelectedMod;
        _details.Text = _list.SelectedItems.Count == 0 ? "" : mod is null
            ? _library.GameFolder is { } game ? "The original game.\n" + game : "The folder of the original game is not known. Choose it in Settings."
            : (mod.Description.Length > 0 ? mod.Description + "\n" : "") + mod.Folder;
        var active = ModLibrary.Same(SelectedFolder, _selected());
        _use.Enabled = !_busy && SelectedFolder is not null && !active && mod is not { Usable: false };
        _use.Text = active ? "In use" : "Use";
        _remove.Enabled = !_busy && mod is not null;
        _shareLan.Enabled = !_busy && _share is not null && mod is { Usable: true };
        _addZip.Enabled = _addFolder.Enabled = !_busy;
    }

    private void ShowStatus(string text, bool warning = false)
    {
        _status.ForeColor = warning ? MedievalTheme.Error : MedievalTheme.TextSecondary;
        _status.Text = text;
    }

    private void UseSelected()
    {
        if (!_use.Enabled || SelectedFolder is not { } folder) return;
        var name = _list.SelectedItems[0].Text;
        _select(folder);
        Reload(folder);
        ShowStatus(SelectedMod is null ? "The game starts without a mod." : $"The game starts with \"{name}\".");
    }

    private void AddFolder()
    {
        if (!MedievalGameFolderDialog.Choose(this, _selected(), out var folder)) return;
        try
        {
            folder = _library.AddFolder(folder);
            Reload(folder);
            ShowStatus("The folder was added. Choose \"Use\" to play with this mod.");
        }
        catch (Exception error) when (IsExpected(error)) { ShowError(error.Message, "Could not add the mod"); }
    }

    private async Task AddZipAsync()
    {
        using var picker = new OpenFileDialog { Title = "Add a mod", Filter = "Mods (*.zip)|*.zip", CheckFileExists = true, RestoreDirectory = true };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        SetBusy(true);
        string? added = null;
        try
        {
            ShowStatus("Checking the ZIP file…");
            var plan = await Task.Run(() => _library.Prepare(picker.FileName));
            if (IsDisposed) return;
            ShowStatus("");
            if (MedievalDialog.Show(this, $"Add the mod \"{plan.Name}\"{(plan.Version.Length > 0 ? " " + plan.Version : "")}?\n\n" +
                    $"Mod Studio copies the game for it, which needs {ModLibrary.FormatSize(plan.Bytes)}:\n{plan.Target}\n\n" +
                    "Saved games are not copied. A mod changes how the game runs, so only add mods from people you trust.",
                    "Add mod", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var progress = new Progress<int>(percent => { if (!IsDisposed && _busy) ShowStatus($"Copying the game… {percent} %"); });
            added = await Task.Run(() => _library.Install(plan, progress, _lifetime.Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsExpected(error))
        {
            if (!IsDisposed)
            {
                ShowStatus("");
                ShowError(error.Message, "Could not add the mod");
            }
        }
        finally { if (!IsDisposed) SetBusy(false); }
        if (added is null || IsDisposed) return;
        Reload(added);
        ShowStatus("The mod was added. Choose \"Use\" to play with it.");
    }

    private async Task ShareAsync()
    {
        if (!_shareLan.Enabled || SelectedMod is not { } mod) return;
        SetBusy(true);
        ShowStatus("Comparing the mod with the original game…");
        try { await _share!(this, mod); }
        catch (Exception error) when (IsExpected(error)) { if (!IsDisposed) ShowError(error.Message, "Could not share the mod"); }
        finally
        {
            if (!IsDisposed)
            {
                SetBusy(false);
                ShowStatus("");
            }
        }
    }

    /// <summary>Shows a mod that was added or updated from another PC while this window is open.</summary>
    internal void RefreshMods()
    {
        if (!IsDisposed && !_busy) Reload(SelectedFolder);
    }

    private void Remove()
    {
        if (SelectedMod is not { } mod) return;
        var deletes = _library.DeletesFolder(mod);
        if (deletes && _gameRunning())
        {
            ShowError("Close EDMW before removing a mod.", "Remove mod");
            return;
        }
        if (MedievalDialog.Show(this, $"Remove the mod \"{mod.Name}\"?\n\n" + (deletes
                ? $"Its copy of the game is moved to the recycle bin, with the saved games, maps and civilization edits in it:\n{mod.Folder}\n\n" +
                  "If it is too large for the recycle bin, Windows deletes it permanently."
                : $"Only the entry is removed. The folder stays:\n{mod.Folder}"),
                "Remove mod", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try
        {
            // The list takes over the folder in use, so another one has to be chosen first.
            if (ModLibrary.Same(mod.Folder, _selected()))
            {
                if (_library.GameFolder is not { } game)
                {
                    ShowError("The folder of the original game is not known. Choose it in Settings first.", "Remove mod");
                    return;
                }
                _select(game);
            }
            _library.Remove(mod, ModLibrary.MoveToRecycleBin);
            ShowStatus("The mod was removed.");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsExpected(error)) { ShowError(error.Message, "Could not remove the mod"); }
        Reload(_selected());
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ShowDetails();
    }

    private void ShowError(string message, string title) => MedievalDialog.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static bool IsExpected(Exception error) => error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException;

    protected override bool ShowWithoutActivation => _verificationMode;

    /// <summary>Opens the window and the start screen outside the screen with example folders and saves pictures of them.</summary>
    internal static void Verify(string outputDirectory)
    {
        var output = Directory.CreateDirectory(outputDirectory).FullName;
        var root = Path.Combine(Path.GetTempPath(), "edmw-mods-ui-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Game(string name, string? definition)
            {
                var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
                File.WriteAllBytes(Path.Combine(folder, GameInstallationLocator.GameExecutableName), [0]);
                Directory.CreateDirectory(Path.Combine(folder, "Data", "db"));
                if (definition is not null) File.WriteAllText(Path.Combine(folder, "Data", "edmw-mod.json"), definition);
                return folder;
            }
            var original = Game("Game", null);
            var modded = Game("Game - Example", """{"version":1,"name":"Example & Test","modVersion":"1.2","description":"Adds units and a new age.","executable":"","patches":[]}""");
            var selected = original;
            var library = new ModLibrary(Path.Combine(root, "state", "mods.json"), root);
            library.AddFolder(modded);
            using (var dialog = new ModsDialog(library, () => selected, folder => selected = folder, () => false, (_, _) => Task.CompletedTask)
                   { _verificationMode = true, StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) })
            {
                dialog.Show();
                Pump(() => dialog._list.Items.Count == 2 && dialog._list.Items[1].SubItems[2].Text.Length == 9);
                Require(dialog._list.Items[0].SubItems[3].Text == "Yes" && !dialog._use.Enabled && !dialog._remove.Enabled, "The original game must be in use and cannot be removed.");
                dialog._list.Items[1].Selected = true;
                Application.DoEvents();
                Require(dialog._use.Enabled && dialog._remove.Enabled && dialog._shareLan.Enabled && dialog._details.Text.Contains("new age", StringComparison.Ordinal), "The mod cannot be chosen.");
                dialog._use.PerformClick();
                Pump(() => dialog._list.Items[1].SubItems[2].Text.Length == 9);
                Require(ModLibrary.Same(selected, modded) && ModLibrary.Same(library.GameFolder, original) &&
                    dialog._list.Items[1].SubItems[3].Text == "Yes" && dialog._list.Items[0].SubItems[3].Text == "", "The mod was not chosen.");
                foreach (var button in new[] { dialog._addZip, dialog._addFolder, dialog._remove, dialog._shareLan, dialog._use })
                    Require(button.Parent!.ClientRectangle.Contains(button.Bounds) &&
                        TextRenderer.MeasureText(button.Text, button.Font).Width <= button.Width, $"The button {button.Text} does not fit.");
                Snapshot(dialog, "mods.png");
            }
            var definition = $$"""{"version":1,"name":"Shared","modVersion":"1.0","executable":"{{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData([0]))}}","patches":[]}""";
            var shared = Game("Shared", definition);
            var first = library.CreateShare(shared);
            File.WriteAllText(Path.Combine(shared, "Data", "edmw-mod.json"), definition.Replace("1.0", "1.1", StringComparison.Ordinal));
            ModLanReviewDialog.Verify(first, library.CreateShare(shared), library, original, Snapshot);
            using var main = new MainForm(verificationMode: true) { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), ShowInTaskbar = false };
            main.Show();
            Application.DoEvents();
            var controls = All(main).ToArray();
            var choose = controls.Single(control => control.AccessibleName == "Choose a mod");
            var exit = controls.Single(control => control.AccessibleName == "Exit EDMW Mod Studio");
            Require(choose.Visible && !choose.Bounds.IntersectsWith(exit.Bounds) && choose.Parent!.ClientRectangle.Contains(exit.Bounds), "The Mods button is not visible on the start screen.");
            Snapshot(main, "home.png");
            main.Hide();
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

        void Snapshot(Control control, string name)
        {
            using var picture = new Bitmap(control.Width, control.Height);
            control.DrawToBitmap(picture, new Rectangle(Point.Empty, control.Size));
            picture.Save(Path.Combine(output, name));
        }
        static IEnumerable<Control> All(Control control) => control.Controls.Cast<Control>().SelectMany(child => All(child).Prepend(child));
        static void Pump(Func<bool> finished)
        {
            for (var attempt = 0; attempt < 250 && !finished(); attempt++) { Application.DoEvents(); Thread.Sleep(20); }
            Require(finished(), "The window did not finish in time.");
        }
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    /// <summary>Adds a real mod to a copy of a real game in a new folder, and compares it with an existing copy.</summary>
    internal static void VerifyInstallation(string archive, string game, string existing, string folder)
    {
        var library = new ModLibrary(Path.Combine(folder, "mods.json"), folder);
        library.Load(game);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var plan = library.Prepare(archive);
        Console.WriteLine($"{plan.Name}, {ModLibrary.FormatSize(plan.Bytes)}, would be placed in {plan.Target}");
        var target = library.Install(plan with { Target = Path.Combine(folder, "copy") });
        Console.WriteLine($"Copied in {watch.Elapsed.TotalSeconds:0.0} s");
        var (own, other) = (ModLibrary.Identify(target), ModLibrary.Identify(existing));
        Console.WriteLine($"Check numbers {own.CheckNumber} and {other.CheckNumber}");
        if (own != other) throw new InvalidOperationException("The new copy differs from the existing one.");
        library.Remove(library.Load(game).Single(), path => Directory.Delete(path, true));
        if (Directory.Exists(target)) throw new InvalidOperationException("The copy was not removed.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _lifetime.Cancel();
        base.Dispose(disposing);
    }
}
