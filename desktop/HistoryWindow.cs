using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Record = System.Collections.Generic.Dictionary<string, object>;

internal sealed class HistoryWindow : Form
{
    private sealed class Fight
    {
        public string Path, Id, Caption;
        public override string ToString() { return Caption; }
    }

    private sealed class Picker
    {
        public readonly ComboBox Box = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
        public Fight Selected { get { return Box.SelectedItem as Fight; } }

        public void Select(string id)
        {
            var index = Box.Items.Cast<Fight>().ToList().FindIndex(f => f.Id == id);
            Box.SelectedIndex = index >= 0 ? index : Box.Items.Count == 0 ? -1 : 0;
        }
    }

    private readonly Picker first = new Picker(), second = new Picker();
    private readonly SplitContainer panes = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
        Panel2Collapsed = true };
    private readonly HistoryPanel left = new HistoryPanel { Dock = DockStyle.Fill },
        right = new HistoryPanel { Dock = DockStyle.Fill };
    private readonly TextBox search = new TextBox { Width = 150, BorderStyle = BorderStyle.FixedSingle,
        BackColor = DamageTheme.Panel, ForeColor = DamageTheme.Ink };
    private readonly ComboBox anchor = new ComboBox { Width = 84, DropDownStyle = ComboBoxStyle.DropDownList,
        FlatStyle = FlatStyle.Flat, BackColor = DamageTheme.Panel, ForeColor = DamageTheme.Ink };
    private readonly NumericUpDown rangeStart = TimeInput(), rangeEnd = TimeInput();
    private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 24, AutoEllipsis = true };
    private readonly Label inventory = new Label { Dock = DockStyle.Bottom, Height = 24, AutoEllipsis = true, Visible = false };
    private readonly System.Collections.Generic.List<Fight> opened = new System.Collections.Generic.List<Fight>();
    private HistoryArchive selected;
    private bool loading;
    private int loadVersion;
    private string initialPlayer;

    public HistoryWindow(string id, string actor)
    {
        Text = LocalText.Text("Combat history");
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(850, 430);
        ClientSize = new Size(1210, 800);
        BackColor = DamageTheme.Surface;
        ForeColor = DamageTheme.Ink;
        status.ForeColor = inventory.ForeColor = DamageTheme.Muted;
        status.Padding = inventory.Padding = new Padding(8, 0, 4, 0);
        initialPlayer = actor;
        var controls = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4) };
        controls.Controls.Add(search);
        search.AccessibleName = LocalText.Text("Search encounters");
        controls.Controls.Add(first.Box);
        AddButton(controls, "Refresh", delegate { RefreshList(SelectedId); });
        AddButton(controls, "Open file", OpenFile);
        AddButton(controls, "Export", Export);
        AddButton(controls, "Delete", Delete);
        var compare = new CheckBox { Text = LocalText.Text("Compare"), AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        controls.Controls.Add(compare);
        controls.Controls.Add(second.Box);
        foreach (var picker in new[] { first.Box, second.Box })
        {
            picker.FlatStyle = FlatStyle.Flat;
            picker.BackColor = DamageTheme.Panel;
            picker.ForeColor = DamageTheme.Ink;
        }
        controls.Controls.Add(anchor);
        foreach (var name in new[] { "Start", "First break", "Clear" }) anchor.Items.Add(LocalText.Text(name));
        anchor.SelectedIndex = 0;
        second.Box.Enabled = anchor.Enabled = false;
        controls.Controls.Add(new Label { Text = LocalText.Text("Range (s)"), AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
        controls.Controls.Add(rangeStart);
        controls.Controls.Add(rangeEnd);
        AddButton(controls, "Full range", ResetRange);
        panes.Panel1.Controls.Add(left);
        panes.Panel2.Controls.Add(right);
        Controls.Add(panes);
        Controls.Add(status);
        Controls.Add(inventory);
        Controls.Add(controls);
        first.Box.SelectedIndexChanged += delegate { LoadPanes(); };
        second.Box.SelectedIndexChanged += delegate { LoadPanes(); };
        anchor.SelectedIndexChanged += delegate { ResetRange(); };
        compare.CheckedChanged += delegate
        {
            panes.Panel2Collapsed = !compare.Checked;
            second.Box.Enabled = anchor.Enabled = compare.Checked;
            if (compare.Checked) panes.SplitterDistance = panes.Height / 2;
            LoadPanes();
        };
        rangeStart.ValueChanged += delegate { ApplyRange(); };
        rangeEnd.ValueChanged += delegate { ApplyRange(); };
        left.RangeSelected += SetRange;
        right.RangeSelected += SetRange;
        search.TextChanged += delegate { RefreshList(SelectedId); };
        Shown += delegate { RefreshList(id); };
    }

    public void SetEquipmentInventoryStatus(bool received)
    {
        inventory.Text = LocalText.Text(received ? "Equipment inventory received during this capture." :
            "Waiting for equipment inventory. Sign in with Damage Counter enabled.");
        inventory.Visible = true;
    }

    private string SelectedId { get { return first.Selected == null ? null : first.Selected.Id; } }

    private static NumericUpDown TimeInput()
    {
        return new NumericUpDown { DecimalPlaces = 2, Minimum = -1000000, Maximum = 1000000, Width = 82, Increment = .25m,
            BackColor = DamageTheme.Panel, ForeColor = DamageTheme.Ink };
    }

    private static void AddButton(Control parent, string title, Action action)
    {
        var button = new Button { Text = LocalText.Text(title), AutoSize = true };
        DamageTheme.Button(button);
        button.Click += delegate { action(); };
        parent.Controls.Add(button);
    }

    private static Fight Describe(string path)
    {
        var archive = HistoryArchive.Read(path, false);
        var map = HistoryArchive.Text(archive.Manifest, "map_id");
        var timestamp = archive.Start > 0 ? archive.Start : HistoryArchive.Integer(archive.Manifest, "recorded_ns");
        var date = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(timestamp / 100).ToLocalTime();
        var actors = HistoryArchive.Array(HistoryArchive.Map(archive.Manifest, "summary"), "actors").OfType<Record>();
        return new Fight { Path = path, Id = HistoryArchive.Text(archive.Manifest, "id"),
            Caption = date.ToString("g") + "  ·  " + LocalText.Format("Map {0}", map.Length == 0 ? "—" : map) +
                (archive.Partial ? "  ·  " + LocalText.Text("Partial capture") : "") + "  ·  " +
                String.Join(", ", actors.Select(row => HistoryArchive.Text(row, "name"))) };
    }

    private void RefreshList(string id)
    {
        var comparison = second.Selected == null ? null : second.Selected.Id;
        loading = true;
        first.Box.Items.Clear();
        second.Box.Items.Clear();
        try
        {
            var folder = HistoryArchive.Folder;
            var files = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.azurfight").Concat(Directory.EnumerateFiles(folder, "*.partial"))
                : Enumerable.Empty<string>();
            var fights = opened.Concat(files.Select(path =>
            {
                try { return Describe(path); }
                catch (IOException) { return null; }
                catch (InvalidDataException) { return null; }
                catch (ArgumentOutOfRangeException) { return null; }
            }).Where(f => f != null)).GroupBy(f => f.Id).Select(group => group.First())
                .OrderByDescending(f => File.Exists(f.Path) ? File.GetLastWriteTimeUtc(f.Path) : DateTime.MinValue);
            foreach (var fight in fights)
                if (fight.Caption.IndexOf(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0)
                {
                    first.Box.Items.Add(fight);
                    second.Box.Items.Add(fight);
                }
            first.Select(id);
            second.Select(comparison);
        }
        catch (IOException error) { status.Text = error.Message; }
        catch (UnauthorizedAccessException error) { status.Text = error.Message; }
        finally { loading = false; }
        LoadPanes();
    }

    private async void LoadPanes()
    {
        if (loading) return;
        var version = ++loadVersion;
        var fight = first.Selected;
        var comparison = panes.Panel2Collapsed ? null : second.Selected;
        selected = null;
        left.Visible = right.Visible = false;
        status.Text = LocalText.Text("No encounters found");
        if (fight == null) return;
        status.Text = LocalText.Text("Loading encounter…");
        try
        {
            var reports = await Task.Run(() =>
            {
                var report = HistoryArchive.Read(fight.Path, true);
                return new[] { report, comparison == null ? null :
                    comparison.Path == fight.Path ? report : HistoryArchive.Read(comparison.Path, true) };
            });
            if (IsDisposed || version != loadVersion) return;
            selected = reports[0];
            left.LoadEncounter(selected, initialPlayer);
            left.Visible = true;
            if (reports[1] != null)
            {
                right.LoadEncounter(reports[1], initialPlayer);
                right.Visible = true;
            }
            status.Text = selected.Partial ? LocalText.Text("Partial capture · Refresh to read new events") : first.Selected.Caption;
            ResetRange();
        }
        catch (IOException error) { if (!IsDisposed && version == loadVersion) status.Text = error.Message; }
        catch (InvalidDataException error) { if (!IsDisposed && version == loadVersion) status.Text = error.Message; }
        catch (UnauthorizedAccessException error) { if (!IsDisposed && version == loadVersion) status.Text = error.Message; }
    }

    private string TimeAnchor { get { return new[] { "Start", "First break", "Clear" }[anchor.SelectedIndex]; } }

    private void ResetRange()
    {
        var a = left.Offset(TimeAnchor);
        var b = right.Visible ? right.Offset(TimeAnchor) : a;
        SetRange(Math.Min(-a, -b), Math.Max(left.Duration - a, right.Visible ? right.Duration - b : 0));
    }

    private void SetRange(double a, double b)
    {
        loading = true;
        rangeStart.Value = Math.Max(rangeStart.Minimum, Math.Min(rangeStart.Maximum, (decimal)Math.Floor(a * 100) / 100));
        rangeEnd.Value = Math.Max(rangeEnd.Minimum, Math.Min(rangeEnd.Maximum, (decimal)Math.Ceiling(b * 100) / 100));
        loading = false;
        ApplyRange();
    }

    private void ApplyRange()
    {
        if (loading || selected == null || rangeEnd.Value < rangeStart.Value) return;
        left.SetRange((double)rangeStart.Value, (double)rangeEnd.Value, left.Offset(TimeAnchor));
        if (right.Visible)
            right.SetRange((double)rangeStart.Value, (double)rangeEnd.Value, right.Offset(TimeAnchor));
    }

    private void OpenFile()
    {
        using (var dialog = new OpenFileDialog { Filter = "Azur Promilia encounter (*.azurfight)|*.azurfight" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var fight = Describe(dialog.FileName);
                opened.RemoveAll(item => item.Id == fight.Id);
                opened.Add(fight);
                search.Clear();
                RefreshList(fight.Id);
            }
            catch (IOException error) { status.Text = error.Message; }
            catch (InvalidDataException error) { status.Text = error.Message; }
            catch (UnauthorizedAccessException error) { status.Text = error.Message; }
        }
    }

    private void Export()
    {
        if (selected == null) return;
        using (var dialog = new SaveFileDialog { Filter = "Azur Promilia encounter (*.azurfight)|*.azurfight",
            FileName = SelectedId + ".azurfight" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { selected.Export(dialog.FileName); status.Text = LocalText.Text("Encounter exported"); }
            catch (IOException error) { status.Text = error.Message; }
            catch (UnauthorizedAccessException error) { status.Text = error.Message; }
        }
    }

    private void Delete()
    {
        var fight = first.Selected;
        if (fight == null || !String.Equals(Path.GetDirectoryName(Path.GetFullPath(fight.Path)),
            Path.GetFullPath(HistoryArchive.Folder), StringComparison.OrdinalIgnoreCase)) return;
        if (Path.GetExtension(fight.Path) == ".partial" && selected != null)
        {
            try
            {
                using (var process = System.Diagnostics.Process.GetProcessById((int)HistoryArchive.Integer(selected.Manifest, "pid")))
                    if (!process.HasExited) return;
            }
            catch (ArgumentException) { }
        }
        if (MessageBox.Show(this, LocalText.Text("Delete this saved encounter?"), Text, MessageBoxButtons.YesNo) != DialogResult.Yes)
            return;
        try { File.Delete(fight.Path); RefreshList(null); }
        catch (IOException error) { status.Text = error.Message; }
        catch (UnauthorizedAccessException error) { status.Text = error.Message; }
    }
}
