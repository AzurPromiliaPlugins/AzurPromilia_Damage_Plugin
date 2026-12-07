using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Windows.Forms;
using System.Collections.Generic;

internal static class DamageTheme
{
    public static readonly Color Surface = Color.FromArgb(17, 24, 38);
    public static readonly Color Panel = Color.FromArgb(26, 36, 54);
    public static readonly Color Raised = Color.FromArgb(35, 50, 72);
    public static readonly Color Border = Color.FromArgb(55, 72, 93);
    public static readonly Color Ink = Color.FromArgb(241, 248, 252);
    public static readonly Color Muted = Color.FromArgb(171, 193, 212);
    public static readonly Color Accent = Color.FromArgb(101, 228, 204);
    public static readonly Color Warning = Color.FromArgb(255, 202, 126);
    public static readonly Color Gold = Color.FromArgb(255, 210, 112);

    public static Color RarityColor(long tier)
    {
        switch (tier)
        {
            case 3: return Color.FromArgb(127, 185, 255);
            case 4: return Color.FromArgb(206, 165, 255);
            case 5: return Gold;
            default: return Ink;
        }
    }

    public static void Button(Button button, bool primary = false)
    {
        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(147, 242, 224) : Raised;
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(83, 190, 171) : Border;
        button.ForeColor = primary ? Surface : Ink;
        button.BackColor = primary ? Accent : Panel;
        button.AutoEllipsis = true;
    }

    public static void Text(Graphics graphics, string value, Font font, Color color, Rectangle box,
        TextFormatFlags alignment = TextFormatFlags.Left)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        TextRenderer.DrawText(graphics, value, font, box, color, alignment | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    public static void Fill(Graphics graphics, Rectangle bounds, Color color)
    {
        using (var brush = new SolidBrush(color)) graphics.FillRectangle(brush, bounds);
    }

    public static void Line(Graphics graphics, Color color, int x, int y, int endX, int endY)
    {
        using (var pen = new Pen(color)) graphics.DrawLine(pen, x, y, endX, endY);
    }

    public static void Tabs(TabControl tabs)
    {
        tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
        tabs.Padding = new Point(12, 5);
        tabs.DrawItem += delegate(object sender, DrawItemEventArgs e)
        {
            var active = tabs.SelectedIndex == e.Index;
            Fill(e.Graphics, e.Bounds, active ? Panel : Surface);
            if (active) Fill(e.Graphics, new Rectangle(e.Bounds.X, e.Bounds.Bottom - 2, e.Bounds.Width, 2), Accent);
            Text(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, active ? Ink : Muted,
                Rectangle.Inflate(e.Bounds, -5, 0), TextFormatFlags.HorizontalCenter);
        };
    }

    public static void Table(ListView list, Font textFont, Font headerFont, int rowHeight,
        int padding, int numericColumn, Func<ListViewItem, bool> emphasize = null)
    {
        list.OwnerDraw = true;
        list.GridLines = false;
        list.Font = textFont;
        list.BorderStyle = BorderStyle.None;
        list.HideSelection = false;
        var icons = new ImageList { ImageSize = new Size(1, Math.Min(256, rowHeight)) };
        list.SmallImageList = icons;
        list.Disposed += delegate { icons.Dispose(); };
        list.DrawColumnHeader += delegate(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            Fill(e.Graphics, e.Bounds, Raised);
            Text(e.Graphics, e.Header.Text, headerFont, Muted, Rectangle.Inflate(e.Bounds, -padding, 0),
                e.ColumnIndex >= numericColumn ? TextFormatFlags.Right : TextFormatFlags.Left);
            Line(e.Graphics, Border, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        };
        list.DrawSubItem += delegate(object sender, DrawListViewSubItemEventArgs e)
        {
            var strong = emphasize != null && emphasize(e.Item);
            var fill = e.Item.Selected ? Raised : strong || e.ItemIndex % 2 != 0 ? Panel : Surface;
            var cell = e.Bounds;
            if (e.ColumnIndex == 0) cell.Width = list.Columns[0].Width;
            Fill(e.Graphics, cell, fill);
            if ((strong || e.Item.Selected) && e.ColumnIndex == 0)
                Fill(e.Graphics, new Rectangle(cell.X, cell.Y, 3, cell.Height), Accent);
            Text(e.Graphics, e.SubItem.Text, textFont, strong ? Accent : Ink, Rectangle.Inflate(cell, -padding, 0),
                e.ColumnIndex >= numericColumn ? TextFormatFlags.Right : TextFormatFlags.Left);
        };
    }
}

internal sealed class FooterButton : Button
{
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Enabled) { base.OnPaint(e); return; }
        e.Graphics.Clear(DamageTheme.Surface);
        ControlPaint.DrawBorder(e.Graphics, ClientRectangle, DamageTheme.Border, ButtonBorderStyle.Solid);
        DamageTheme.Text(e.Graphics, Text, Font, DamageTheme.Muted, Rectangle.Inflate(ClientRectangle, -4, 0),
            TextFormatFlags.HorizontalCenter);
    }
}

internal sealed class DamageIcons : IDisposable
{
    private static readonly Color[] Tints =
    {
        Color.FromArgb(36, 101, 103), Color.FromArgb(50, 78, 138), Color.FromArgb(108, 65, 130),
        Color.FromArgb(140, 75, 66), Color.FromArgb(51, 99, 68), Color.FromArgb(122, 91, 45)
    };
    private readonly Dictionary<string, Image> images = new Dictionary<string, Image>(StringComparer.Ordinal);
    private readonly string directory = IconDirectory();
    private readonly Stream archiveStream;
    private readonly ZipArchive archive;

    public DamageIcons()
    {
        // The release embeds its artwork so it works without a separate icons folder.
        var stream = typeof(DamageIcons).Assembly.GetManifestResourceStream("icons.zip");
        if (stream == null) return;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read);
            archiveStream = stream;
        }
        catch (InvalidDataException)
        {
            stream.Dispose();
        }
    }

    private static string IconDirectory()
    {
        var assembly = typeof(DamageIcons).Assembly.Location;
        var plugins = String.IsNullOrEmpty(assembly) ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plugins") :
            Path.GetDirectoryName(assembly);
        return Path.Combine(plugins, "icons");
    }

    private Image Find(string kind, string id, bool allowZero = false)
    {
        uint number;
        if (!UInt32.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out number) || (number == 0 && !allowZero)) return null;
        var key = kind + "-" + number.ToString(CultureInfo.InvariantCulture);
        Image image;
        if (images.TryGetValue(key, out image)) return image;
        try
        {
            var file = new FileInfo(Path.Combine(directory, key + ".png"));
            if (file.Exists && file.Length <= 1024 * 1024)
            {
                using (var input = file.OpenRead())
                using (var decoded = Image.FromStream(input, false, true))
                    if (decoded.Width <= 1024 && decoded.Height <= 1024) image = new Bitmap(decoded);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        if (image == null) image = LoadFromArchive(key);
        images.Add(key, image);
        return image;
    }

    private Image LoadFromArchive(string key)
    {
        if (archive == null) return null;
        try
        {
            var entry = archive.GetEntry(key + ".png");
            if (entry == null || entry.Length > 1024 * 1024) return null;
            using (var input = entry.Open())
            using (var decoded = Image.FromStream(input, false, true))
                if (decoded.Width <= 1024 && decoded.Height <= 1024) return new Bitmap(decoded);
        }
        catch (IOException) { }
        catch (InvalidDataException) { }
        catch (ArgumentException) { }
        return null;
    }

    public void Draw(Graphics graphics, Rectangle box, string kind, string id, string label, Font font)
    {
        var image = Find(kind, id);
        var hash = 0u;
        foreach (var c in kind + id + (id.Length == 0 ? label : "")) hash = unchecked(hash * 31 + c);
        DamageTheme.Fill(graphics, box, image == null && kind != "essence" ? Tints[hash % (uint)Tints.Length] : DamageTheme.Panel);
        if (image != null)
            DrawScaledImage(graphics, image, box);
        else if (kind != "essence")
        {
            var mark = Monogram(label);
            if (kind == "skill")
                DamageTheme.Text(graphics, mark, font, DamageTheme.Ink, box, TextFormatFlags.HorizontalCenter);
            else
                DrawPortraitGlyph(graphics, box, kind == "kibo", mark, font);
        }
        using (var pen = new Pen(DamageTheme.Border))
            graphics.DrawRectangle(pen, box.X, box.Y, box.Width - 1, box.Height - 1);
    }

    public void DrawElementIcons(Graphics graphics, Rectangle box, string[] elements)
    {
        if (elements.Length == 0) return;
        var size = Math.Min(21, (box.Width - 8) / elements.Length - 3);
        if (size < 9) return;
        var x = box.Left + 4;
        foreach (var element in elements)
        {
            var image = Find("kibo-element", element, true);
            if (image == null) continue;
            DrawScaledImage(graphics, image, new Rectangle(x, box.Top + 4, size, size));
            x += size + 3;
        }
    }

    private static void DrawScaledImage(Graphics graphics, Image image, Rectangle box)
    {
        var scale = Math.Min(box.Width / (double)image.Width, box.Height / (double)image.Height);
        var width = Math.Max(1, (int)(image.Width * scale));
        var height = Math.Max(1, (int)(image.Height * scale));
        graphics.DrawImage(image, box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height);
    }

    private static string Monogram(string value)
    {
        var words = value.Trim().Split(new[] { ' ', '-', '·', '/', '_' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "?";
        var elements = StringInfo.GetTextElementEnumerator(words[0]);
        elements.MoveNext();
        var first = elements.GetTextElement();
        if (words.Length > 1)
            return first.ToUpper(CultureInfo.CurrentCulture) + StringInfo.GetNextTextElement(words[1]).ToUpper(CultureInfo.CurrentCulture);
        return first.ToUpper(CultureInfo.CurrentCulture);
    }

    private static void DrawPortraitGlyph(Graphics graphics, Rectangle box, bool kibo, string mark, Font font)
    {
        var center = box.Left + box.Width / 2;
        var unit = Math.Max(2, box.Height / 12);
        var top = box.Y + unit * 2;
        using (var brush = new SolidBrush(Color.FromArgb(98, DamageTheme.Ink)))
        {
            if (kibo)
            {
                graphics.FillEllipse(brush, center - 3 * unit, top + unit, 6 * unit, 4 * unit);
                graphics.FillPolygon(brush, new[] { new Point(center - 3 * unit, top + 3 * unit),
                    new Point(center - 3 * unit, top), new Point(center, top + 2 * unit),
                    new Point(center + 3 * unit, top), new Point(center + 3 * unit, top + 3 * unit) });
            }
            else
            {
                graphics.FillEllipse(brush, center - unit, top, 2 * unit, 2 * unit);
                graphics.FillEllipse(brush, center - 3 * unit, top + 2 * unit, 6 * unit, 3 * unit);
            }
        }
        DamageTheme.Text(graphics, mark, font, DamageTheme.Ink,
            new Rectangle(box.X, top + unit, box.Width, unit * 4), TextFormatFlags.HorizontalCenter);
    }

    public void Dispose()
    {
        foreach (var image in images.Values) if (image != null) image.Dispose();
        images.Clear();
        if (archive != null) archive.Dispose();
        else if (archiveStream != null) archiveStream.Dispose();
    }
}
