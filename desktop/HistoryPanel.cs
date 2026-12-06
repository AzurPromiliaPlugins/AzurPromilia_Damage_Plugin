using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Record = System.Collections.Generic.Dictionary<string, object>;

internal sealed class HistoryPanel : UserControl
{
    private sealed class Choice
    {
        public string Id;
        public string Name;
        public override string ToString() { return Name; }
    }

    private sealed class Interval
    {
        public string Key, Target, Source, Label;
        public long Start, End;
        public long Stacks;
        public bool Partial;
        public BuffLifetime Lifetime;
    }

    private sealed class BuffLifetime
    {
        public ulong Duration;
        public bool ObservedStart, ObservedEnd;
    }

    private sealed class TimelineUnit
    {
        public string Id, Name;
        public bool IsKibo;
    }

    private readonly ComboBox visualPlayer = Selector(), eventPlayer = Selector(), actionPlayer = Selector(), buffPlayer = Selector();
    private readonly ComboBox target = Selector(), timelineBuff = Selector();
    private readonly FlowLayoutPanel targetFilter;
    private readonly TextBox visualSearch = SearchBox(), eventSearch = SearchBox();
    private readonly Label info = new Label { Dock = DockStyle.Top, Height = 28, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0), ForeColor = DamageTheme.Muted };
    private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
    private readonly ListView timeline = Grid("Seconds", "Event", "Player", "Source", "Action", "Target", "Amount", "On field", "Packet");
    private readonly ListView actions = Grid("Player", "Source", "Action", "Executions", "Hits", "Damage", "Per Execution", "Mean interval (s)", "On field", "Off field", "Unknown");
    private readonly ListView buffs = Grid("Buff", "Player", "Recipient", "Source", "Seconds", "Uptime", "Peak stacks", "Damage dealt", "Damage to recipient", "Coverage");
    private readonly ListView totals = Grid("Player", "Observed damage", "Official damage", "Difference", "Boss damage", "Packet");
    private readonly ListView unitTotals = Grid("Character / Kibo", "Damage", "Boss damage", "Healing", "Damage taken", "Packet");
    private readonly SplitContainer totalViews = new SplitContainer { Dock = DockStyle.Fill,
        Orientation = Orientation.Horizontal, Panel2Collapsed = true };
    private readonly TreeView builds = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true };
    private readonly BuildOverview overview = new BuildOverview();
    private readonly PlayerTimeline chart = new PlayerTimeline();
    private readonly HScrollBar timelineScroll = new HScrollBar { Dock = DockStyle.Bottom, Enabled = false };
    private readonly NumericUpDown timelineScale = new NumericUpDown { Minimum = 0.50m, Maximum = 8m, Value = 1m,
        Increment = 0.25m, DecimalPlaces = 2, Width = 72, BackColor = DamageTheme.Panel, ForeColor = DamageTheme.Ink };
    private readonly TabPage visualPage, eventPage, actionPage, buffPage, buildPage, totalsPage;
    private Dictionary<string, string> playerNames = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly Font listFont = new Font("Segoe UI", 9f);
    private readonly Font headingFont = new Font("Segoe UI Semibold", 9f);
    private Dictionary<string, string> buildOwners = new Dictionary<string, string>(StringComparer.Ordinal);
    private Record[] visibleEvents = new Record[0];
    private HistoryArchive archive;
    private string localPlayer = "";
    private List<Interval> intervals = new List<Interval>();
    private bool loading;
    private Func<Record, bool> drilled;
    private long origin, from, to;

    public event Action<double, double> RangeSelected;

    public HistoryPanel()
    {
        BackColor = DamageTheme.Surface;
        ForeColor = DamageTheme.Ink;
        targetFilter = FilterBar(target, "Target");
        timelineBuff.Width = 158;
        timelineBuff.AccessibleName = LocalText.Text("Buffs");
        var chartScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = DamageTheme.Surface };
        chartScroll.Controls.Add(chart);
        var viewport = new Panel { Dock = DockStyle.Fill, BackColor = DamageTheme.Surface };
        var visualFilters = FilterBar(visualPlayer, "Player");
        visualFilters.Controls.Add(Caption("Time scale (×)"));
        timelineScale.AccessibleName = LocalText.Text("Time scale (×)");
        visualFilters.Controls.Add(timelineScale);
        visualFilters.Controls.Add(Caption("Buffs"));
        visualFilters.Controls.Add(timelineBuff);
        visualFilters.Controls.Add(Caption("Filter events"));
        visualFilters.Controls.Add(visualSearch);
        timelineScroll.AccessibleName = LocalText.Text("Scroll timeline");
        viewport.Controls.Add(chartScroll);
        viewport.Controls.Add(timelineScroll);
        viewport.Controls.Add(visualFilters);
        visualPage = AddTab("Timeline", viewport);
        var eventFilters = FilterBar(eventPlayer, "Player");
        eventFilters.Controls.Add(Caption("Filter events"));
        eventFilters.Controls.Add(eventSearch);
        eventPage = AddTab("Event log", timeline, eventFilters);
        actionPage = AddTab("Actions", actions, FilterBar(actionPlayer, "Player"));
        buffPage = AddTab("Buffs", buffs, FilterBar(buffPlayer, "Player"));
        var buildViews = new TabControl { Dock = DockStyle.Fill };
        DamageTheme.Tabs(tabs);
        DamageTheme.Tabs(buildViews);
        var cards = new TabPage(LocalText.Text("Overview")) { BackColor = DamageTheme.Surface };
        cards.Controls.Add(overview);
        buildViews.TabPages.Add(cards);
        var fields = new TabPage(LocalText.Text("Build details")) { BackColor = DamageTheme.Surface };
        builds.BackColor = DamageTheme.Surface;
        builds.ForeColor = DamageTheme.Ink;
        builds.LineColor = DamageTheme.Border;
        fields.Controls.Add(builds);
        buildViews.TabPages.Add(fields);
        buildPage = AddTab("Build", buildViews);
        totalViews.Panel1.Controls.Add(totals);
        totalViews.Panel2.Controls.Add(unitTotals);
        totals.HideSelection = false;
        totals.MultiSelect = false;
        totals.SelectedIndexChanged += delegate { ShowUnitTotals(); };
        totalsPage = AddTab("Totals", totalViews);
        Controls.Add(tabs);
        Controls.Add(info);
        Controls.Add(targetFilter);
        foreach (var selector in new[] { visualPlayer, eventPlayer, actionPlayer, buffPlayer })
            selector.SelectedIndexChanged += delegate { RefreshViews(); };
        target.SelectedIndexChanged += delegate { RefreshViews(); };
        timelineBuff.SelectedIndexChanged += delegate { RefreshViews(); };
        visualSearch.TextChanged += delegate { RefreshViews(); };
        eventSearch.TextChanged += delegate { if (!loading) { drilled = null; RefreshViews(); } };
        tabs.SelectedIndexChanged += delegate { RefreshViews(); };
        builds.BeforeExpand += delegate(object sender, TreeViewCancelEventArgs args) { BuildDetails.ExpandDetails(args.Node); };
        chart.Selected += delegate(double a, double b) { if (RangeSelected != null) RangeSelected(a, b); };
        chart.Inspect += InspectEvent;
        timelineScale.ValueChanged += delegate { chart.SetScale(timelineScale.Value); };
        timelineScroll.Scroll += delegate(object sender, ScrollEventArgs args) { chart.ScrollTo(args.NewValue); };
        chart.ViewChanged += UpdateTimelineScroll;
        timeline.VirtualMode = true;
        DamageTheme.Table(timeline, listFont, headingFont, 23, 8, 9);
        timeline.Resize += delegate { SizeEventColumns(); };
        SizeEventColumns();
        timeline.RetrieveVirtualItem += delegate(object sender, RetrieveVirtualItemEventArgs args)
        {
            args.Item = TimelineItem(visibleEvents[args.ItemIndex]);
        };
        actions.DoubleClick += delegate { Drill(actions); };
        buffs.DoubleClick += delegate { Drill(buffs); };
    }

    private void UpdateTimelineScroll()
    {
        timelineScroll.Maximum = chart.ScrollLimit + chart.PageWidth - 1;
        timelineScroll.LargeChange = chart.PageWidth;
        timelineScroll.SmallChange = (int)(60 * timelineScale.Value);
        timelineScroll.Value = chart.HorizontalOffset;
        timelineScroll.Enabled = chart.ScrollLimit > 0;
    }

    private void Drill(ListView list)
    {
        if (list.SelectedItems.Count == 0)
            return;
        var item = list.SelectedItems[0];
        loading = true;
        eventSearch.Text = item.SubItems[list == actions ? 2 : 0].Text;
        drilled = item.Tag as Func<Record, bool>;
        var selected = SelectedId(eventPlayer);
        if (selected.Length > 0 && drilled != null && !archive.Events.Any(row => drilled(row) && InPlayer(row, selected)))
            eventPlayer.SelectedIndex = 0;
        loading = false;
        tabs.SelectedTab = eventPage;
        RefreshViews();
    }

    private TabPage AddTab(string label, Control contents, Control filters = null)
    {
        var page = new TabPage(LocalText.Text(label)) { BackColor = DamageTheme.Surface };
        page.Controls.Add(contents);
        if (filters != null) page.Controls.Add(filters);
        tabs.TabPages.Add(page);
        return page;
    }

    private static Label Caption(string value)
    {
        return new Label { Text = LocalText.Text(value), AutoSize = true, Margin = new Padding(6, 7, 2, 0),
            ForeColor = DamageTheme.Muted };
    }

    private static ComboBox Selector()
    {
        return new ComboBox { Width = 126, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
            BackColor = DamageTheme.Panel, ForeColor = DamageTheme.Ink };
    }

    private static TextBox SearchBox()
    {
        return new TextBox { Width = 155, BorderStyle = BorderStyle.FixedSingle, AccessibleName = LocalText.Text("Filter events"),
            BackColor = DamageTheme.Panel, ForeColor = DamageTheme.Ink };
    }

    private static FlowLayoutPanel FilterBar(ComboBox selector, string label)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Padding = new Padding(2, 2, 0, 0),
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        selector.AccessibleName = LocalText.Text(label);
        bar.Controls.Add(Caption(label));
        bar.Controls.Add(selector);
        return bar;
    }

    private static string SelectedId(ComboBox selector)
    {
        var choice = selector.SelectedItem as Choice;
        return choice == null ? "" : choice.Id;
    }

    private static ListView Grid(params string[] headers)
    {
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            GridLines = true, BackColor = DamageTheme.Surface, ForeColor = DamageTheme.Ink };
        foreach (var header in headers) list.Columns.Add(LocalText.Text(header), 112);
        return list;
    }

    private void SizeEventColumns()
    {
        const int actionColumn = 4;
        var widths = new[] { 78, 100, 116, 124, 155, 120, 76, 72, 124 };
        widths[actionColumn] = Math.Max(widths[actionColumn], timeline.ClientSize.Width - SystemInformation.VerticalScrollBarWidth -
            widths.Where((width, index) => index != actionColumn).Sum());
        for (var index = 0; index < widths.Length; ++index)
            if (timeline.Columns[index].Width != widths[index]) timeline.Columns[index].Width = widths[index];
    }

    private static void Add(ListView list, string[] columns, object tag = null)
    {
        list.Items.Add(new ListViewItem(columns) { Tag = tag });
    }

    private static string T(Record row, string key) { return HistoryArchive.Text(row, key); }
    private static long N(Record row, string key) { return HistoryArchive.Integer(row, key); }
    private static string Kind(Record row) { return T(row, "kind"); }
    private static long Time(Record row) { return N(row, "time_ns"); }
    private static double Seconds(long time) { return time / 1e9; }
    private string ActionSkill(Record row)
    {
        var parent = T(row, "execution_skill");
        return parent.Length == 0 ? archive.ReportedSkill(row) : parent;
    }

    private string ActionLabel(Record row)
    {
        var skill = ActionSkill(row);
        var localized = GameNames.Lookup("skill", skill);
        if (localized.Length > 0) return localized;
        var name = T(row, "execution_label");
        if (name.Length != 0) return LocalText.Text(GameNames.Localize(name));
        return T(row, "execution_skill").Length == 0 ? archive.Label(row) : skill;
    }

    public double Duration { get { return archive == null ? 0 : Seconds(archive.End - archive.Start); } }
    public double Offset(string anchor)
    {
        if (archive == null || anchor == "Start") return 0;
        var row = anchor == "First break"
            ? archive.Events.FirstOrDefault(e => Kind(e) == "hit" && T(e, "break") == "True")
            : archive.Events.LastOrDefault(e => Kind(e) == "clear");
        return row == null ? 0 : Seconds(Time(row) - archive.Start);
    }

    public void LoadEncounter(HistoryArchive value, string selectedPlayer)
    {
        loading = true;
        var sameEncounter = archive != null && T(archive.Manifest, "id") == T(value.Manifest, "id");
        if (!sameEncounter) overview.ResetExpandedPlayers();
        archive = value;
        intervals = ReadIntervals();
        playerNames = ReadPlayerNames();
        var choices = new[] { new Choice { Id = "", Name = LocalText.Text("All players") } }.Concat(playerNames
            .Select(pair => new Choice { Id = pair.Key, Name = PlayerName(pair.Key) })
            .OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(choice => choice.Id, StringComparer.Ordinal)).ToArray();
        foreach (var selector in new[] { visualPlayer, eventPlayer, actionPlayer, buffPlayer })
        {
            var selection = sameEncounter ? SelectedId(selector) : selectedPlayer;
            selector.Items.Clear();
            selector.Items.AddRange(choices);
            selector.SelectedIndex = Math.Max(0, Array.FindIndex(choices, choice => choice.Id == selection));
        }
        buildOwners = ReadBuildOwners();
        localPlayer = ReadLocalPlayer();
        target.Items.Clear();
        target.Items.Add(new Choice { Id = "", Name = LocalText.Text("All targets") });
        foreach (var id in archive.Events.Where(row => Kind(row) == "hit").Select(row => T(row, "target"))
            .Where(id => id.Length != 0 && id != "0").Distinct().OrderBy(archive.Actor))
            target.Items.Add(new Choice { Id = id, Name = archive.Actor(id) });
        target.SelectedIndex = 0;
        timelineBuff.Items.Clear();
        timelineBuff.Items.Add(new Choice { Id = "", Name = LocalText.Text("All timed buffs") });
        foreach (var id in intervals.Where(i => IsTimelineBuff(i) && playerNames.ContainsKey(PlayerFor(i.Target)))
            .Select(i => i.Label).Distinct().OrderBy(id => id.Length).ThenBy(id => id, StringComparer.Ordinal))
            timelineBuff.Items.Add(new Choice { Id = id, Name = BuildDetails.BuffName(id) });
        timelineBuff.SelectedIndex = 0;
        visualSearch.Clear();
        eventSearch.Clear();
        drilled = null;
        loading = false;
        SetRange(0, Duration, 0);
    }

    public void SetRange(double begin, double end, double offset)
    {
        if (archive == null) return;
        origin = archive.Start + (long)(offset * 1e9);
        from = origin + (long)(begin * 1e9);
        to = origin + (long)(end * 1e9);
        RefreshViews();
    }

    private void RefreshViews()
    {
        var page = tabs.SelectedTab;
        targetFilter.Visible = page == visualPage || page == eventPage || page == actionPage || page == buffPage;
        if (archive == null || loading)
            return;
        var targetId = SelectedId(target);
        var capture = HistoryArchive.Map(archive.Manifest, "summary");
        var gaps = archive.Events.Count(row => Kind(row) == "gap");
        var status = archive.Partial || gaps != 0 || T(capture, "incomplete") == "True" ?
            LocalText.Text("Partial capture") : LocalText.Text(T(archive.Manifest, "end_marker") == "clear" ?
                "Battle group clear" : T(archive.Manifest, "reason"));
        var skillCoverage = archive.Events.Any(row => tabs.SelectedTab == visualPage ? IsActiveExecution(row) : Kind(row) == "action") ?
            LocalText.Text("Observed executions") : LocalText.Text("Execution packets unavailable");
        info.Text = String.Format(CultureInfo.CurrentCulture, "{0}  ·  {1}  ·  {2:0.00}–{3:0.00} s",
            archive.LegacyMixedDamage ? LocalText.Text("Replay to correct earlier damage totals") : status,
            skillCoverage, Seconds(from - origin), Seconds(to - origin));
        if (page == buildPage) { FillBuilds(); return; }
        if (page == totalsPage) { FillTotals(); return; }
        var playerId = SelectedId(page == visualPage ? visualPlayer : page == actionPage ? actionPlayer :
            page == buffPage ? buffPlayer : eventPlayer);
        var inRange = archive.Events.Where(row => Kind(row) != "actors" &&
            (Time(row) == 0 && from <= archive.Start || Time(row) >= from && Time(row) <= to ||
             to >= archive.End && Time(row) > to && (Kind(row) == "confirmation" || Kind(row) == "official"))).ToArray();
        if (page == buffPage)
        {
            FillBuffs(playerId, targetId, inRange.Where(row => Kind(row) == "hit" &&
                (targetId.Length == 0 || T(row, "target") == targetId)).ToArray());
            return;
        }
        var scope = inRange.Where(row => page == actionPage && playerId.Length > 0
            ? PlayerFor(T(row, "source")) == playerId : InPlayer(row, playerId)).ToArray();
        var hits = scope.Where(row => Kind(row) == "hit" && (targetId.Length == 0 || T(row, "target") == targetId)).ToArray();
        var links = new HashSet<string>(hits.Select(row => T(row, "execution")).Where(id => id.Length > 0));
        var scanned = scope.Where(row => targetId.Length == 0 || T(row, "target") == targetId ||
            links.Contains(T(row, "execution")) || Kind(row) == "gap").ToArray();
        if (page == actionPage) { FillActions(scanned); return; }
        var needle = (page == visualPage ? visualSearch : eventSearch).Text.Trim();
        var drill = page == eventPage ? drilled : null;
        var ordered = scanned.Where(row => drill != null ? drill(row) : needle.Length == 0 ||
            (Kind(row) + " " + LocalText.Text(Kind(row)) + " " + archive.Label(row) + " " + archive.Actor(T(row, "source")) + " " +
            archive.Actor(T(row, "target")) + " " + T(row, "buff_id") + " " + T(row, "skill") + " " + EventPlayers(row))
            .IndexOf(needle, StringComparison.CurrentCultureIgnoreCase) >= 0).OrderBy(Time).ToArray();
        if (page == visualPage) FillPlayerTimeline(ordered, playerId, needle);
        else FillTimeline(ordered);
    }

    private Dictionary<string, string> ReadPlayerNames()
    {
        var names = archive.Builds.SelectMany(row => HistoryArchive.Map(row, "players"))
            .Where(pair => pair.Key.Length > 0 && pair.Key != "0").GroupBy(pair => pair.Key)
            .ToDictionary(group => group.Key, group => group.Select(pair => T(pair.Value as Record, "name"))
                .LastOrDefault(name => name.Length > 0) ?? "", StringComparer.Ordinal);
        foreach (var row in HistoryArchive.Array(HistoryArchive.Map(archive.Manifest, "summary"), "actors").OfType<Record>())
        {
            var id = T(row, "source_id");
            string name;
            if (id.Length > 0 && id != "0" && (!names.TryGetValue(id, out name) || name.Length == 0))
                names[id] = T(row, "name");
        }
        return names;
    }

    private string PlayerName(string id)
    {
        if (id.Length == 0 || id == "0") return "—";
        string name;
        return playerNames.TryGetValue(id, out name) && name.Length > 0 ? name : id;
    }

    private string PlayersFor(string source, string target)
    {
        var sender = PlayerFor(source);
        var recipient = PlayerFor(target);
        if (sender.Length == 0) return PlayerName(recipient);
        if (recipient.Length == 0 || sender == recipient) return PlayerName(sender);
        return PlayerName(sender) + " → " + PlayerName(recipient);
    }

    private string EventPlayers(Record row)
    {
        return Kind(row) == "official" ? PlayerName(T(row, "player_id")) : PlayersFor(T(row, "source"), T(row, "target"));
    }

    private Dictionary<string, string> ReadBuildOwners()
    {
        var units = archive.Builds.SelectMany(row => HistoryArchive.Map(row, "players"))
            .SelectMany(pair => HistoryArchive.Array(pair.Value as Record, "slots").OfType<Record>()
                .SelectMany(slot => new[] { T(slot, "character_id"), T(slot, "kibo_id") })
                .Select(id => Tuple.Create(id, pair.Key)))
            .Where(pair => pair.Item1.Length > 0 && pair.Item1 != "0").GroupBy(pair => pair.Item1);
        return units.Where(group => group.Select(pair => pair.Item2).Distinct().Count() == 1)
            .ToDictionary(group => group.Key, group => group.First().Item2, StringComparer.Ordinal);
    }

    private string PlayerFor(string actor)
    {
        if (actor.Length == 0 || actor == "0") return "";
        if (playerNames.ContainsKey(actor)) return actor;
        var owner = archive.Player(actor);
        if (owner.Length > 0 && owner != "0") return owner;
        var unit = archive.ActionActor(actor);
        if (unit != actor)
        {
            owner = archive.Player(unit);
            if (owner.Length > 0 && owner != "0") return owner;
        }
        return buildOwners.TryGetValue(unit, out owner) || buildOwners.TryGetValue(actor, out owner) ? owner : "";
    }

    private string ReadLocalPlayer()
    {
        var recorded = T(archive.Manifest, "local_player");
        if (recorded.Length > 0 && recorded != "0") return recorded;

        // Old reports have no recording account. The inventory fields are only populated locally.
        var inventoryOwners = archive.Builds.SelectMany(row => HistoryArchive.Map(row, "players"))
            .Where(pair => HistoryArchive.Array(pair.Value as Record, "slots").OfType<Record>()
                .Select(slot => HistoryArchive.Map(slot, "character"))
                .Any(hero => hero.ContainsKey("equipment") || hero.ContainsKey("soul_essence")))
            .Select(pair => pair.Key).Distinct().Take(2).ToArray();
        if (inventoryOwners.Length == 1) return inventoryOwners[0];

        // Client action starts identify the recording account when all mapped sources agree.
        var actionOwners = archive.Events
            .Where(row => (Kind(row) == "action" || Kind(row) == "action_echo") &&
                T(row, "direction") == "1" && T(row, "route") == "11100")
            .Select(row => PlayerFor(T(row, "source")))
            .Where(id => id.Length > 0 && id != "0").Distinct().Take(2).ToArray();
        return actionOwners.Length == 1 ? actionOwners[0] : "";
    }

    private bool InPlayer(Record row, string playerId)
    {
        if (playerId.Length == 0) return true;
        var kind = Kind(row);
        if (kind == "gap" || kind == "clear") return true;
        return kind == "official" ? T(row, "player_id") == playerId :
            PlayerFor(T(row, "source")) == playerId ||
            kind != "hit" && PlayerFor(T(row, "target")) == playerId;
    }

    private void FillPlayerTimeline(Record[] ordered, string playerId, string filter)
    {
        var casts = ordered.Where(row => Time(row) > 0 && IsActiveExecution(row))
            .ToLookup(row => PlayerFor(T(row, "source")));
        var selectedBuff = ((Choice)timelineBuff.SelectedItem).Id;
        var recordedBuffs = intervals.Where(i => i.Start < to && i.End > from && i.End > i.Start &&
            IsTimelineBuff(i) && (selectedBuff.Length == 0 || i.Label == selectedBuff))
            .ToLookup(i => PlayerFor(i.Target));
        var lanes = new List<PlayerTimeline.Lane>();
        foreach (var playerChoice in visualPlayer.Items.Cast<Choice>()
            .Where(choice => choice.Id.Length > 0 && (playerId.Length == 0 || choice.Id == playerId)))
        {
            var rows = casts[playerChoice.Id].ToArray();
            var effects = TimelineBuffs(recordedBuffs[playerChoice.Id], rows.Length == 0 ? filter : "")
                .OrderBy(effect => effect.Start).ToArray();
            var byTarget = effects.ToLookup(effect => archive.CanonicalActor(effect.Target));
            var units = TimelineUnits(playerChoice.Id, rows.Select(row => T(row, "source")).Concat(effects.Select(effect => effect.Target)));
            var markers = rows.Select(row => new PlayerTimeline.Marker { Time = Time(row), Skill = ActionSkill(row),
                Name = ActionLabel(row).Length > 0 ? ActionLabel(row) : LocalText.Text("Unknown action"),
                Source = archive.Actor(T(row, "source")), Event = row, ActiveBuffs = byTarget[archive.CanonicalActor(T(row, "source"))]
                    .Where(effect => effect.Start <= Time(row) && Time(row) < effect.End)
                    .Select(effect => effect.Name).Distinct().ToArray() }).OrderBy(marker => marker.Time).ToArray();
            var byActor = markers.ToLookup(marker => TimelineActor(units, marker));
            lanes.Add(new PlayerTimeline.Lane { Name = playerChoice.Name,
                Rows = units.Select(unit => new PlayerTimeline.UnitRow { Name = unit.Name, IsKibo = unit.IsKibo,
                    Actions = byActor[unit.Id].ToArray(), Buffs = byTarget[unit.Id].ToArray() }).ToArray() });
        }
        chart.UpdateData(from, to, origin, lanes.ToArray(), ordered.Where(row =>
            Time(row) > 0 && (Kind(row) == "gap" || Kind(row) == "clear")).ToArray());
    }

    private TimelineUnit[] TimelineUnits(string playerId, IEnumerable<string> participating)
    {
        // Older recordings may start with only the current character. Use the most complete formation.
        var formation = archive.Builds
            .Select(row => new { Time = Time(row), Slots = HistoryArchive.Array(
                HistoryArchive.Map(HistoryArchive.Map(row, "players"), playerId), "slots").OfType<Record>().Take(3).ToArray() })
            .Where(build => build.Slots.Length > 0)
            .OrderByDescending(build => build.Slots.Sum(slot =>
                new[] { "character_id", "kibo_id" }.Count(key => UnitId(T(slot, key)).Length > 0)))
            .ThenByDescending(build => build.Slots.Length).ThenByDescending(build => build.Time)
            .Select(build => build.Slots).FirstOrDefault() ?? new Record[0];
        var units = new TimelineUnit[6];
        var present = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < units.Length; index++)
        {
            var kibo = index % 2 != 0;
            var slot = formation.ElementAtOrDefault(index / 2);
            var id = UnitId(archive.CanonicalActor(T(slot, kibo ? "kibo_id" : "character_id")));
            units[index] = new TimelineUnit { IsKibo = kibo, Name = GameNames.SlotName(slot, kibo),
                Id = present.Add(id) ? id : "" };
        }
        foreach (var actor in participating.Select(archive.ActionActor).Distinct().Where(id => !present.Contains(id)))
        {
            var kind = archive.ActorKind(actor);
            if (kind != "hero" && kind != "pet") continue;
            var name = archive.Actor(actor);
            var available = units.Where(unit => unit.Id.Length == 0 && unit.IsKibo == (kind == "pet")).ToArray();
            var slot = available.FirstOrDefault(unit => unit.Name == name) ??
                available.FirstOrDefault(unit => unit.Name.Length == 0 || unit.Name == "—");
            if (slot == null) continue;
            slot.Id = actor;
            slot.Name = name;
        }
        for (var index = 0; index < units.Length; index++)
            if (units[index].Name.Length == 0 || units[index].Name == "—")
                units[index].Name = LocalText.Format(units[index].IsKibo ? "Kibo {0}" : "Character {0}", index / 2 + 1);
        return units;
    }

    private static string UnitId(string id) { return id == "0" ? "" : id; }

    private string TimelineActor(TimelineUnit[] units, PlayerTimeline.Marker marker)
    {
        var actor = archive.ActionActor(T(marker.Event, "source"));
        if (units.Any(unit => unit.Id == actor)) return actor;
        // Legacy archives did not save the summoner relationship. Use a uniquely identified skill family.
        if (archive.ActorKind(actor).Length > 0) return null;
        var heroFamily = GameNames.Lookup("hero_skill", marker.Skill);
        var kiboFamily = GameNames.Lookup("pet_skill", marker.Skill);
        var matches = units.Where(unit => unit.Id.Length > 0 && unit.Name == (unit.IsKibo ? kiboFamily : heroFamily))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }

    private static bool IsActiveExecution(Record row)
    {
        var skill = T(row, "skill");
        return Kind(row) == "action" && !BuildDetails.IsPassiveSkill(skill) && !GameNames.IsKiboPreparation(skill);
    }

    private static bool IsTimelineBuff(Interval interval)
    {
        // The effect feed also includes internal state changes without a player-facing buff.
        if (!BuildDetails.IsNamedBuff(interval.Label)) return false;
        // These lifetime values are used in the capture for indefinite and session-bound effects.
        switch (interval.Lifetime.Duration)
        {
            case 114514UL:
            case 114514000UL:
            case 9999999UL:
            case 100000000UL:
            case 1000000000UL:
            case UInt64.MaxValue:
                return false;
            case 0UL:
                return interval.Lifetime.ObservedStart && interval.Lifetime.ObservedEnd;
            default:
                return true;
        }
    }

    private IEnumerable<PlayerTimeline.Effect> TimelineBuffs(IEnumerable<Interval> effects, string filter)
    {
        foreach (var group in effects.GroupBy(effect => effect.Key))
        {
            var first = group.First();
            var name = BuildDetails.BuffDisplayName(first.Label);
            var description = BuildDetails.BuffDescription(first.Label);
            var recipient = archive.Actor(first.Target);
            var source = first.Source.Length == 0 || first.Source == "0" ? "" : archive.Actor(first.Source);
            if (filter.Length > 0 && (name + " " + recipient + " " + source)
                .IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
            PlayerTimeline.Effect current = null;
            foreach (var interval in group.OrderBy(i => i.Start))
            {
                if (current != null && interval.Start <= current.End)
                {
                    current.End = Math.Max(current.End, interval.End);
                    current.Stacks = Math.Max(current.Stacks, interval.Stacks);
                    current.Partial |= interval.Partial;
                    continue;
                }
                current = new PlayerTimeline.Effect { Id = first.Label, Name = name, Description = description,
                    Target = first.Target, Recipient = recipient,
                    Source = source, Start = interval.Start, End = interval.End, Stacks = interval.Stacks, Partial = interval.Partial };
                yield return current;
            }
        }
    }

    private void InspectEvent(Record row)
    {
        loading = true;
        if (!InPlayer(row, SelectedId(eventPlayer))) eventPlayer.SelectedIndex = 0;
        eventSearch.Clear();
        drilled = null;
        tabs.SelectedTab = eventPage;
        loading = false;
        RefreshViews();
        var index = Array.IndexOf(visibleEvents, row);
        if (index < 0) return;
        timeline.SelectedIndices.Clear();
        timeline.SelectedIndices.Add(index);
        timeline.EnsureVisible(index);
        timeline.Focus();
    }

    private void FillTimeline(Record[] rows)
    {
        timeline.VirtualListSize = 0;
        visibleEvents = rows;
        timeline.VirtualListSize = rows.Length;
        timeline.Invalidate();
    }

    private ListViewItem TimelineItem(Record row)
    {
        var kind = Kind(row);
        var amount = kind == "heal" ? T(row, "healing") : T(row, "damage");
        var label = archive.Label(row);
        if (kind == "buff") label = BuildDetails.BuffName(T(row, "buff_id")) + "  ·  " +
            LocalText.Text(T(row, "op")) + "  ·  " + LocalText.Format("{0} stacks", Math.Max(0, N(row, "stacks")));
        if (kind == "gap") label = T(row, "issue");
        var active = T(row, "on_field");
        return new ListViewItem(new[] { Time(row) == 0 ? "—" : Seconds(Time(row) - origin).ToString("0.000"),
            LocalText.Text(kind), EventPlayers(row), archive.Actor(T(row, "source")), label, archive.Actor(T(row, "target")), ShowNumber(amount),
            active.Length == 0 ? "—" : LocalText.Text(active == "True" ? "On field" : "Off field"),
            T(row, "sequence") + " · " + T(row, "direction") + "/" + T(row, "route") });
    }

    private void FillActions(Record[] rows)
    {
        actions.BeginUpdate();
        actions.Items.Clear();
        var groups = rows.Where(r => Kind(r) == "hit" || Kind(r) == "action" && !GameNames.IsKiboPreparation(T(r, "skill")))
            .GroupBy(r => Tuple.Create(ActionSource(r), ActionSkill(r)))
            .OrderByDescending(group => group.Sum(r => N(r, "damage")));
        foreach (var group in groups)
        {
            var hits = group.Where(r => Kind(r) == "hit").ToList();
            var executions = group.Where(r => Kind(r) == "action").OrderBy(Time).ToArray();
            var ids = new HashSet<string>(executions.Select(r => T(r, "execution")).Where(id => id.Length > 0));
            var linkedHits = hits.Where(r => ids.Contains(T(r, "execution"))).ToArray();
            var damage = hits.Sum(r => (decimal)N(r, "damage"));
            var on = hits.Where(r => T(r, "on_field") == "True").Sum(r => (decimal)N(r, "damage"));
            var off = hits.Where(r => T(r, "on_field") == "False").Sum(r => (decimal)N(r, "damage"));
            Add(actions, new[] { PlayerName(PlayerFor(group.Key.Item1)), archive.Actor(group.Key.Item1),
                ActionLabel(executions.FirstOrDefault() ?? group.First()),
                executions.Length == 0 ? "—" : executions.Length.ToString(), hits.Count.ToString(), damage.ToString("N0"),
                linkedHits.Length == 0 ? "—" : (linkedHits.Sum(r => (decimal)N(r, "damage")) /
                    linkedHits.Select(r => T(r, "execution")).Distinct().Count()).ToString("N1"),
                executions.Length < 2 ? "—" : (Seconds(Time(executions.Last()) - Time(executions.First())) /
                    (executions.Length - 1)).ToString("N2"), on.ToString("N0"), off.ToString("N0"),
                (damage - on - off).ToString("N0") }, (Func<Record, bool>)(r =>
                    ActionSource(r) == group.Key.Item1 && ActionSkill(r) == group.Key.Item2));
        }
        actions.EndUpdate();
    }

    private string ActionSource(Record row)
    {
        var source = T(row, "source");
        var unit = archive.ActionActor(source);
        return archive.ActorKind(unit) == "pet" ? unit : source;
    }

    private List<Interval> ReadIntervals()
    {
        var active = new Dictionary<string, Interval>();
        var results = new List<Interval>();
        var decoded = T(archive.Manifest, "buff_ids_decoded") == "True";
        foreach (var row in archive.Events.Where(r => Kind(r) == "buff" || Kind(r) == "buff_baseline" ||
                     Kind(r) == "gap").Where(r => Time(r) > 0).OrderBy(Time))
        {
            var timestamp = Time(row);
            if (Kind(row) == "gap")
            {
                foreach (var item in active.Values) { item.End = timestamp; item.Partial = true; }
                active.Clear();
                continue;
            }
            if (!decoded && (Kind(row) == "buff_baseline" || T(row, "route") == "10705" || T(row, "route") == "10706"))
                continue;
            var op = T(row, "op");
            var targetId = T(row, "target");
            var instance = targetId + "/" + T(row, "instance");
            var delete = op == "BuffOpe_Del" || op == "BuffOpe_RemoteDel" || op == "2" || op == "12";
            var add = op == "BuffOpe_Add" || op == "BuffOpe_RemoteAdd" || op == "1" || op == "10";
            var change = op == "BuffOpe_Chg" || op == "BuffOpe_Combine" || op == "3" || op == "7";
            Interval previous;
            if (active.TryGetValue(instance, out previous))
            {
                if (!(delete || add || change)) continue;
                previous.End = timestamp;
                if (delete) previous.Lifetime.ObservedEnd = true;
                active.Remove(instance);
            }
            if (delete || T(row, "buff_id").Length == 0 || !(add || change || Kind(row) == "buff_baseline")) continue;
            var label = T(row, "buff_id");
            var baseline = Kind(row) == "buff_baseline";
            var life = previous != null && previous.Label == label ? previous.Lifetime :
                new BuffLifetime { ObservedStart = add && !baseline };
            ulong duration;
            if (life.Duration == 0 && UInt64.TryParse(T(row, "game_duration"), out duration))
                life.Duration = duration;
            var interval = new Interval { Target = targetId, Source = T(row, "source"), Label = label,
                Start = timestamp, Stacks = Math.Max(1, N(row, "stacks")), Partial = baseline, Lifetime = life };
            interval.Key = interval.Target + "/" + interval.Source + "/" + interval.Label;
            active[instance] = interval;
            results.Add(interval);
        }
        foreach (var item in active.Values) { item.End = archive.End; item.Partial = true; }
        return results;
    }

    private void FillBuffs(string playerId, string targetId, Record[] hits)
    {
        buffs.BeginUpdate();
        buffs.Items.Clear();
        if (T(archive.Manifest, "buff_ids_decoded") != "True")
            Add(buffs, new[] { LocalText.Text("Replay to resolve earlier buff IDs") });
        var start = Math.Max(from, archive.Start);
        var end = Math.Min(to, archive.End);
        foreach (var group in intervals.Where(i => i.End > start && i.Start < end &&
            (playerId.Length == 0 || PlayerFor(i.Target) == playerId || PlayerFor(i.Source) == playerId) &&
            (targetId.Length == 0 || i.Target == targetId)).GroupBy(i => i.Key))
        {
            var first = group.First();
            var cursor = start;
            var union = new List<Tuple<long, long>>();
            long covered = 0;
            foreach (var item in group.OrderBy(i => i.Start))
            {
                var a = Math.Max(cursor, item.Start);
                var b = Math.Min(end, item.End);
                if (b > a)
                {
                    union.Add(Tuple.Create(a, b));
                    covered += b - a;
                    cursor = b;
                }
            }
            if (covered == 0) continue;
            var affected = hits.Where(r => (T(r, "source") == first.Target || T(r, "target") == first.Target) &&
                union.Any(i => Time(r) >= i.Item1 && Time(r) < i.Item2)).ToArray();
            var damage = affected.Where(r => T(r, "source") == first.Target).Sum(r => (decimal)N(r, "damage"));
            var taken = affected.Where(r => T(r, "target") == first.Target).Sum(r => (decimal)N(r, "damage"));
            Add(buffs, new[] { first.Label, PlayersFor(first.Source, first.Target), archive.Actor(first.Target), archive.Actor(first.Source),
                Seconds(covered).ToString("N2"), ((double)covered / (end - start)).ToString("P1"),
                group.Max(i => i.Stacks).ToString(), damage.ToString("N0"), taken.ToString("N0"), group.Any(i => i.Partial) ?
                    LocalText.Text("Open boundary") : LocalText.Text("Observed") }, (Func<Record, bool>)(r =>
                    T(r, "target") == first.Target && T(r, "source") == first.Source && T(r, "buff_id") == first.Label));
        }
        buffs.EndUpdate();
    }

    private void FillBuilds()
    {
        var cards = new List<KeyValuePair<string, Record>>();
        builds.BeginUpdate();
        builds.Nodes.Clear();
        var players = archive.Builds.Where(r => Time(r) <= to)
            .SelectMany(row => HistoryArchive.Map(row, "players").Select(pair => new { Row = row, Player = pair }))
            .GroupBy(v => v.Player.Key);
        foreach (var playerBuilds in players)
        {
            var byTime = playerBuilds.OrderBy(v => Time(v.Row)).ToArray();
            var entries = byTime.Where(v => Time(v.Row) < from).Reverse().Take(1)
                .Concat(byTime.Where(v => Time(v.Row) >= from));
            var changes = new List<Tuple<long, Record>>();
            foreach (var entry in entries)
            {
                var build = entry.Player.Value as Record;
                if (changes.Count == 0 || !SameBuild(changes.Last().Item2, build))
                    changes.Add(Tuple.Create(Time(entry.Row), build));
            }
            if (changes.Count == 0) continue;
            var current = changes.Last().Item2;
            var name = T(current, "name");
            var node = builds.Nodes.Add(name.Length == 0 ? playerBuilds.Key : name);
            cards.Add(new KeyValuePair<string, Record>(playerBuilds.Key, current));
            BuildDetails.LoadOnExpand(node, expanded =>
            {
                PopulateBuild(expanded, current, playerBuilds.Key != localPlayer);
                if (changes.Count <= 1) return;
                var earlier = expanded.Nodes.Add(LocalText.Text("Earlier builds"));
                foreach (var change in changes.Take(changes.Count - 1).Reverse())
                {
                    var snapshot = earlier.Nodes.Add(Seconds(change.Item1 - origin).ToString("0.000") + " s");
                    BuildDetails.LoadOnExpand(snapshot, child => PopulateBuild(child, change.Item2, playerBuilds.Key != localPlayer));
                }
            });
        }
        if (builds.Nodes.Count == 0) builds.Nodes.Add(LocalText.Text("Build data unavailable"));
        builds.EndUpdate();
        overview.SetPlayers(cards, localPlayer);
    }

    private static bool SameBuild(Record first, Record second)
    {
        return T(first, "name") == T(second, "name") &&
            T(first, "formation_observed") == T(second, "formation_observed") &&
            T(first, "party_confirmed") == T(second, "party_confirmed") &&
            SameBuildValue(HistoryArchive.Value(first, "slots"), HistoryArchive.Value(second, "slots"));
    }

    private static bool SameBuildValue(object first, object second)
    {
        var fields = first as Record;
        var otherFields = second as Record;
        if (fields != null && otherFields != null)
            return fields.Count == otherFields.Count && fields.All(pair =>
                otherFields.ContainsKey(pair.Key) && SameBuildValue(pair.Value, otherFields[pair.Key]));
        var values = first as object[];
        var otherValues = second as object[];
        if (values != null && otherValues != null)
            return values.Length == otherValues.Length &&
                values.Zip(otherValues, SameBuildValue).All(equal => equal);
        return Object.Equals(first, second);
    }

    private static void PopulateBuild(TreeNode node, Record build, bool showEquipment)
    {
        if (T(build, "formation_observed") != "True")
            node.Nodes.Add(LocalText.Text("Full formation unavailable"));
        if (T(build, "party_confirmed") != "True")
            node.Nodes.Add(LocalText.Text("Party membership unavailable"));
        BuildDetails.Populate(node, build, showEquipment);
    }

    private void FillTotals()
    {
        var selection = totals.SelectedItems.Count == 0 ? null : totals.SelectedItems[0].Name;
        totals.BeginUpdate();
        totals.Items.Clear();
        var observed = HistoryArchive.Array(HistoryArchive.Map(archive.Manifest, "summary"), "actors").OfType<Record>()
            .GroupBy(row => T(row, "source_id")).ToDictionary(g => g.Key, g => g.Last());
        var names = archive.Builds.SelectMany(row => HistoryArchive.Map(row, "players")).GroupBy(pair => pair.Key)
            .ToDictionary(group => group.Key, group => T(group.Last().Value as Record, "name"));
        var official = LatestOfficial("9590");
        var units = LatestOfficial("9608");
        foreach (var id in observed.Keys.Union(official.Keys).Union(units.Keys))
        {
            Record meter, game, details;
            observed.TryGetValue(id, out meter);
            official.TryGetValue(id, out game);
            units.TryGetValue(id, out details);
            string buildName;
            names.TryGetValue(id, out buildName);
            var name = T(meter, "name");
            if (name.Length == 0) name = String.IsNullOrEmpty(buildName) ? id : buildName;
            var observedDamage = T(meter, "damage");
            var officialDamage = T(game, "sum_dmg");
            var delta = observedDamage.Length == 0 || officialDamage.Length == 0 ? "—" :
                ((decimal)N(meter, "damage") - N(game, "sum_dmg")).ToString("+#,0;-#,0;0");
            var item = new ListViewItem(new[] { name, ShowNumber(observedDamage), ShowNumber(officialDamage), delta,
                ShowNumber(T(game, "boss_dmg")), T(game, "sequence") }) { Name = id, Tag = details };
            totals.Items.Add(item);
        }
        var selected = totals.Items.Cast<ListViewItem>().FirstOrDefault(item => item.Name == selection);
        if (selected != null)
            selected.Selected = true;
        else if (totals.Items.Count > 0)
            totals.Items[0].Selected = true;
        totals.EndUpdate();
        ShowUnitTotals();
    }

    private Dictionary<string, Record> LatestOfficial(string route)
    {
        return archive.Events.Where(row => Kind(row) == "official" && T(row, "route") == route)
            .GroupBy(row => T(row, "player_id")).ToDictionary(group => group.Key, group => group.Last());
    }

    private static string ShowNumber(string value)
    {
        decimal number;
        return Decimal.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) ?
            number.ToString("N0") : "—";
    }

    private void ShowUnitTotals()
    {
        var details = totals.SelectedItems.Count == 0 ? null : totals.SelectedItems[0].Tag as Record;
        unitTotals.BeginUpdate();
        unitTotals.Items.Clear();
        var seen = new HashSet<Tuple<string, string>>();
        foreach (var pair in HistoryArchive.Array(details, "units").OfType<Record>())
        {
            foreach (var unit in pair)
            {
                var data = unit.Value as Record;
                if (data == null || data.Count == 0) continue;
                var id = T(data, "guid");
                if (id.Length > 0 && id != "0" && !seen.Add(Tuple.Create(unit.Key, id))) continue;
                var name = GameNames.Lookup(unit.Key == "kibo_info" ? "pet" : "hero", T(data, "config_id"));
                if (name.Length == 0) name = GameNames.Localize(T(data, "name"));
                Add(unitTotals, new[] { name, ShowNumber(T(data, "dmg")),
                    ShowNumber(T(data, "boss_dmg")), ShowNumber(T(data, "heal")),
                    ShowNumber(T(data, "take_dmg")), T(details, "sequence") });
            }
        }
        unitTotals.EndUpdate();
        totalViews.Panel2Collapsed = unitTotals.Items.Count == 0;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        listFont.Dispose();
        headingFont.Dispose();
    }
}
