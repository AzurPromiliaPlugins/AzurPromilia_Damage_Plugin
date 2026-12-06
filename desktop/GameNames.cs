using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using Record = System.Collections.Generic.Dictionary<string, object>;

internal static class GameNames
{
    private static readonly Lazy<Record> Mainland = new Lazy<Record>(() => ReadCatalog("damage-names.json"));
    private static readonly Lazy<Record> Japanese = new Lazy<Record>(() => ReadCatalog("damage-names.ja.json"));
    private static readonly Lazy<Record> KiboEffects = new Lazy<Record>(() => HistoryArchive.Map(Mainland.Value, "kibo_effect_skills"));
    private static readonly Lazy<HashSet<string>> KiboPreparations = new Lazy<HashSet<string>>(() => new HashSet<string>(
        HistoryArchive.Array(Mainland.Value, "kibo_preparation_skills")
            .Select(value => Convert.ToString(value, CultureInfo.InvariantCulture)), StringComparer.Ordinal));
    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Aliases =
        new Lazy<Dictionary<string, Dictionary<string, string>>>(ReadAliases);

    public static string Lookup(string kind, string id)
    {
        var name = LocalText.Language == "ja" ? HistoryArchive.Text(HistoryArchive.Map(Japanese.Value, kind), id) : "";
        if (name.Length > 0) return name;
        return Localize(HistoryArchive.Text(HistoryArchive.Map(Mainland.Value, kind), id));
    }

    public static bool IsKiboPreparation(string id) { return KiboPreparations.Value.Contains(id); }

    public static string KiboSkillForEffect(string id) { return HistoryArchive.Text(KiboEffects.Value, id); }

    public static string Localize(string value)
    {
        Dictionary<string, string> names;
        string resolved;
        return Aliases.Value.TryGetValue(LocalText.Language, out names) && names.TryGetValue(value, out resolved) ? resolved : value;
    }

    public static string SlotName(Record slot, bool kibo)
    {
        var record = HistoryArchive.Map(slot, kibo ? "kibo" : "character");
        var custom = kibo ? HistoryArchive.Text(record, "name") : "";
        if (custom.Length > 0) return custom;
        var name = Lookup(kibo ? "pet" : "hero", UnitConfigId(record, kibo));
        return name.Length > 0 ? name : LocalText.Text(Localize(HistoryArchive.Text(slot, kibo ? "kibo_name" : "character_name")));
    }

    public static string UnitConfigId(Record unit, bool kibo)
    {
        return (kibo ? new[] { "config_id", "pet_id" } : new[] { "conf_id", "hero_conf_id", "hero_id" })
            .Select(key => HistoryArchive.Text(unit, key)).FirstOrDefault(id => id.Length > 0 && id != "0") ?? "";
    }

    public static Record ReadCatalog(string resource)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
        {
            if (stream == null) return new Record();
            using (var reader = new StreamReader(stream))
                return new JavaScriptSerializer().DeserializeObject(reader.ReadToEnd()) as Record ?? new Record();
        }
    }

    private static Dictionary<string, Dictionary<string, string>> ReadAliases()
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("publisher-names.tsv"))
        using (var reader = new StreamReader(stream))
        {
            var languages = reader.ReadLine().Split('\t');
            var rows = new List<string[]>();
            string line;
            while ((line = reader.ReadLine()) != null) rows.Add(line.Split('\t'));
            return languages.Select((language, column) => new { language, column }).ToDictionary(
                item => item.language, item => rows.Where(row => item.column < row.Length && row[item.column].Length > 0)
                    .SelectMany(row => row.Where(name => name.Length > 0)
                        .Select(name => new { Alias = name, Name = row[item.column] }))
                    .GroupBy(pair => pair.Alias, StringComparer.Ordinal)
                    .Where(group => group.Select(pair => pair.Name).Distinct().Count() == 1)
                    .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.Ordinal));
        }
    }
}
