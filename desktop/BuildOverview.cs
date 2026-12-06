using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Record = System.Collections.Generic.Dictionary<string, object>;

internal sealed class BuildOverview : UserControl
{
    private const int TalentRows = 4;
    private const int TalentColumns = 2;
    private const int TalentRowHeight = 25;
    private static readonly Color[] TalentAccents =
    {
        DamageTheme.Border, ColorTranslator.FromHtml("#C3535D"), ColorTranslator.FromHtml("#EF8787"),
        ColorTranslator.FromHtml("#619ED4"), ColorTranslator.FromHtml("#B261D4"),
        ColorTranslator.FromHtml("#E19B56"), ColorTranslator.FromHtml("#FE5A4A")
    };

    private readonly DamageIcons icons = new DamageIcons();
    private readonly TableLayoutPanel stack = new TableLayoutPanel
    {
        Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
        Padding = new Padding(16, 10, 16, 10)
    };
    private readonly Font strong = new Font("Segoe UI Semibold", 11f);
    private readonly Font small = new Font("Segoe UI", 8f);
    private readonly Font badge = new Font("Segoe UI Semibold", 8f);
    private readonly ToolTip portraits = new ToolTip();
    private readonly HashSet<string> expandedPlayers = new HashSet<string>(StringComparer.Ordinal);

    public BuildOverview()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        BackColor = DamageTheme.Surface;
        ForeColor = DamageTheme.Ink;
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(stack);
    }

    public void ResetExpandedPlayers() { expandedPlayers.Clear(); }

    public void SetPlayers(IEnumerable<KeyValuePair<string, Record>> builds, string localPlayer)
    {
        SuspendLayout();
        stack.SuspendLayout();
        try
        {
            portraits.RemoveAll();
            foreach (var child in stack.Controls.Cast<Control>().ToArray()) child.Dispose();
            stack.RowStyles.Clear();
            stack.RowCount = 0;
            foreach (var build in builds) AppendPlayer(build.Key, build.Value, build.Key != localPlayer);
            if (stack.RowCount == 0) Append(stack, BuildUnavailable());
        }
        finally
        {
            stack.ResumeLayout(true);
            ResumeLayout(true);
        }
    }

    private void AppendPlayer(string id, Record build, bool showEquipment)
    {
        var name = HistoryArchive.Text(build, "name");
        if (name.Length == 0) name = id;
        var heading = new Button { AccessibleName = name, Font = strong, Dock = DockStyle.Fill, Height = 38,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 8, 0), UseMnemonic = false,
            Margin = new Padding(0, stack.RowCount == 0 ? 0 : 6, 0, 4) };
        DamageTheme.Button(heading);
        Append(stack, heading);
        var bodyRow = stack.RowCount++;
        var style = new RowStyle(SizeType.Absolute, 0);
        stack.RowStyles.Add(style);
        TableLayoutPanel body = null;
        Action update = delegate
        {
            var expanded = expandedPlayers.Contains(id);
            heading.Text = (expanded ? "⌄   " : "›   ") + name;
            heading.AccessibleDescription = LocalText.Text(expanded ? "Collapse build" : "Expand build");
            if (expanded && body == null)
            {
                body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty };
                body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var slots = HistoryArchive.Array(build, "slots").OfType<Record>().ToArray();
                if (slots.Length == 0) Append(body, BuildUnavailable());
                foreach (var slot in slots) Append(body, Pair(slot, showEquipment));
                stack.Controls.Add(body, 0, bodyRow);
            }
            if (body != null) body.Visible = expanded;
            style.Height = expanded ? body.RowStyles.Cast<RowStyle>().Sum(row => row.Height) : 0;
            stack.PerformLayout();
        };
        heading.Click += delegate
        {
            if (!expandedPlayers.Remove(id)) expandedPlayers.Add(id);
            update();
        };
        update();
    }

    private Control BuildUnavailable()
    {
        var message = Caption(LocalText.Text("Build data unavailable"), Font, DamageTheme.Muted);
        message.Height = 28;
        return message;
    }

    private static void Append(TableLayoutPanel table, Control control)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, control.Height + control.Margin.Vertical));
        table.Controls.Add(control, 0, row);
    }

    private Control Pair(Record slot, bool showEquipment)
    {
        var hero = HistoryArchive.Map(slot, "character");
        var kibo = HistoryArchive.Map(slot, "kibo");
        var heroStats = BuildDetails.TotalAttributes(hero, false);
        var petStats = BuildDetails.TotalAttributes(kibo, true);
        var talents = BuildDetails.KiboTalentSlots(kibo, TalentRows * TalentColumns);
        var portraitHeight = 147 + (talents.Length == 0 ? 0 : TalentRows * TalentRowHeight);
        var statsHeight = Math.Max(portraitHeight, 63 + 41 * Math.Max(StatRows(heroStats, 4), StatRows(petStats, 3)));
        var pair = new TableLayoutPanel { ColumnCount = 2, RowCount = showEquipment ? 2 : 1, Dock = DockStyle.Top,
            Height = statsHeight, Margin = new Padding(0, 0, 0, 13) };
        pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
        pair.RowStyles.Add(new RowStyle(SizeType.Absolute, statsHeight));
        pair.Controls.Add(UnitCard(slot, false, heroStats, 4, showEquipment), 0, 0);
        pair.Controls.Add(UnitCard(slot, true, petStats, 3, false, talents), 1, 0);
        if (showEquipment)
        {
            var equipment = EquipmentStrip(hero);
            var equipmentHeight = equipment.Height + equipment.Margin.Vertical;
            pair.Height += equipmentHeight;
            pair.RowStyles.Add(new RowStyle(SizeType.Absolute, equipmentHeight));
            pair.Controls.Add(equipment, 0, 1);
            pair.SetColumnSpan(equipment, 2);
        }
        return pair;
    }

    private static int StatRows(KeyValuePair<string, string>[] values, int columns)
    {
        return Math.Max(1, (values.Length + columns - 1) / columns);
    }

    private Control UnitCard(Record slot, bool companion, KeyValuePair<string, string>[] attributes, int columns,
        bool showEquipment, BuildDetails.KiboTalent[] talents = null)
    {
        var unit = HistoryArchive.Map(slot, companion ? "kibo" : "character");
        var type = companion ? "Kibo" : "Character";
        var name = GameNames.SlotName(slot, companion);
        if (name.Length == 0 || name == "—") name = LocalText.Text(type);
        var identity = GameNames.UnitConfigId(unit, companion);
        var level = First(unit, companion ? new[] { "lv", "level" } : new[] { "hero_lv", "hero_level", "lv" });
        var grade = companion ? "" : HistoryArchive.Text(unit, "hero_grade");
        var rank = First(unit, companion ? new[] { "rank" } : new[] { "hero_rank", "rank" });
        var card = new Panel { BackColor = DamageTheme.Panel, Dock = DockStyle.Fill,
            Margin = companion ? new Padding(4, 0, 0, 0) : new Padding(0, 0, 4, 0), Padding = new Padding(12, 10, 12, 10) };
        card.Paint += delegate(object sender, PaintEventArgs e)
        {
            ControlPaint.DrawBorder(e.Graphics, card.ClientRectangle, DamageTheme.Border, ButtonBorderStyle.Solid);
        };
        var hasTalents = talents != null && talents.Length > 0;
        var identityPanel = new Panel { Dock = DockStyle.Left, Width = hasTalents ? 204 : 104, Padding = new Padding(0, 0, 8, 0) };
        var label = Caption(name, badge, companion ? DamageTheme.Ink : BuildDetails.CharacterNameColor(identity));
        label.Dock = DockStyle.Top;
        label.TextAlign = ContentAlignment.MiddleCenter;
        label.Height = 29;
        var elements = BuildDetails.PortraitElements(identity, companion);
        var portrait = new BuildPortrait(icons, companion ? "kibo" : "hero", identity, name, level, grade, elements, badge)
        {
            ForeColor = label.ForeColor
        };
        portraits.SetToolTip(portrait, portrait.AccessibleName);
        if (hasTalents) identityPanel.Controls.Add(KiboTalentGrid(talents));
        identityPanel.Controls.Add(label);
        identityPanel.Controls.Add(portrait);

        var heading = "Total attributes";
        if (attributes.Length == 0)
        {
            attributes = RecordedSetup(unit, companion, showEquipment).ToArray();
            heading = "Total attributes unavailable";
        }
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 0, 0) };
        var caption = Caption(LocalText.Text(type) + (rank.Length == 0 ? "" : "  ·  " +
            LocalText.Text("Ascension rank") + " " + rank), badge, DamageTheme.Accent);
        caption.Dock = DockStyle.Top;
        caption.Height = 24;
        var rows = StatRows(attributes, columns);
        var grid = new TableLayoutPanel { ColumnCount = columns, RowCount = rows, Dock = DockStyle.Top,
            Height = rows * 41, Margin = Padding.Empty };
        for (var i = 0; i < columns; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
        for (var i = 0; i < rows; i++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
        for (var index = 0; index < attributes.Length; index++)
        {
            var stat = attributes[index];
            var cell = new Panel { BackColor = DamageTheme.Surface, Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 5, 4), Padding = new Padding(7, 0, 5, 0) };
            var key = Caption(stat.Key, small, DamageTheme.Muted);
            key.Dock = DockStyle.Top;
            key.Height = 18;
            var value = Caption(stat.Value, badge, DamageTheme.Ink);
            value.Dock = DockStyle.Fill;
            portraits.SetToolTip(key, stat.Key + "  ·  " + stat.Value);
            portraits.SetToolTip(value, stat.Key + "  ·  " + stat.Value);
            cell.Controls.Add(value);
            cell.Controls.Add(key);
            grid.Controls.Add(cell, index % columns, index / columns);
        }
        if (attributes.Length != 0)
        {
            body.Controls.Add(grid);
            var subtitle = Caption(LocalText.Text(heading), small, DamageTheme.Muted);
            subtitle.Dock = DockStyle.Top;
            subtitle.Height = 19;
            body.Controls.Add(subtitle);
        }
        else
        {
            var missing = Caption(LocalText.Text(heading), small, DamageTheme.Muted);
            missing.Dock = DockStyle.Top;
            missing.Height = 32;
            body.Controls.Add(missing);
        }
        body.Controls.Add(caption);
        card.Controls.Add(body);
        card.Controls.Add(identityPanel);
        return card;
    }

    private Control KiboTalentGrid(BuildDetails.KiboTalent[] talents)
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Height = TalentRows * TalentRowHeight, Margin = Padding.Empty,
            RowCount = TalentRows, ColumnCount = TalentColumns, AccessibleName = LocalText.Text("Genes")
        };
        for (var column = 0; column < TalentColumns; ++column)
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / TalentColumns));
        for (var row = 0; row < TalentRows; ++row)
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, TalentRowHeight));
        for (var index = 0; index < talents.Length; ++index)
        {
            var talent = talents[index];
            var accent = talent != null && talent.Rarity > 0 && talent.Rarity < TalentAccents.Length
                ? TalentAccents[talent.Rarity] : DamageTheme.Border;
            var surface = DamageTheme.Surface;
            var cell = Caption(talent == null ? "—" : talent.Name, small,
                talent == null ? DamageTheme.Muted : DamageTheme.Ink);
            cell.BackColor = talent == null ? surface : Color.FromArgb(
                (surface.R * 5 + accent.R) / 6, (surface.G * 5 + accent.G) / 6, (surface.B * 5 + accent.B) / 6);
            cell.Dock = DockStyle.Fill;
            cell.Margin = new Padding(0, 1, 4, 3);
            cell.Padding = new Padding(7, 0, 3, 0);
            cell.Paint += delegate(object sender, PaintEventArgs args)
            {
                ControlPaint.DrawBorder(args.Graphics, cell.ClientRectangle, accent, ButtonBorderStyle.Solid);
                if (talent != null) DamageTheme.Fill(args.Graphics, new Rectangle(0, 3, 2, Math.Max(0, cell.Height - 6)), accent);
            };
            if (talent == null) cell.AccessibleName = LocalText.Text("Empty slot");
            else portraits.SetToolTip(cell, talent.Name);
            grid.Controls.Add(cell, index % TalentColumns, index / TalentColumns);
        }
        return grid;
    }

    private Control EquipmentStrip(Record hero)
    {
        var equipment = BuildDetails.Equipment(hero);
        var panel = new Panel { Dock = DockStyle.Fill, Height = 164, Margin = new Padding(0, 5, 0, 0),
            BackColor = DamageTheme.Panel, Padding = new Padding(12, 3, 7, 7) };
        var slots = new TableLayoutPanel { ColumnCount = 6, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
        slots.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (var position = 0; position < 6; ++position)
        {
            slots.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 6));
            var name = BuildDetails.EquipmentSlotName(position);
            var key = position.ToString(CultureInfo.InvariantCulture);
            var entry = equipment == null ? null : equipment.Nodes[key];
            var tile = EquipmentTile(name, entry, position == 0);
            slots.Controls.Add(tile, position, 0);
        }
        var label = Caption(equipment == null ? LocalText.Text("Equipment") : equipment.Text, badge, DamageTheme.Accent);
        label.Height = 25;
        panel.Controls.Add(slots);
        panel.Controls.Add(label);
        return panel;
    }

    private Control EquipmentTile(string slot, TreeNode entry, bool essence)
    {
        var unavailable = LocalText.Text("Item details unavailable");
        var stats = entry == null ? new string[0] : entry.Nodes.Cast<TreeNode>()
            .SelectMany(node => node.Nodes.Cast<TreeNode>())
            .Select(node => node.Text).ToArray();
        var preview = "";
        var hasDetails = stats.Length > 0;
        if (essence)
        {
            var prefix = slot + "  ·  ";
            preview = entry != null && entry.Text.StartsWith(prefix, StringComparison.Ordinal)
                ? entry.Text.Substring(prefix.Length) : stats.Length > 0 ? LocalText.Text("Recorded stats") : unavailable;
            hasDetails = entry != null && entry.Nodes.Cast<TreeNode>().Any(node => node.Text != unavailable);
        }
        else if (!hasDetails)
            preview = entry != null && entry.Nodes.Count > 0 ? entry.Nodes[0].Text : unavailable;
        var progress = entry == null ? null : entry.Tag as BuildDetails.SoulEssenceProgress;
        var tile = new EquipmentOverviewTile(slot, preview, stats, progress, essence ? icons : null,
            small, badge, hasDetails);
        if (entry != null && !entry.ForeColor.IsEmpty) tile.ForeColor = entry.ForeColor;
        if (hasDetails)
        {
            tile.Click += delegate { ShowEquipment(entry); };
            portraits.SetToolTip(tile, EquipmentTooltip(entry));
        }
        return tile;
    }

    private static string EquipmentTooltip(TreeNode entry)
    {
        var rows = entry.Nodes.Cast<TreeNode>().SelectMany(node => new[] { node.Text }
            .Concat(node.Nodes.Cast<TreeNode>().Select(child => "   " + child.Text))).Take(19);
        return String.Join(Environment.NewLine, new[] { entry.Text }.Concat(rows));
    }

    private void ShowEquipment(TreeNode entry)
    {
        var owner = FindForm();
        var window = new Form { Text = entry.Text, Icon = owner == null ? null : owner.Icon,
            BackColor = DamageTheme.Surface, ForeColor = DamageTheme.Ink,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(460, 370), MinimumSize = new Size(330, 240) };
        var heading = Caption(entry.Text, strong, entry.ForeColor.IsEmpty ? DamageTheme.Ink : entry.ForeColor);
        heading.Height = 40;
        heading.Padding = new Padding(12, 0, 10, 0);
        var tree = new TreeView { BorderStyle = BorderStyle.None, ShowNodeToolTips = true, Dock = DockStyle.Fill,
            BackColor = DamageTheme.Surface, ForeColor = DamageTheme.Ink, LineColor = DamageTheme.Border };
        foreach (TreeNode child in entry.Nodes) tree.Nodes.Add((TreeNode)child.Clone());
        tree.ExpandAll();
        window.Controls.Add(tree);
        window.Controls.Add(heading);
        window.Show(this);
    }

    private static string First(Record row, string[] fields)
    {
        return fields.Select(field => HistoryArchive.Text(row, field)).FirstOrDefault(value => value.Length > 0) ?? "";
    }

    private static IEnumerable<KeyValuePair<string, string>> RecordedSetup(Record unit, bool companion, bool showEquipment)
    {
        if (companion) yield break;
        var gear = Math.Max(HistoryArchive.Array(unit, "equipment").Length, HistoryArchive.Array(unit, "oinfo").Length);
        var slots = HistoryArchive.Array(unit, "oguid").Count(id => id != null && Convert.ToString(id) != "0");
        var essence = HistoryArchive.Integer(unit, "wguid") > 0 || HistoryArchive.Map(unit, "winfo").Count > 0;
        var gifts = Math.Max(HistoryArchive.Array(unit, "rune_ids").Length, HistoryArchive.Array(unit, "star_gifts").Length);
        var skills = Math.Max(HistoryArchive.Array(unit, "system_skill_levels").Length,
            HistoryArchive.Array(HistoryArchive.Map(unit, "skills"), "skills").Length);
        if (showEquipment && (gear > 0 || slots > 0 || essence))
            yield return Metric("Equipment", Math.Max(gear, slots) + (essence ? 1 : 0));
        if (gifts > 0) yield return Metric("Star Gifts", gifts);
        if (skills > 0) yield return Metric("Skills", skills);
    }

    private static KeyValuePair<string, string> Metric(string label, int value)
    {
        return new KeyValuePair<string, string>(LocalText.Text(label), value.ToString());
    }

    private static Label Caption(string text, Font font, Color color)
    {
        return new Label { Text = text, Font = font, ForeColor = color, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Top, UseMnemonic = false };
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        icons.Dispose();
        strong.Dispose();
        small.Dispose();
        badge.Dispose();
        portraits.Dispose();
    }
}

internal sealed class EquipmentOverviewTile : Button
{
    private readonly string slot, preview;
    private readonly string[] stats;
    private readonly BuildDetails.SoulEssenceProgress progress;
    private readonly DamageIcons essenceIcons;
    private readonly Font small, strong;
    private bool hovering;

    public EquipmentOverviewTile(string slot, string preview, string[] stats, BuildDetails.SoulEssenceProgress progress,
        DamageIcons essenceIcons, Font small, Font strong, bool clickable)
    {
        this.slot = slot;
        this.preview = preview;
        this.stats = stats;
        this.progress = progress;
        this.essenceIcons = essenceIcons;
        this.small = small;
        this.strong = strong;
        AccessibleName = essenceIcons == null ? slot : slot + "  ·  " + preview;
        AccessibleDescription = stats.Length == 0 ? preview : String.Join("  ·  ", stats);
        if (progress != null)
        {
            var level = progress.Level.Length == 0 ? "" : LocalText.Format("Level {0}", progress.Level);
            var grade = progress.Grade.Length == 0 ? "" : LocalText.Text("Grade") + " " + progress.Grade;
            AccessibleDescription = String.Join("  ·  ", new[] { level, grade }.Where(value => value.Length > 0));
        }
        Dock = DockStyle.Fill;
        Margin = new Padding(0, 0, 5, 0);
        Enabled = TabStop = clickable;
        DoubleBuffered = true;
        DamageTheme.Button(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var fill = Enabled && (hovering || Focused) ? DamageTheme.Raised : DamageTheme.Surface;
        e.Graphics.Clear(fill);
        if (Enabled)
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Focused ? DamageTheme.Accent : DamageTheme.Border,
                ButtonBorderStyle.Solid);
        var width = Width - 14;
        DamageTheme.Text(e.Graphics, slot, essenceIcons == null ? strong : small, DamageTheme.Muted,
            new Rectangle(7, 3, width - (Enabled ? 14 : 0), 18));
        if (essenceIcons != null)
        {
            var size = Math.Max(2, Math.Min(70, Width - 14));
            var box = new Rectangle((Width - size) / 2, 20, size, size);
            essenceIcons.Draw(e.Graphics, box, "essence", progress == null ? "" : progress.Id, preview, strong);
            if (progress != null) BuildPortrait.DrawProgression(e.Graphics, box, progress.Level, progress.Grade, small, ForeColor);
            DamageTheme.Text(e.Graphics, preview, strong, ForeColor, new Rectangle(7, 92, width, 18),
                TextFormatFlags.HorizontalCenter);
        }
        else if (stats.Length == 0)
            DamageTheme.Text(e.Graphics, preview, small, DamageTheme.Muted, new Rectangle(7, 30, width, 18));
        else
        {
            var shown = Math.Min(stats.Length, Math.Max(0, (Height - 30) / 20));
            for (var index = 0; index < shown; ++index)
                DamageTheme.Text(e.Graphics, stats[index], small, DamageTheme.Ink,
                    new Rectangle(7, 30 + index * 20, width, 18));
        }
        if (Enabled)
            DamageTheme.Text(e.Graphics, "›", strong, DamageTheme.Accent,
                new Rectangle(Width - 17, essenceIcons == null ? 3 : 21, 12, 18),
                TextFormatFlags.HorizontalCenter);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovering = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovering = false; Invalidate(); }
}

internal sealed class BuildPortrait : Control
{
    private readonly DamageIcons icons;
    private readonly string kind, id, label, level, grade;
    private readonly string[] elements;
    private readonly Font badge;
    private readonly Font mark = new Font("Segoe UI Semibold", 16f);

    public BuildPortrait(DamageIcons icons, string kind, string id, string label, string level, string grade, string[] elements, Font badge)
    {
        this.icons = icons;
        this.kind = kind;
        this.id = id;
        this.label = label;
        this.level = level;
        this.grade = grade;
        this.elements = elements;
        this.badge = badge;
        AccessibleName = label + (level.Length == 0 ? "" : " " + LocalText.Format("Level {0}", level)) +
            (grade.Length == 0 ? "" : " " + LocalText.Text("Attunement") + " " + grade);
        var elementNames = String.Join(" / ", elements.Select(BuildDetails.ElementName).Where(name => name.Length > 0));
        if (elementNames.Length > 0) AccessibleName += "  ·  " + elementNames;
        DoubleBuffered = true;
        Dock = DockStyle.Top;
        Height = 94;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var size = Math.Min(Width, Height) - 2;
        if (size < 2) return;
        var box = new Rectangle((Width - size) / 2, 1, size, size);
        icons.Draw(e.Graphics, box, kind, id, label, mark);
        icons.DrawElementIcons(e.Graphics, box, elements);
        DrawProgression(e.Graphics, box, level, grade, badge, ForeColor);
    }

    public static void DrawProgression(Graphics graphics, Rectangle box, string level, string grade, Font badge, Color gradeColor)
    {
        if (level.Length == 0 && grade.Length == 0) return;
        var strip = new Rectangle(box.X + 1, box.Bottom - 19, box.Width - 2, 18);
        DamageTheme.Fill(graphics, strip, DamageTheme.Surface);
        if (level.Length > 0)
            DamageTheme.Text(graphics, LocalText.Format("Lv. {0}", level), badge,
                DamageTheme.Ink, new Rectangle(strip.X + 3, strip.Y, grade.Length == 0 ? strip.Width - 6 : strip.Width * 3 / 5, strip.Height));
        if (grade.Length > 0)
            DamageTheme.Text(graphics, "★ " + grade, badge, gradeColor,
                new Rectangle(strip.X + strip.Width / 2, strip.Y, strip.Width / 2 - 3, strip.Height), TextFormatFlags.Right);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) mark.Dispose();
        base.Dispose(disposing);
    }
}
