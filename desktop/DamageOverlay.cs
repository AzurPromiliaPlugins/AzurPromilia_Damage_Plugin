using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

internal sealed class DamageOverlay : Form
{
    private static readonly Color Surface = DamageTheme.Surface, Panel = DamageTheme.Panel,
        Border = DamageTheme.Border, Ink = DamageTheme.Ink, Muted = DamageTheme.Muted,
        Accent = DamageTheme.Accent, Warning = DamageTheme.Warning;
    private static readonly Color[] BarColors =
    {
        Accent, Color.FromArgb(132, 180, 255), Color.FromArgb(190, 153, 255),
        Color.FromArgb(244, 172, 118), Color.FromArgb(246, 153, 190), Color.FromArgb(139, 211, 163)
    };

    private readonly Font titleFont = new Font("Segoe UI Semibold", 13F);
    private readonly Font metricFont = new Font("Segoe UI Semibold", 15F);
    private readonly Font rowFont = new Font("Segoe UI", 9F);
    private readonly Font rateFont = new Font("Segoe UI Semibold", 10F);
    private readonly Font labelFont = new Font("Segoe UI Semibold", 8F);
    private readonly ListBox rows = new ListBox
    {
        AccessibleName = LocalText.Text("Damage ranking"), BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed,
        IntegralHeight = false, BackColor = Surface, ForeColor = Ink
    };
    private readonly Button closeButton = new Button
    {
        Text = "×", AccessibleName = LocalText.Text("Close DPS overlay"), FlatStyle = FlatStyle.Flat,
        ForeColor = Muted, BackColor = Surface, UseVisualStyleBackColor = false
    };
    private readonly Button previous = OverlayButton("‹  " + LocalText.Text("Previous"), LocalText.Text("Previous encounter"));
    private readonly Button next = OverlayButton(LocalText.Text("Next") + "  ›", LocalText.Text("Next encounter"));
    private readonly Button details = OverlayButton(LocalText.Text("Details"), LocalText.Text("Show damage details"));
    private readonly Button history = OverlayButton(LocalText.Text("History"), LocalText.Text("Combat history"));
    private readonly List<DamageSummary> encounters = new List<DamageSummary>();
    private readonly string positionPath;
    private readonly Timer positionTimer = new Timer { Interval = 250 };
    private Point savedPosition;
    private int encounterIndex = -1;
    private DamageSummary summary;
    private string state = "";
    private bool inputEnded;
    private bool inputError;
    private bool liveCapture;
    private bool equipmentInventoryReceived;
    private event Action InventoryStatusChanged;
    private float scale = 1;
    private int footerButtonsLeft;

    public DamageOverlay() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AzurPromilia", "DamageCounter", "footer-position.txt"))
    {
    }

    internal DamageOverlay(string positionPath)
    {
        this.positionPath = positionPath;
        Text = LocalText.Text("Azur Promilia Damage Counter");
        Name = "damageOverlay";
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        Opacity = 0.94;
        BackColor = Surface;
        DoubleBuffered = true;
        closeButton.FlatAppearance.BorderSize = 0;
        closeButton.FlatAppearance.MouseOverBackColor = Panel;
        closeButton.Font = titleFont;
        closeButton.Click += delegate { SavePosition(); Hide(); };
        rows.Font = rowFont;
        rows.DrawItem += DrawActor;
        rows.SelectedIndexChanged += delegate { UpdateButtons(); };
        rows.DoubleClick += delegate { ShowDetails(); };
        DamageTheme.Button(details, true);
        previous.Click += delegate { SelectEncounter(encounterIndex - 1); };
        next.Click += delegate { SelectEncounter(encounterIndex + 1); };
        details.Click += delegate { ShowDetails(); };
        history.Click += delegate { ShowHistory(false); };
        Controls.Add(rows);
        Controls.Add(closeButton);
        Controls.Add(previous);
        Controls.Add(next);
        Controls.Add(details);
        Controls.Add(history);

        using (var graphics = CreateGraphics())
            scale = graphics.DpiX / 96F;
        rows.ItemHeight = Pixels(32);
        MinimumSize = new Size(Pixels(440), Pixels(246));
        ClientSize = new Size(Pixels(515), Pixels(344));
        var workArea = Screen.PrimaryScreen.WorkingArea;
        var defaultPosition = new Point(workArea.Right - Width - Pixels(24), workArea.Top + Pixels(48));
        Location = RestorePosition(defaultPosition);
        savedPosition = Location;
        positionTimer.Tick += delegate { SavePosition(); };
        LocationChanged += delegate
        {
            if (Disposing || IsDisposed) return;
            positionTimer.Stop();
            if (Location != savedPosition) positionTimer.Start();
        };
        SizeChanged += delegate { LayoutControls(); Invalidate(); };
        LayoutControls();
        UpdateButtons();
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    private Point RestorePosition(Point fallback)
    {
        var position = fallback;
        var workArea = Screen.PrimaryScreen.WorkingArea;
        try
        {
            if (File.Exists(positionPath))
            {
                var coordinates = File.ReadAllText(positionPath).Split(',');
                int x, y;
                if (coordinates.Length == 2 && Int32.TryParse(coordinates[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x) &&
                    Int32.TryParse(coordinates[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y))
                {
                    position = new Point(x, y);
                    workArea = Screen.FromPoint(position).WorkingArea;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new Point(
            Math.Max(workArea.Left, Math.Min(position.X, workArea.Right - Width)),
            Math.Max(workArea.Top, Math.Min(position.Y, workArea.Bottom - Height)));
    }

    private void SavePosition()
    {
        positionTimer.Stop();
        if (Location == savedPosition || WindowState != FormWindowState.Normal) return;
        var position = Location;
        var temporary = positionPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(positionPath));
            File.WriteAllText(temporary, String.Format(CultureInfo.InvariantCulture, "{0},{1}", position.X, position.Y));
            try { File.Move(temporary, positionPath); }
            catch (IOException)
            {
                if (!File.Exists(positionPath)) throw;
                File.Replace(temporary, positionPath, null);
            }
            savedPosition = position;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel) SavePosition();
    }

    public void Begin(bool replay)
    {
        liveCapture = !replay;
        equipmentInventoryReceived = false;
        state = replay ? LocalText.Text("REPLAY") : LocalText.Text("LIVE");
        inputEnded = false;
        inputError = false;
        encounters.Clear();
        encounterIndex = -1;
        SetSummary(null);
    }

    public void AddEncounterUpdate(DamageSummary value)
    {
        var followLatest = encounterIndex == encounters.Count - 1;
        var index = encounters.FindIndex(item => item.EncounterId == value.EncounterId);
        if (index >= 0)
            encounters[index] = value;
        else
        {
            encounters.Add(value);
            if (encounters.Count > 32)
            {
                encounters.RemoveAt(0);
                encounterIndex = Math.Max(0, encounterIndex - 1);
            }
        }
        SelectEncounter(followLatest ? encounters.Count - 1 : encounterIndex);
    }

    private void SelectEncounter(int index)
    {
        if (index < 0 || index >= encounters.Count)
            return;
        encounterIndex = index;
        SetSummary(encounters[index]);
    }

    public void SetSummary(DamageSummary value)
    {
        summary = value;
        var top = rows.Items.Count > 0 ? rows.TopIndex : 0;
        var selected = rows.SelectedItem as DamageActor;
        rows.BeginUpdate();
        try
        {
            rows.Items.Clear();
            if (summary != null && summary.Actors.Length > 0)
            {
                rows.Items.AddRange(summary.Actors);
                rows.SelectedIndex = selected == null ? 0 :
                    Math.Max(0, Array.FindIndex(summary.Actors, actor => actor.Id == selected.Id));
                rows.TopIndex = Math.Min(top, summary.Actors.Length - 1);
            }
            rows.Visible = rows.Items.Count > 0;
        }
        finally { rows.EndUpdate(); }
        UpdateButtons();
        Invalidate();
    }

    public void End(int exitCode, bool stopped)
    {
        inputEnded = true;
        inputError = exitCode != 0 && !(stopped && exitCode == 2);
        state = inputError ? LocalText.Text("INPUT ERROR") : stopped ? LocalText.Text("STOPPED") : LocalText.Text("COMPLETE");
        Invalidate();
    }

    private int Pixels(int value) { return (int)Math.Round(value * scale); }

    private void LayoutControls()
    {
        rows.SetBounds(Pixels(14), Pixels(129), ClientSize.Width - Pixels(28), ClientSize.Height - Pixels(178));
        closeButton.SetBounds(ClientSize.Width - Pixels(37), Pixels(9), Pixels(26), Pixels(26));
        var footerTop = ClientSize.Height - Pixels(40);
        var edge = ClientSize.Width - Pixels(14);
        foreach (var button in new[] { details, history, next, previous })
        {
            var width = Math.Max(Pixels(58), TextRenderer.MeasureText(button.Text, button.Font).Width + Pixels(16));
            edge -= width;
            button.SetBounds(edge, footerTop, width, Pixels(31));
            edge -= Pixels(6);
        }
        footerButtonsLeft = edge;
    }

    private static Button OverlayButton(string label, string accessibleName)
    {
        var button = new FooterButton { Text = label, AccessibleName = accessibleName };
        DamageTheme.Button(button);
        return button;
    }

    private void UpdateButtons()
    {
        previous.Enabled = encounterIndex > 0;
        next.Enabled = encounterIndex >= 0 && encounterIndex < encounters.Count - 1;
        var actor = rows.SelectedItem as DamageActor;
        details.Enabled = actor != null && actor.Details.Length > 0;
        details.BackColor = details.Enabled ? Accent : Panel;
        details.ForeColor = details.Enabled ? Surface : Muted;
        details.FlatAppearance.BorderColor = details.Enabled ? Accent : Border;
    }

    public void ShowHistory(bool standalone)
    {
        var actor = rows.SelectedItem as DamageActor;
        var window = new HistoryWindow(summary == null ? null : summary.HistoryId,
            actor == null ? null : actor.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)) { Icon = Icon };
        if (liveCapture)
        {
            Action update = () => window.SetEquipmentInventoryStatus(equipmentInventoryReceived);
            update();
            InventoryStatusChanged += update;
            window.FormClosed += delegate { InventoryStatusChanged -= update; };
        }
        if (standalone)
        {
            window.FormClosed += delegate { Close(); };
            Hide();
            window.Show();
        }
        else window.Show(this);
    }

    public void EquipmentInventoryReceived()
    {
        if (equipmentInventoryReceived) return;
        equipmentInventoryReceived = true;
        if (InventoryStatusChanged != null) InventoryStatusChanged();
    }

    private void ShowDetails()
    {
        var actor = rows.SelectedItem as DamageActor;
        if (actor == null || actor.Details.Length == 0)
            return;
        var window = new Form { Text = actor.Name + " · " + LocalText.Format("Encounter {0}", summary.EncounterId), Icon = Icon,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(Pixels(760), Pixels(430)),
            MinimumSize = new Size(Pixels(560), Pixels(290)), BackColor = Surface, ForeColor = Ink };
        var header = new Panel { Dock = DockStyle.Top, Height = Pixels(76), BackColor = Panel };
        header.Controls.Add(new Panel { Dock = DockStyle.Left, Width = Pixels(4), BackColor = Accent });
        header.Controls.Add(new Label { Text = actor.Name, Left = Pixels(18), Top = Pixels(10),
            AutoSize = true, Font = titleFont, ForeColor = Ink });
        header.Controls.Add(new Label { Text = LocalText.Format("Encounter {0}", summary.EncounterId) + "   ·   " +
            FormatDps(actor.Dps) + " DPS   ·   " + FormatNumber(actor.Damage, "N0") + " " + LocalText.Text("Damage"),
            Left = Pixels(19), Top = Pixels(43), AutoSize = true, Font = rowFont, ForeColor = Muted });
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            BorderStyle = BorderStyle.None, HideSelection = false, OwnerDraw = true,
            BackColor = Surface, ForeColor = Ink, AccessibleName = LocalText.Text("Damage by source and action") };
        list.Columns.Add(LocalText.Text("Source"), Pixels(145));
        list.Columns.Add(LocalText.Text("Action"), Pixels(200));
        list.Columns.Add(LocalText.Text("Target"), Pixels(145));
        list.Columns.Add(LocalText.Text("Damage"), Pixels(95), HorizontalAlignment.Right);
        list.Columns.Add(LocalText.Text("Hits"), Pixels(62), HorizontalAlignment.Right);
        foreach (var detail in actor.Details)
        {
            var item = new ListViewItem(new[] { detail.Source, detail.IsTotal ? LocalText.Text("Source total") : detail.Action,
                detail.Target, detail.Damage.ToString("N0"), detail.Hits.ToString("N0") });
            item.Tag = detail.IsTotal;
            list.Items.Add(item);
        }
        DamageTheme.Table(list, rowFont, labelFont, Pixels(28), Pixels(9), 3, item => (bool)item.Tag);
        list.Resize += delegate
        {
            var textWidth = Math.Max(Pixels(300), list.ClientSize.Width - Pixels(174));
            list.Columns[0].Width = (int)(textWidth * .31);
            list.Columns[1].Width = (int)(textWidth * .40);
            list.Columns[2].Width = textWidth - list.Columns[0].Width - list.Columns[1].Width;
        };
        window.Controls.Add(list);
        window.Controls.Add(header);
        window.Show(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        var width = ClientSize.Width;
        var height = ClientSize.Height;
        using (var border = new Pen(Border))
        using (var accent = new SolidBrush(Accent))
        using (var panel = new SolidBrush(Panel))
        {
            g.DrawRectangle(border, 0, 0, width - 1, height - 1);
            g.FillRectangle(accent, Pixels(14), 0, Pixels(48), Pixels(2));
            g.FillRectangle(panel, Pixels(14), Pixels(43), width - Pixels(28), Pixels(58));
            g.DrawLine(border, Pixels(14), height - Pixels(45), width - Pixels(14), height - Pixels(45));
            g.DrawLine(border, width - Pixels(11), height - Pixels(4), width - Pixels(4), height - Pixels(11));
            g.DrawLine(border, width - Pixels(7), height - Pixels(4), width - Pixels(4), height - Pixels(7));
        }
        DrawText(g, LocalText.Text("Damage Meter"), titleFont, Ink, Pixels(15), Pixels(8), Pixels(190), Pixels(29));
        var stateColor = inputError ? Warning : inputEnded ? Muted : Accent;
        DrawText(g, "●  " + state, labelFont, stateColor, width - Pixels(151), Pixels(9), Pixels(107), Pixels(26), true);

        var metricWidth = (width - Pixels(28)) / 3;
        DrawMetric(g, Pixels(14), metricWidth, LocalText.Text("OBSERVED TIME"), summary == null ? "—" : FormatTime(summary.DurationNs));
        DrawMetric(g, Pixels(14) + metricWidth, metricWidth, LocalText.Text("TOTAL DPS"), FormatDps(summary == null ? null : summary.TotalDps));
        DrawMetric(g, Pixels(14) + 2 * metricWidth, metricWidth, LocalText.Text("TOTAL DAMAGE"),
            summary == null ? "—" : FormatNumber((double)summary.TotalDamage, "N0"));

        var tableWidth = rows.Visible ? rows.ClientSize.Width : rows.Width;
        DrawColumns(g, rows.Left, Pixels(103), tableWidth, Pixels(24), LocalText.Text("PLAYER"), "DPS", LocalText.Text("DAMAGE"), LocalText.Text("SHARE"), true);
        if (!rows.Visible)
        {
            var message = inputError ? LocalText.Text("The parser could not read the input.")
                : inputEnded || summary != null ? LocalText.Text("No player damage recorded.") : LocalText.Text("Waiting for player damage…");
            DrawText(g, message, rowFont, Muted, Pixels(22), Pixels(129), width - Pixels(44), height - Pixels(178));
        }
        var footer = summary == null ? LocalText.Text("No encounter")
            : LocalText.Format("Encounter {0}", summary.EncounterId) + " · " +
                (summary.Incomplete ? LocalText.Text("Incomplete capture") : LocalText.Text(summary.EndReason ?? "In progress"));
        if (summary != null && !String.IsNullOrEmpty(summary.HistoryError))
            footer = LocalText.Text("History could not be saved");
        DrawText(g, footer, labelFont, summary != null && (summary.Incomplete || !String.IsNullOrEmpty(summary.HistoryError)) ? Warning : Muted,
            Pixels(15), height - Pixels(39), footerButtonsLeft - Pixels(23), Pixels(29));
    }

    private void DrawMetric(Graphics g, int left, int width, string caption, string value)
    {
        DrawText(g, caption, labelFont, Muted, left + Pixels(10), Pixels(47), width - Pixels(20), Pixels(18));
        DrawText(g, value, metricFont, Ink, left + Pixels(10), Pixels(65), width - Pixels(20), Pixels(30));
    }

    private void DrawActor(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || summary == null)
            return;
        var actor = (DamageActor)rows.Items[e.Index];
        var color = BarColors[actor.Id % (ulong)BarColors.Length];
        var bounds = e.Bounds;
        var g = e.Graphics;
        var fill = (e.State & DrawItemState.Selected) != 0 ? Panel : Surface;
        using (var background = new SolidBrush(fill))
        using (var bar = new SolidBrush(Color.FromArgb(color.R / 4 + 18, color.G / 4 + 22, color.B / 4 + 34)))
        using (var marker = new SolidBrush(color))
        {
            g.FillRectangle(background, bounds);
            var barWidth = Math.Max(Pixels(2), (int)Math.Round(bounds.Width * ((double)actor.Damage / summary.Actors[0].Damage)));
            g.FillRectangle(bar, bounds.Left, bounds.Top, barWidth, bounds.Height - Pixels(3));
            g.FillRectangle(marker, bounds.Left, bounds.Top, Pixels(2), bounds.Height - Pixels(3));
        }
        DrawColumns(g, bounds.Left, bounds.Top, bounds.Width, bounds.Height - Pixels(3),
            (e.Index + 1).ToString("D2") + "   " + actor.Name,
            FormatDps(actor.Dps), FormatNumber(actor.Damage, "N0"),
            ((double)(actor.Damage / summary.TotalDamage)).ToString("P1"), false);
        e.DrawFocusRectangle();
    }

    private void DrawColumns(Graphics g, int left, int top, int width, int height, string actor,
        string dps, string damage, string share, bool heading)
    {
        var labelWidth = width - Pixels(216);
        DrawText(g, actor, heading ? labelFont : rowFont, heading ? Muted : Ink,
            left + Pixels(8), top, labelWidth - Pixels(12), height);
        DrawText(g, dps, heading ? labelFont : rateFont, heading ? Muted : Ink,
            left + labelWidth, top, Pixels(70), height, true);
        DrawText(g, damage, heading ? labelFont : rowFont, Muted,
            left + labelWidth + Pixels(73), top, Pixels(78), height, true);
        DrawText(g, share, heading ? labelFont : rowFont, Muted,
            left + labelWidth + Pixels(154), top, Pixels(54), height, true);
    }

    private static void DrawText(Graphics g, string text, Font font, Color color,
        int x, int y, int width, int height, bool alignRight = false)
    {
        var alignment = alignRight ? TextFormatFlags.Right : TextFormatFlags.Left;
        TextRenderer.DrawText(g, text, font, new Rectangle(x, y, width, height), color,
            alignment | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    private static string FormatDps(double? dps) { return dps.HasValue ? FormatNumber(dps.Value, "N1") : "—"; }

    private static string FormatNumber(double value, string format)
    {
        if (value >= 1e12)
            return (value / 1e12).ToString("0.##") + "T";
        if (value >= 1e9)
            return (value / 1e9).ToString("0.##") + "B";
        if (value >= 1e6)
            return (value / 1e6).ToString("0.##") + "M";
        return value.ToString(format);
    }

    private static string FormatTime(ulong ns)
    {
        var seconds = ns / 1000000000;
        return seconds < 3600 ? String.Format("{0:00}:{1:00}", seconds / 60, seconds % 60)
            : String.Format("{0}:{1:00}:{2:00}", seconds / 3600, seconds / 60 % 60, seconds % 60);
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg == 0x0232) SavePosition(); // WM_EXITSIZEMOVE
        if (message.Msg != 0x0084 || message.Result.ToInt32() != 1) // WM_NCHITTEST, HTCLIENT
            return;
        var packed = message.LParam.ToInt64();
        var point = PointToClient(new Point((short)(packed & 0xffff), (short)((packed >> 16) & 0xffff)));
        var edge = Pixels(6);
        var left = point.X < edge;
        var right = point.X >= ClientSize.Width - edge;
        if (point.Y < edge)
            message.Result = new IntPtr(left ? 13 : right ? 14 : 12); // top edges
        else if (point.Y >= ClientSize.Height - edge)
            message.Result = new IntPtr(left ? 16 : right ? 17 : 15); // bottom edges
        else if (left || right)
            message.Result = new IntPtr(left ? 10 : 11);
        else if (point.Y < Pixels(40))
            message.Result = new IntPtr(2); // HTCAPTION
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            positionTimer.Dispose();
            titleFont.Dispose();
            metricFont.Dispose();
            rowFont.Dispose();
            rateFont.Dispose();
            labelFont.Dispose();
        }
    }
}
