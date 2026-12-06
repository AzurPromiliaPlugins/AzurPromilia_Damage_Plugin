using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Record = System.Collections.Generic.Dictionary<string, object>;

internal sealed class PlayerTimeline : Control
{
    public sealed class Lane
    {
        public string Name;
        public UnitRow[] Rows;
    }

    public sealed class UnitRow
    {
        public string Name;
        public bool IsKibo;
        public Marker[] Actions;
        public Effect[] Buffs;
        public int BuffTracks;
    }

    public sealed class Marker
    {
        public long Time;
        public string Skill, Name, Source;
        public string[] ActiveBuffs;
        public Record Event;
    }

    public sealed class Effect
    {
        public long Start, End, Stacks;
        public string Id, Name, Description, Target, Recipient, Source;
        public bool Partial;
        public int Track;
    }

    private sealed class HitArea
    {
        public Rectangle Bounds;
        public string Text;
        public Record Event;
    }

    private static readonly Color[] BuffColors =
    {
        Color.FromArgb(106, 209, 181), Color.FromArgb(130, 175, 250), Color.FromArgb(185, 161, 249),
        Color.FromArgb(244, 179, 105), Color.FromArgb(227, 138, 165), Color.FromArgb(161, 204, 122)
    };

    private readonly DamageIcons icons = new DamageIcons();
    private readonly ToolTip toolTip = new ToolTip();
    private readonly Font small = new Font("Segoe UI", 8f);
    private readonly Font buffFont = new Font("Segoe UI Semibold", 8f);
    private readonly Font actionFont = new Font("Segoe UI Semibold", 9f);
    private readonly Font playerFont = new Font("Segoe UI Semibold", 10f);
    private readonly List<HitArea> hitAreas = new List<HitArea>();
    private Lane[] lanes = new Lane[0];
    private Record[] boundaries = new Record[0];
    private long from, to, origin;
    private int horizontalOffset;
    private double pixelsPerSecond = 60;
    private int? down;
    private int cursor;
    private HitArea hovered;
    private const int AxisHeight = 63, HeadingHeight = 25, ActionHeight = 34, BuffHeight = 19, LanePadding = 9,
        IconSize = 24, RightPadding = 19;

    public event Action<double, double> Selected;
    public event Action<Record> Inspect;
    public event Action ViewChanged;

    public PlayerTimeline()
    {
        Dock = DockStyle.Top;
        DoubleBuffered = true;
        BackColor = DamageTheme.Surface;
        AccessibleName = LocalText.Text("Player timeline");
        Resize += delegate { UpdateViewport(); };
    }

    public void UpdateData(long start, long end, long anchor, Lane[] players, Record[] markers)
    {
        if (from != start || to != end) horizontalOffset = 0;
        from = start;
        to = end;
        origin = anchor;
        lanes = players;
        boundaries = markers;
        foreach (var row in lanes.SelectMany(lane => lane.Rows))
        {
            var ends = new List<long>();
            foreach (var effect in row.Buffs)
            {
                var track = ends.FindIndex(endAt => endAt <= effect.Start);
                if (track < 0) { track = ends.Count; ends.Add(effect.End); }
                else ends[track] = effect.End;
                effect.Track = track;
            }
            row.BuffTracks = ends.Count;
        }
        Height = AxisHeight + Math.Max(120, lanes.Sum(lane => LaneHeight(lane))) + 18;
        UpdateViewport();
    }

    public int HorizontalOffset { get { return horizontalOffset; } }
    public int PageWidth { get { return PlotWidth; } }
    public int ScrollLimit
    {
        get
        {
            var extent = Math.Ceiling(Math.Max(0, (to - from) / 1e9) * pixelsPerSecond);
            return (int)Math.Max(0, Math.Min(int.MaxValue - PageWidth, extent - PageWidth));
        }
    }

    public void SetScale(decimal factor)
    {
        var next = 60 * (double)factor;
        horizontalOffset = (int)Math.Min(int.MaxValue, Math.Round(horizontalOffset * next / pixelsPerSecond));
        pixelsPerSecond = next;
        UpdateViewport();
    }

    public void ScrollTo(int pixels)
    {
        if (pixels == horizontalOffset) return;
        horizontalOffset = pixels;
        UpdateViewport();
    }

    private void UpdateViewport()
    {
        horizontalOffset = Math.Max(0, Math.Min(horizontalOffset, ScrollLimit));
        hitAreas.Clear();
        HideTooltip();
        Invalidate();
        if (ViewChanged != null) ViewChanged();
    }

    private static int LaneHeight(Lane lane)
    {
        var buffTracks = lane.Rows.Sum(row => row.BuffTracks);
        return HeadingHeight + lane.Rows.Length * ActionHeight + LanePadding +
            (buffTracks == 0 ? 0 : HeadingHeight + buffTracks * BuffHeight);
    }

    private int PlotLeft { get { return Math.Min(185, Math.Max(131, Width / 5)); } }
    private int PlotWidth { get { return Math.Max(1, Width - PlotLeft - RightPadding); } }
    private long VisibleStart { get { return TimeAt(PlotLeft); } }
    private long VisibleEnd { get { return Math.Min(to, TimeAt(PlotLeft + PlotWidth)); } }
    private long TimeAt(int x) { return from + (long)Math.Round((horizontalOffset + (double)(x - PlotLeft)) / pixelsPerSecond * 1e9); }

    private int X(long time)
    {
        return PlotLeft + (int)Math.Round((time - from) / 1e9 * pixelsPerSecond - horizontalOffset);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(DamageTheme.Surface);
        hitAreas.Clear();
        DrawLegend(g);
        if (to <= from || lanes.Length == 0)
        {
            DamageTheme.Text(g, LocalText.Text("No player activity in this range"), playerFont, DamageTheme.Muted,
                new Rectangle(18, AxisHeight + 6, Width - 36, 37));
            return;
        }

        var y = AxisHeight;
        for (var index = 0; index < lanes.Length; index++)
        {
            var height = LaneHeight(lanes[index]);
            var fill = index % 2 == 0 ? DamageTheme.Panel : DamageTheme.Surface;
            DamageTheme.Fill(g, new Rectangle(0, y, Width, height - 1), fill);
            DamageTheme.Line(g, DamageTheme.Border, 0, y + height - 1, Width, y + height - 1);
            y += height;
        }
        var bottom = y;
        DrawAxis(g, bottom);
        y = AxisHeight;
        foreach (var lane in lanes)
        {
            DrawLane(g, lane, y);
            y += LaneHeight(lane);
        }
        DrawBoundaries(g, bottom);
        if (down.HasValue && Math.Abs(cursor - down.Value) > 4)
            DamageTheme.Fill(g, new Rectangle(Math.Min(down.Value, cursor), AxisHeight - 20,
                Math.Abs(cursor - down.Value), bottom - AxisHeight + 20), Color.FromArgb(47, DamageTheme.Accent));
    }

    private void DrawLegend(Graphics g)
    {
        DamageTheme.Text(g, LocalText.Text("Player"), actionFont, DamageTheme.Muted, new Rectangle(14, 30, PlotLeft - 23, 28));
        var x = PlotLeft;
        foreach (var entry in new[] { Tuple.Create("Actions", DamageTheme.Accent), Tuple.Create("Buff uptime", BuffColors[2]) })
        {
            var label = LocalText.Text(entry.Item1);
            var width = TextRenderer.MeasureText(label, small).Width;
            DamageTheme.Fill(g, new Rectangle(x, 16, 11, 4), entry.Item2);
            DamageTheme.Text(g, label, small, DamageTheme.Muted, new Rectangle(x + 16, 8, width + 3, 20));
            x += width + 32;
        }
        DamageTheme.Text(g, LocalText.Text("Drag to zoom"), small, DamageTheme.Muted,
            new Rectangle(x, 8, Width - x - RightPadding, 20), TextFormatFlags.Right);
    }

    private void DrawAxis(Graphics g, int bottom)
    {
        var raw = 80 / pixelsPerSecond;
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 5, 10 }.First(candidate => candidate * power >= raw) * power;
        var start = (VisibleStart - origin) / 1e9;
        var stop = (VisibleEnd - origin) / 1e9;
        for (var seconds = Math.Ceiling(start / step) * step; seconds <= stop + step / 10000; seconds += step)
        {
            var x = X(origin + (long)Math.Round(seconds * 1e9));
            DamageTheme.Line(g, DamageTheme.Border, x, AxisHeight - 6, x, bottom);
            var label = seconds.ToString("0.##", CultureInfo.CurrentCulture) + " s";
            var left = Math.Max(PlotLeft - 6, x - 31);
            DamageTheme.Text(g, label, small, DamageTheme.Muted,
                new Rectangle(left, 35, Math.Min(65, Width - left), 20), TextFormatFlags.HorizontalCenter);
        }
        DamageTheme.Line(g, DamageTheme.Border, PlotLeft, AxisHeight, PlotLeft, bottom);
    }

    private void DrawLane(Graphics g, Lane lane, int y)
    {
        DamageTheme.Text(g, lane.Name, playerFont, DamageTheme.Ink, new Rectangle(14, y + 1, PlotLeft - 24, HeadingHeight));
        if (lane.Name.Length > 0)
            hitAreas.Add(new HitArea { Bounds = new Rectangle(0, y, PlotLeft, HeadingHeight), Text = lane.Name });
        y += HeadingHeight;
        foreach (var row in lane.Rows)
        {
            DrawUnitActions(g, row, y);
            y += ActionHeight;
        }
        if (lane.Rows.Any(row => row.BuffTracks > 0))
        {
            DamageTheme.Text(g, LocalText.Text("Buff uptime"), actionFont, DamageTheme.Muted,
                new Rectangle(14, y, PlotLeft - 24, HeadingHeight));
            y += HeadingHeight;
            foreach (var row in lane.Rows.Where(row => row.BuffTracks > 0))
            {
                var label = new Rectangle(row.IsKibo ? 26 : 14, y, PlotLeft - 36, BuffHeight);
                DamageTheme.Text(g, row.Name, small, DamageTheme.Muted, label);
                DrawBuffs(g, row.Buffs, y);
                y += row.BuffTracks * BuffHeight;
            }
        }
    }

    private void DrawUnitActions(Graphics g, UnitRow row, int y)
    {
        var inset = row.IsKibo ? 26 : 14;
        var label = new Rectangle(inset, y, PlotLeft - inset - 10, ActionHeight);
        DamageTheme.Text(g, row.Name, small, row.IsKibo ? DamageTheme.Muted : DamageTheme.Ink, label);
        hitAreas.Add(new HitArea { Bounds = label, Text = LocalText.Text(row.IsKibo ? "Kibo" : "Character") + "  ·  " + row.Name });
        var bottom = y + ActionHeight - 2;
        DamageTheme.Line(g, DamageTheme.Border, PlotLeft, bottom, PlotLeft + PlotWidth, bottom);
        DrawActions(g, row.Actions, y + 3);
    }

    private void DrawActions(Graphics g, Marker[] actions, int y)
    {
        var start = VisibleStart;
        var end = VisibleEnd;
        actions = actions.Where(action => action.Time >= start && action.Time <= end).ToArray();
        var index = 0;
        while (index < actions.Length)
        {
            var first = index++;
            var marker = actions[first];
            var anchor = X(marker.Time);
            while (index < actions.Length && actions[index].Time - marker.Time < 1000000000L &&
                X(actions[index].Time) < anchor + IconSize + 3) index++;
            var sizeOnScreen = Math.Min(IconSize, PlotWidth);
            var left = Math.Max(PlotLeft, Math.Min(PlotLeft + PlotWidth - sizeOnScreen, anchor - sizeOnScreen / 2));
            var box = new Rectangle(left, y, sizeOnScreen, IconSize);
            icons.Draw(g, box, "skill", marker.Skill, marker.Name, actionFont);
            var size = index - first;
            if (size > 1)
            {
                var count = size.ToString(CultureInfo.CurrentCulture);
                var width = Math.Max(13, TextRenderer.MeasureText(count, small).Width);
                var tag = new Rectangle(box.Right - width + 4, box.Bottom - 12, width, 14);
                DamageTheme.Fill(g, tag, DamageTheme.Surface);
                DamageTheme.Text(g, count, small, DamageTheme.Accent, tag, TextFormatFlags.HorizontalCenter);
            }
            var titles = actions.Skip(first).Take(Math.Min(size, 6)).Select(item =>
                Timestamp(item.Time) + "   " + item.Name + "  ·  " + item.Source);
            var text = String.Join(Environment.NewLine, titles);
            if (size > 6) text += Environment.NewLine + LocalText.Format("{0} more", size - 6);
            if (marker.ActiveBuffs.Length > 0)
            {
                var caption = size == 1 ? "Buffs at execution" : "Buffs at first execution";
                text += Environment.NewLine + LocalText.Text(caption) + Environment.NewLine +
                    String.Join(Environment.NewLine, marker.ActiveBuffs.Take(6));
                if (marker.ActiveBuffs.Length > 6)
                    text += Environment.NewLine + LocalText.Format("{0} more", marker.ActiveBuffs.Length - 6);
            }
            hitAreas.Add(new HitArea { Bounds = box, Text = text, Event = marker.Event });
        }
    }

    private void DrawBuffs(Graphics g, Effect[] effects, int y)
    {
        var visibleStart = VisibleStart;
        var visibleEnd = VisibleEnd;
        foreach (var effect in effects)
        {
            if (effect.End <= visibleStart || effect.Start >= visibleEnd) continue;
            var start = X(Math.Max(visibleStart, effect.Start));
            var end = Math.Max(start + 2, X(Math.Min(visibleEnd, effect.End)));
            var box = new Rectangle(start, y + BuffHeight * effect.Track, Math.Min(end, PlotLeft + PlotWidth) - start, BuffHeight - 3);
            if (box.Width <= 0) continue;
            var color = BuffColor(effect.Id);
            DamageTheme.Fill(g, box, Color.FromArgb(effect.Partial ? 160 : 230, color));
            var title = effect.Name + (effect.Stacks > 1 ? " ×" + effect.Stacks.ToString(CultureInfo.CurrentCulture) : "");
            if (effect.Description.Length > 0) title += "  ·  " + effect.Description;
            DamageTheme.Text(g, title, buffFont, DamageTheme.Surface, Rectangle.Inflate(box, -3, 0));
            if (effect.Partial)
                for (var dot = box.Left; dot < box.Right; dot += 4)
                    DamageTheme.Line(g, color, dot, box.Y, dot, box.Y + 1);
            hitAreas.Add(new HitArea { Bounds = box, Text = effect.Name + "  ·  " + effect.Recipient + Environment.NewLine +
                (effect.Description.Length > 0 ? effect.Description + Environment.NewLine : "") +
                Timestamp(effect.Start) + "–" + Timestamp(effect.End) + "  ·  " + LocalText.Format("{0} stacks", effect.Stacks) +
                (effect.Source.Length == 0 ? "" : Environment.NewLine + LocalText.Text("Source") + "  " + effect.Source) +
                (effect.Partial ? Environment.NewLine + LocalText.Text("Open boundary") : "") });
        }
    }

    private static Color BuffColor(string id)
    {
        var hash = 0u;
        foreach (var c in id) hash = unchecked(hash * 31 + c);
        return BuffColors[hash % (uint)BuffColors.Length];
    }

    private void DrawBoundaries(Graphics g, int bottom)
    {
        foreach (var marker in boundaries)
        {
            var time = HistoryArchive.Integer(marker, "time_ns");
            if (time < VisibleStart || time > VisibleEnd) continue;
            var x = X(time);
            var color = HistoryArchive.Text(marker, "kind") == "gap" ? DamageTheme.Warning : DamageTheme.Accent;
            using (var pen = new Pen(color) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                g.DrawLine(pen, x, AxisHeight - 7, x, bottom);
        }
    }

    private string Timestamp(long time) { return ((time - origin) / 1e9).ToString("0.000", CultureInfo.CurrentCulture) + " s"; }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || e.X < PlotLeft || e.X > PlotLeft + PlotWidth || to <= from) return;
        down = cursor = e.X;
        HideTooltip();
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (down.HasValue)
        {
            cursor = Math.Max(PlotLeft, Math.Min(PlotLeft + PlotWidth, e.X));
            Invalidate();
            return;
        }
        var region = hitAreas.LastOrDefault(item => item.Bounds.Contains(e.Location));
        Cursor = region != null && region.Event != null ? Cursors.Hand : e.X >= PlotLeft ? Cursors.Cross : Cursors.Default;
        if (region == hovered) return;
        HideTooltip();
        hovered = region;
        if (region != null) toolTip.Show(region.Text, this, e.X + 13, e.Y + 17, 8000);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!down.HasValue) return;
        var start = down.Value;
        var end = Math.Max(PlotLeft, Math.Min(PlotLeft + PlotWidth, e.X));
        down = null;
        Capture = false;
        if (Math.Abs(end - start) > 4 && Selected != null)
            Selected(SecondsAt(Math.Min(start, end)), SecondsAt(Math.Max(start, end)));
        else if (Inspect != null)
        {
            var region = hitAreas.LastOrDefault(item => item.Event != null && item.Bounds.Contains(e.Location));
            if (region != null) Inspect(region.Event);
        }
        Invalidate();
    }

    private double SecondsAt(int x) { return (Math.Min(to, TimeAt(x)) - origin) / 1e9; }

    private void HideTooltip()
    {
        if (hovered == null) return;
        toolTip.Hide(this);
        hovered = null;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        HideTooltip();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            icons.Dispose();
            toolTip.Dispose();
            small.Dispose();
            buffFont.Dispose();
            actionFont.Dispose();
            playerFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
