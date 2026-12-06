using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Record = System.Collections.Generic.Dictionary<string, object>;

internal static class BuildDetails
{
    private static readonly Lazy<Record> Catalog = new Lazy<Record>(() => GameNames.ReadCatalog("build-labels.json"));
    private static readonly Lazy<Record> EquipmentCatalog = new Lazy<Record>(() => GameNames.ReadCatalog("equipment-catalog.json"));
    private static readonly Lazy<HashSet<string>> PassiveSkills = new Lazy<HashSet<string>>(() =>
        new HashSet<string>(HistoryArchive.Array(Catalog.Value, "timeline_passive_skills").Select(Scalar), StringComparer.Ordinal));
    private static readonly string[] EquipmentSlots = { "Soul Essence", "Weapon", "Top", "Bottom", "Head accessory", "Wrist accessory" };
    private static readonly string[] ElementNames = { "Neutral", "Fire", "Wind", "Earth", "Wood", "Ice", "Water", "Lightning", "Light", "Dark" };

    public sealed class SoulEssenceProgress
    {
        public string Id = "", Level = "", Grade = "";
    }

    public sealed class KiboTalent
    {
        public string Name;
        public long Rarity;
    }

    public static bool IsPassiveSkill(string id) { return PassiveSkills.Value.Contains(id); }
    private static readonly int[] StatOrder =
    {
        1, 3, 5, 7, 8, 229, 230, 231, 21, 29, 107, 22, 23, 24, 6, 105, 115, 118, 222,
        51, 52, 53, 54, 55, 56, 57, 58, 59, 60,
    };
    private static readonly Dictionary<int, string> AttributeSources = new Dictionary<int, string>
    {
        {0, "Base attributes"}, {1, "Soul Essence bonuses"}, {2, "Equipment bonuses"}, {3, "World buffs"},
        {4, "Base attributes"}, {5, "Gene bonuses"}, {7, "Elemental bonuses"}, {8, "Global bonuses"},
        {10, "Attunement bonuses"}, {11, "Kibo affinity bonuses"}, {12, "Home totem bonuses"},
    };

    private static readonly Dictionary<string, string> DiagnosticHelp = new Dictionary<string, string>
    {
        {"pet_id", "Kibo identifier supplied by the game."},
        {"wguid", "Identifier of the equipped Soul Essence instance."},
        {"oguid", "Identifiers of the equipped items, in slot order."},
        {"rune_ids", "Identifiers of the equipped Star Gifts."},
        {"attribute_modules", "Raw attribute contributions grouped by game system."},
        {"attr_val", "Raw value before applying the game’s display units."},
    };

    public static void Populate(TreeNode player, Record build, bool showEquipment)
    {
        var slots = Rows(build, "slots").ToArray();
        for (var index = 0; index < slots.Length; ++index)
        {
            var slot = slots[index];
            var hero = Map(slot, "character");
            var kibo = Map(slot, "kibo");
            var pair = new TreeNode(GameNames.SlotName(slot, false) + "  /  " + GameNames.SlotName(slot, true));
            var character = pair.Nodes.Add(LocalText.Text("Character"));
            var companion = pair.Nodes.Add(LocalText.Text("Kibo"));
            PopulateCharacter(character, hero, showEquipment);
            PopulateKibo(companion, kibo);
            if (character.Nodes.Count == 0) character.Nodes.Add(LocalText.Text("Character data unavailable"));
            if (companion.Nodes.Count == 0) companion.Nodes.Add(LocalText.Text("Kibo data unavailable"));
            player.Nodes.Add(pair);
            character.Expand();
            if (index == 0) pair.Expand();
        }

        if (build.Count > 0)
            LoadOnExpand(player.Nodes.Add(LocalText.Text("Diagnostics")), node => PopulateDiagnostics(node, build));
    }

    public static void LoadOnExpand(TreeNode node, Action<TreeNode> load)
    {
        node.Tag = load;
        node.Nodes.Add("");
    }

    public static void ExpandDetails(TreeNode node)
    {
        var load = node.Tag as Action<TreeNode>;
        if (load == null) return;
        node.Tag = null;
        node.Nodes.Clear();
        load(node);
    }

    private static void PopulateCharacter(TreeNode node, Record hero, bool showEquipment)
    {
        AddKnown(node, "Level", First(hero, "hero_lv", "hero_level", "lv"));
        AddKnown(node, "Ascension rank", First(hero, "hero_rank", "rank"));
        var attunement = Text(hero, "hero_grade");
        if (attunement.Length != 0)
            Add(node, "Attunement", attunement).ToolTipText = LocalText.Text("Character progression shown as 定弦 in the mainland client.");
        var gifts = Ids(hero, "rune_ids", "star_gifts");
        if (gifts.Length > 0)
        {
            var list = Add(node, "Star Gifts", LocalText.Format("{0} equipped", gifts.Length));
            foreach (var name in gifts.Select(id => CatalogName("gifts", id)).Where(name => name.Length > 0))
                list.Nodes.Add(name);
        }
        AddCombatAttributes(node, hero, false);
        if (showEquipment)
        {
            var equipment = Equipment(hero);
            if (equipment != null) node.Nodes.Add(equipment);
        }

        var modules = Map(hero, "attribute_modules");
        var baseSkills = Rows(modules, "0").SelectMany(module => Rows(Map(module, "skills"), "skills"));
        if (!AddSkills(node, "Skills", baseSkills.Concat(Rows(Map(hero, "skills"), "skills"))))
        {
            var levels = HistoryArchive.Array(hero, "system_skill_levels").Select(Scalar).ToArray();
            if (levels.Length > 0)
                Add(node, "Recorded skill levels", String.Join(", ", levels));
        }
    }

    private static void PopulateKibo(TreeNode node, Record kibo)
    {
        AddKnown(node, "Level", First(kibo, "lv", "level"));
        AddKnown(node, "Ascension rank", Text(kibo, "rank"));
        AddCombatAttributes(node, kibo, true);
        var genes = Rows(kibo, "gene_infos").ToArray();
        AddSkills(node, "Genes", genes, "gene_id");
        var geneIds = new HashSet<string>(genes.Select(gene => Text(gene, "gene_id")));
        AddSkills(node, "Skills", Rows(kibo, "inherent_skills").Where(skill => !geneIds.Contains(Text(skill, "skill_id"))));
        var talents = Ids(kibo, "talent_id");
        if (talents.Length > 0)
            Add(node, "Innate talents", LocalText.Format("{0} recorded", talents.Length));
    }

    public static KiboTalent[] KiboTalentSlots(Record kibo, int slotCount)
    {
        var genes = Rows(kibo, "gene_infos").ToArray();
        if (genes.Length == 0) return new KiboTalent[0];
        var slots = new KiboTalent[slotCount];
        var unpositioned = new Queue<KiboTalent>();
        var rarities = Map(Catalog.Value, "gene_rarity");
        foreach (var gene in genes)
        {
            var id = Text(gene, "gene_id");
            if (id.Length == 0 || id == "0") continue;
            var name = CatalogName("genes", id);
            var talent = new KiboTalent
            {
                Name = Prefer(name, Prefer(GameNames.Lookup("skill", id), LocalText.Text("Unknown"))),
                Rarity = HistoryArchive.Integer(rarities, id)
            };
            var position = HistoryArchive.Integer(gene, "pos");
            if (position >= 1 && position <= slotCount)
                slots[position - 1] = talent;
            else if (position == 0)
                unpositioned.Enqueue(talent);
        }
        // Older snapshots can have names without slot numbers.
        for (var index = 0; index < slots.Length && unpositioned.Count > 0; ++index)
            if (slots[index] == null) slots[index] = unpositioned.Dequeue();
        return slots.Any(talent => talent != null) ? slots : new KiboTalent[0];
    }

    private static void AddCombatAttributes(TreeNode node, Record unit, bool companion)
    {
        var totals = TotalAttributes(unit, companion);
        if (totals.Length > 0)
        {
            var total = node.Nodes.Add(LocalText.Text("Total attributes"));
            foreach (var stat in totals) Add(total, stat.Key, stat.Value, false);
        }
        var group = new TreeNode(LocalText.Text("Attribute contributions"));
        var modules = Map(unit, "attribute_modules");
        foreach (var source in AttributeSources.OrderBy(pair => pair.Key))
        {
            var attributes = Rows(modules, source.Key.ToString(CultureInfo.InvariantCulture))
                .SelectMany(module => Rows(Map(module, "attrs"), "attrs"));
            var contribution = new TreeNode(LocalText.Text(source.Value));
            if (AddAttributes(contribution, attributes, source.Key != 0 && source.Key != 4))
                group.Nodes.Add(contribution);
        }
        if (group.Nodes.Count > 0) node.Nodes.Add(group);
    }

    private static bool AddAttributes(TreeNode node, IEnumerable<Record> rows, bool contribution = false)
    {
        foreach (var value in AttributeValues(rows, contribution))
            Add(node, value.Key, value.Value, false);
        return node.Nodes.Count > 0;
    }

    public static KeyValuePair<string, string>[] TotalAttributes(Record unit, bool companion)
    {
        var rows = Rows(Map(unit, "attrs"), "attrs").ToArray();
        if (rows.Length == 0)
        {
            var modules = Map(unit, "attribute_modules");
            var required = companion ? new[] { "4", "5", "6" } : new[] { "0", "1", "2", "3", "8", "9", "10", "11", "12" };
            // Older archives predate the completeness flag. The map appearance snapshot carries the complete module set.
            if (Text(unit, "attribute_modules_complete") == "False" || !required.All(modules.ContainsKey))
                return new KeyValuePair<string, string>[0];
            rows = modules.Keys.Where(key => key != "7").SelectMany(key => Rows(modules, key))
                .SelectMany(module => Rows(Map(module, "attrs"), "attrs")).ToArray();
        }

        var metadata = Map(Catalog.Value, "attributes");
        var values = rows.Where(row => metadata.ContainsKey(Text(row, "attr_id"))).GroupBy(row => Text(row, "attr_id"))
            .ToDictionary(group => group.Key, group => group.Sum(row => (double)HistoryArchive.Integer(row, "attr_val")) /
                Math.Max(1L, HistoryArchive.Integer(Map(metadata, group.Key), "divisor")));
        var groups = Map(Catalog.Value, "attribute_groups");
        var totals = new List<KeyValuePair<string, string>>();
        foreach (var stat in StatOrder)
        {
            var id = stat.ToString(CultureInfo.InvariantCulture);
            var group = Map(groups, id);
            double value;
            if (!values.TryGetValue(id, out value) && !values.ContainsKey(Text(group, "3"))) continue;
            // The display calculation scales the base, then adds the flat bonus.
            if (group.Count > 0)
            {
                double ratio, flat;
                values.TryGetValue(Text(group, "2"), out ratio);
                values.TryGetValue(Text(group, "3"), out flat);
                value = value * (1 + ratio) + flat;
            }
            if (!companion && (stat == 1 || stat == 3 || stat == 5)) value = Math.Floor(value);
            if (value != 0 || stat <= 8)
            {
                var info = Map(metadata, id);
                var format = Text(info, "percent") == "True" ? "P2" : "#,0.##";
                totals.Add(new KeyValuePair<string, string>(AttributeLabel(info), value.ToString(format, CultureInfo.CurrentCulture)));
            }
        }
        return totals.ToArray();
    }

    private static IEnumerable<KeyValuePair<string, string>> AttributeValues(IEnumerable<Record> rows, bool contribution)
    {
        var metadata = Map(Catalog.Value, "attributes");
        foreach (var attr in rows.Where(row => metadata.ContainsKey(Text(row, "attr_id")))
            .GroupBy(row => Text(row, "attr_id")).OrderBy(group => Int32.Parse(group.Key, CultureInfo.InvariantCulture)))
        {
            var info = Map(metadata, attr.Key);
            var raw = attr.Sum(row => (decimal)HistoryArchive.Integer(row, "attr_val"));
            if (contribution && raw == 0) continue;
            var divisor = HistoryArchive.Integer(info, "divisor");
            var value = raw / Math.Max(1L, divisor);
            var format = Text(info, "percent") == "True" ? "P2" : "#,0.##";
            yield return new KeyValuePair<string, string>(AttributeLabel(info),
                (contribution && value > 0 ? "+" : "") + value.ToString(format, CultureInfo.CurrentCulture));
        }
    }

    private static string AttributeLabel(Record info)
    {
        var label = Text(info, Locale == "ja-JP" ? Locale : LocalText.Language);
        return label.Length == 0 ? LocalText.Text(Text(info, "en")) : label;
    }

    public static string EquipmentSlotName(int slot)
    {
        return LocalText.Text(EquipmentSlots[slot]);
    }

    public static Color CharacterNameColor(string id)
    {
        return DamageTheme.RarityColor(HistoryArchive.Integer(Map(Catalog.Value, "hero_rarity"), id));
    }

    public static string[] PortraitElements(string id, bool companion)
    {
        var units = Map(Catalog.Value, companion ? "kibo_elements" : "hero_elements");
        return HistoryArchive.Array(units, id).Select(Scalar).ToArray();
    }

    public static string ElementName(string id)
    {
        int index;
        return Int32.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index < ElementNames.Length
            ? LocalText.Text(ElementNames[index]) : "";
    }

    public static TreeNode Equipment(Record hero)
    {
        if (hero.Count == 0) return null;
        var equipment = Rows(hero, "equipment").ToArray();
        if (equipment.Length == 0) equipment = Rows(hero, "oinfo").ToArray();
        var catalog = EquipmentCatalog.Value;
        var items = Map(catalog, "items");
        var equippedIds = HistoryArchive.Array(hero, "oguid").Select(Scalar).ToArray();
        var modules = Rows(Map(hero, "attribute_modules"), "2").ToArray();
        var moduleStats = modules.Where(row => row.ContainsKey("sub_module_id"))
            .GroupBy(row => HistoryArchive.Integer(row, "sub_module_id"))
            .Select(group => new { group.Key, Values = Map(group.Last(), "attrs") })
            .Where(module => Rows(module.Values, "attrs").Any()).ToDictionary(module => module.Key, module => module.Values);
        var detailedSlots = new Dictionary<long, Record>();
        foreach (var item in equipment)
        {
            var position = HistoryArchive.Integer(item, "slot");
            var guid = Text(item, "guid");
            if (position == 0 && guid.Length > 0 && guid != "0")
                position = Array.IndexOf(equippedIds, guid) + 1;
            if (position == 0)
                position = HistoryArchive.Integer(Map(items, Text(item, "id")), "slot");
            if (position > 0 && position < EquipmentSlots.Length)
                detailedSlots[position] = item;
        }

        bool essenceEquipped;
        var essence = SoulEssenceSlot(hero, out essenceEquipped);
        var occupied = Enumerable.Range(1, EquipmentSlots.Length - 1).Count(position =>
            (position <= equippedIds.Length && equippedIds[position - 1].Length > 0 && equippedIds[position - 1] != "0") ||
            moduleStats.ContainsKey(position - 1) || detailedSlots.ContainsKey(position));
        var equipped = Math.Max(equipment.Length, occupied) + (essenceEquipped ? 1 : 0);
        var description = hero.ContainsKey("oguid") || equipped > 0 ? LocalText.Format("{0} equipped", equipped) : "";
        var list = new TreeNode(LocalText.Text("Equipment") + (description.Length == 0 ? "" : "  ·  " + description));
        essence.Name = "0";
        list.Nodes.Add(essence);

        for (var position = 1; position < EquipmentSlots.Length; ++position)
        {
            var slot = list.Nodes.Add(position.ToString(CultureInfo.InvariantCulture), EquipmentSlotName(position));
            Record item;
            Record observed;
            detailedSlots.TryGetValue(position, out item);
            moduleStats.TryGetValue(position - 1, out observed);
            var hasMain = AttributeGroup(slot, "Main attributes", Map(item, "main_attrs"));
            if (!hasMain) hasMain = AttributeGroup(slot, "Recorded equipment stats", observed);
            if (!hasMain)
            {
                var definition = Map(items, Text(item, "id"));
                if (definition.Count > 0) AddCatalogEquipmentStats(slot, item, definition, catalog);
            }
            AttributeGroup(slot, "Bonus attributes", Map(item, "attrs"));
            if (slot.Nodes.Count == 0)
            {
                var empty = item == null && observed == null && position <= equippedIds.Length && equippedIds[position - 1] == "0";
                slot.Nodes.Add(LocalText.Text(empty ? "Empty slot" : "Item details unavailable"));
            }
        }
        Record setAttributes;
        if (!AttributeGroup(list, "Set bonuses", Map(Map(hero, "suitSkills"), "attrs")) &&
            moduleStats.TryGetValue(6, out setAttributes))
            AttributeGroup(list, "Set bonuses", setAttributes);
        return list;
    }

    private static void AddCatalogEquipmentStats(TreeNode gear, Record item, Record definition, Record catalog)
    {
        var level = Text(item, "lv");
        var quality = Text(item, "quality");
        var bonuses = Map(catalog, "quality_bonus");
        var hasQuality = quality == "0" || bonuses.ContainsKey(quality);
        var multiplier = 1m + HistoryArchive.Integer(bonuses, quality) / 10000m;
        var group = new TreeNode(LocalText.Text(level.Length > 0 && hasQuality ?
            "Equipment stats from catalog" : "Base equipment stats"));
        var stats = Map(catalog, "stats");
        var labels = Map(catalog, "attributes");
        foreach (var key in new[] { "main_group", "element_group" })
        {
            var values = Map(Map(stats, Text(definition, key)), Prefer(level, "0"));
            foreach (var stat in values)
            {
                var info = Map(labels, stat.Key);
                var name = LocalizedCatalogName(Map(info, "name"));
                if (name.Length == 0) continue;
                var value = HistoryArchive.Integer(values, stat.Key) * multiplier;
                var display = Text(info, "percent") == "True" ?
                    (Math.Floor(value / 10m) / 1000m).ToString("P1", CultureInfo.CurrentCulture) :
                    Math.Floor(value).ToString("N0", CultureInfo.CurrentCulture);
                Add(group, name, display, false);
            }
        }
        if (group.Nodes.Count > 0) gear.Nodes.Add(group);
    }

    private static TreeNode SoulEssenceSlot(Record hero, out bool equipped)
    {
        var brief = Map(hero, "winfo");
        var owned = Map(hero, "soul_essence");
        var modules = Rows(Map(hero, "attribute_modules"), "1").ToArray();
        var skills = Rows(Map(brief, "skills"), "skills")
            .Concat(modules.SelectMany(module => Rows(Map(module, "skills"), "skills"))).ToArray();
        var stats = modules.SelectMany(module => Rows(Map(module, "attrs"), "attrs")).ToArray();
        var empty = Text(hero, "wguid") == "0";
        equipped = !empty && (HistoryArchive.Integer(hero, "wguid") > 0 ||
            brief.Count > 0 || owned.Count > 0 || skills.Length > 0 || stats.Length > 0);
        var entry = new TreeNode(LocalText.Text("Soul Essence"));
        if (!equipped)
        {
            var status = empty ? "Empty slot" : "Equipment details were not captured";
            entry.Text += "  ·  " + LocalText.Text(status);
            return entry;
        }

        var progress = new SoulEssenceProgress { Id = Prefer(Text(owned, "id"), Text(brief, "wid")),
            Level = Prefer(Text(owned, "lv"), Text(brief, "level")), Grade = Prefer(Text(owned, "advance"), Text(brief, "advance")) };
        if (progress.Id.Length == 0)
        {
            var lookup = Map(Catalog.Value, "essence_skills");
            var matches = skills.Select(skill => Text(lookup, Text(skill, "skill_id")))
                .Where(id => id.Length > 0).Distinct().Take(2).ToArray();
            if (matches.Length == 1) progress.Id = matches[0];
        }
        var name = CatalogName("essence", progress.Id);
        if (name.Length > 0)
        {
            entry.Text += "  ·  " + name;
            entry.ForeColor = DamageTheme.RarityColor(HistoryArchive.Integer(Map(Catalog.Value, "essence_rarity"), progress.Id));
        }
        var inferLevel = progress.Level.Length == 0;
        var inferGrade = progress.Grade.Length == 0;
        if (inferLevel)
        {
            var baseStats = modules.Where(module => Text(module, "sub_module_id") == "0")
                .SelectMany(module => Rows(Map(module, "attrs"), "attrs"));
            var signature = EssenceStatSignature(baseStats);
            if (signature.Length > 0)
            {
                var group = Text(Map(Catalog.Value, "essence_level_groups"), progress.Id);
                progress.Level = Text(Map(Map(Catalog.Value, "essence_levels"), group), signature);
            }
        }
        if (inferGrade)
        {
            var lookup = Map(Map(Catalog.Value, "essence_grades"), progress.Id);
            var grades = skills.Select(skill => Text(lookup, Text(skill, "skill_id") + ":" + Text(skill, "skill_lv")))
                .Where(grade => grade.Length > 0).Distinct().Take(2).ToArray();
            if (grades.Length == 1) progress.Grade = grades[0];
        }
        entry.Tag = progress;
        AddKnown(entry, "Level", progress.Level);
        AddKnown(entry, "Grade", progress.Grade);
        AddKnown(entry, "Ascension rank", Prefer(Text(owned, "rank"), Text(brief, "rank")));
        if ((inferLevel && progress.Level.Length > 0) || (inferGrade && progress.Grade.Length > 0))
            entry.Nodes.Add(LocalText.Text("Progression matched from recorded stats"));
        if (!AttributeGroup(entry, "Bonus attributes", Map(brief, "attrs")))
        {
            var recorded = new TreeNode(LocalText.Text("Recorded equipment stats"));
            if (AddAttributes(recorded, stats, true))
                entry.Nodes.Add(recorded);
        }
        AddSkills(entry, "Skills", skills);
        if (entry.Nodes.Count == 0 && name.Length == 0)
            entry.Nodes.Add(LocalText.Text("Item details unavailable"));
        return entry;
    }

    private static string EssenceStatSignature(IEnumerable<Record> rows)
    {
        var values = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var attributes = Map(Catalog.Value, "attributes");
        foreach (var row in rows)
        {
            var id = Text(row, "attr_id");
            var value = HistoryArchive.Integer(row, "attr_val");
            var metadata = Map(attributes, id);
            // The catalog uses whole flat units and raw ratio units.
            var divisor = Text(metadata, "percent") == "False" ? Math.Max(1L, HistoryArchive.Integer(metadata, "divisor")) : 1L;
            if (id.Length == 0 || value <= 0 || value % divisor != 0 || values.ContainsKey(id)) return "";
            values.Add(id, value / divisor);
        }
        return String.Join("|", values.Select(stat => stat.Key + "#" + stat.Value.ToString(CultureInfo.InvariantCulture)));
    }

    private static bool AttributeGroup(TreeNode parent, string title, Record attrs)
    {
        var node = new TreeNode(LocalText.Text(title));
        if (!AddAttributes(node, Rows(attrs, "attrs"), true)) return false;
        parent.Nodes.Add(node);
        return true;
    }

    private static bool AddSkills(TreeNode node, string title, IEnumerable<Record> rows, string key = "skill_id")
    {
        var skills = rows.Where(row => Text(row, key).Length > 0).GroupBy(row => Text(row, key)).Select(g => g.Last()).ToArray();
        if (skills.Length == 0) return false;
        var list = Add(node, title, LocalText.Format("{0} recorded", skills.Length));
        var missing = 0;
        foreach (var skill in skills)
        {
            var id = Text(skill, key);
            var name = GameNames.Lookup("skill", id);
            if (name.Length == 0 || name.Length > 45) { ++missing; continue; }
            var level = First(skill, "skill_lv", "skill_level", "gene_lv");
            list.Nodes.Add(String.IsNullOrEmpty(level) || level == "0" ? name :
                name + "  ·  " + LocalText.Format("Level {0}", level));
        }
        if (missing > 0) list.Nodes.Add(LocalText.Format("{0} names unavailable", missing));
        return true;
    }

    private static void PopulateDiagnostics(TreeNode node, object value)
    {
        var data = value as Record;
        if (data != null)
        {
            foreach (var pair in data.OrderBy(pair => pair.Key))
            {
                var child = node.Nodes.Add(pair.Key);
                string help;
                if (DiagnosticHelp.TryGetValue(pair.Key, out help)) child.ToolTipText = LocalText.Text(help);
                AddDiagnosticValue(child, pair.Value);
            }
            return;
        }
        var list = value as object[];
        if (list != null)
        {
            for (var index = 0; index < list.Length; ++index)
                AddDiagnosticValue(node.Nodes.Add((index + 1).ToString(CultureInfo.CurrentCulture)), list[index]);
            if (list.Length == 0) node.Nodes.Add("—");
        }
        else node.Text += "  ·  " + (value == null ? LocalText.Text("Unknown") : Scalar(value));
    }

    private static void AddDiagnosticValue(TreeNode node, object value)
    {
        var fields = value as Record;
        var items = value as object[];
        if ((fields != null && fields.Count > 0) || (items != null && items.Length > 0))
            LoadOnExpand(node, child => PopulateDiagnostics(child, value));
        else if (fields != null || items != null)
            node.Text += "  ·  —";
        else
            node.Text += "  ·  " + (value == null ? LocalText.Text("Unknown") : Scalar(value));
    }

    private static string Locale { get { return LocalText.Language == "ja" ? "ja-JP" : "zh-CN"; } }

    private static string CatalogName(string group, string id)
    {
        var value = Text(Map(Map(Catalog.Value, Locale), group), id);
        return value.Length != 0 ? value : Text(Map(Map(Catalog.Value, "zh-CN"), group), id);
    }

    public static string BuffName(string id)
    {
        var name = CatalogName("buffs", id);
        return name.Length == 0 ? LocalText.Format("Buff {0}", id) : name + "  ·  " + id;
    }

    public static string BuffDisplayName(string id)
    {
        return Prefer(CatalogName("buffs", id), LocalText.Format("Buff {0}", id));
    }

    public static string BuffDescription(string id)
    {
        var name = CatalogName("buffs", id);
        var description = CatalogName("buff_descriptions", id);
        return description.TrimEnd('。', '.') == name.TrimEnd('。', '.') ? "" : description;
    }

    public static bool IsNamedBuff(string id) { return CatalogName("buffs", id).Length > 0; }

    private static string LocalizedCatalogName(Record names)
    {
        return Prefer(Text(names, Locale), Text(names, "zh-CN"));
    }

    private static TreeNode Add(TreeNode parent, string label, string value, bool translate = true)
    {
        var title = translate ? LocalText.Text(label) : label;
        return parent.Nodes.Add(value.Length == 0 ? title : title + "  ·  " + value);
    }

    private static void AddKnown(TreeNode parent, string label, string value)
    {
        if (value.Length != 0) Add(parent, label, value);
    }

    private static string Prefer(string value, string fallback) { return value.Length == 0 ? fallback : value; }

    private static IEnumerable<Record> Rows(Record value, string key) { return HistoryArchive.Array(value, key).OfType<Record>(); }
    private static Record Map(Record value, string key) { return HistoryArchive.Map(value, key); }
    private static string Text(Record value, string key) { return HistoryArchive.Text(value, key); }
    private static string Scalar(object value) { return Convert.ToString(value, CultureInfo.InvariantCulture); }

    private static string First(Record record, params string[] keys)
    {
        return keys.Select(key => Text(record, key)).FirstOrDefault(value => value.Length != 0) ?? "";
    }

    private static string[] Ids(Record record, params string[] keys)
    {
        return keys.Select(key => HistoryArchive.Value(record, key))
            .Select(value => (value as object[] ?? new[] { value }).Select(Scalar)
                .Where(id => !String.IsNullOrEmpty(id) && id != "0").Distinct().ToArray())
            .FirstOrDefault(ids => ids.Length > 0) ?? new string[0];
    }
}
