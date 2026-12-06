using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Record = System.Collections.Generic.Dictionary<string, object>;

internal sealed class HistoryArchive
{
    private const long MaximumEntry = 256L * 1024 * 1024;
    private const int MaximumLine = 16 * 1024 * 1024;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = MaximumLine };
    private readonly Dictionary<string, Tuple<Record, bool>> buildUnits = new Dictionary<string, Tuple<Record, bool>>(StringComparer.Ordinal);
    public Record Manifest;
    public readonly List<Record> Events = new List<Record>();
    public readonly List<Record> Builds = new List<Record>();
    public bool Partial;
    public bool LegacyMixedDamage;

    public static string Folder
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("AZUR_DAMAGE_HISTORY");
            return String.IsNullOrWhiteSpace(configured) ? Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "AzurPromilia", "DamageCounter", "History") : configured;
        }
    }

    public static HistoryArchive Read(string path, bool data)
    {
        var result = new HistoryArchive();
        result.Partial = Path.GetExtension(path).Equals(".partial", StringComparison.OrdinalIgnoreCase);
        using (var file = OpenFile(path, ref result.Partial))
        {
            if (result.Partial)
            {
                using (var stream = new StreamReader(file, Encoding.UTF8))
                {
                    result.Manifest = result.ReadRecord(stream.ReadLine());
                    if (data)
                    {
                        string line;
                        while ((line = stream.ReadLine()) != null)
                        {
                            Record row;
                            try { row = result.ReadRecord(line); }
                            catch (InvalidDataException) { if (stream.EndOfStream) break; throw; }
                            switch (Text(row, "kind"))
                            {
                                case "summary": result.Manifest = row; break;
                                case "build": result.Builds.Add(row); break;
                                default: result.Events.Add(row); break;
                            }
                        }
                    }
                }
            }
            else
            {
                using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
                {
                    using (var manifest = Open(archive, "manifest.json"))
                        result.Manifest = result.ReadRecord(manifest.ReadLine());
                    if (data)
                    {
                        result.ReadRows(archive, "events.jsonl", result.Events);
                        result.ReadRows(archive, "builds.jsonl", result.Builds);
                    }
                }
                result.Partial = Text(result.Manifest, "reason").Length == 0 || Text(result.Manifest, "partial") == "True";
            }
        }
        Guid id;
        if (Text(result.Manifest, "version") != "1" || !Guid.TryParseExact(Text(result.Manifest, "id"), "N", out id))
            throw new InvalidDataException(LocalText.Text("Unsupported encounter file."));
        if (data && result.Partial)
        {
            var actors = Map(result.Manifest, "actors");
            foreach (var entry in result.Events.Where(row => Text(row, "kind") == "actors"))
                foreach (var pair in Map(entry, "actors")) actors[pair.Key] = pair.Value;
            result.Manifest["actors"] = actors;
        }
        if (data && (result.Partial || Text(result.Manifest, "damage_policy").Length == 0))
        {
            var hits = result.Events.Where(row => Text(row, "kind") == "hit").ToArray();
            var serverTargets = new HashSet<string>(hits.Where(row => Text(row, "route") == "11115")
                .Select(row => Text(row, "target")));
            foreach (var row in hits.Where(row => Text(row, "route") != "11115" && serverTargets.Contains(Text(row, "target"))))
            {
                if (Text(result.Manifest, "damage_policy") == "server_per_target")
                    row["kind"] = "batch_estimate";
                else
                    result.LegacyMixedDamage = true;
            }
        }
        if (data)
            foreach (var build in result.Builds.SelectMany(row => Map(row, "players").Values.OfType<Record>()))
                foreach (var slot in Array(build, "slots").OfType<Record>())
                {
                    var character = Text(slot, "character_id");
                    var kibo = Text(slot, "kibo_id");
                    if (character.Length > 0 && character != "0") result.buildUnits[character] = Tuple.Create(slot, false);
                    if (kibo.Length > 0 && kibo != "0") result.buildUnits[kibo] = Tuple.Create(slot, true);
                }
        return result;
    }

    private static FileStream OpenFile(string path, ref bool partial)
    {
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, share); }
        catch (FileNotFoundException)
        {
            if (!partial) throw;
            // The encounter may have finalized after the history list was populated.
            var archive = new FileStream(Path.ChangeExtension(path, ".azurfight"), FileMode.Open, FileAccess.Read, share);
            partial = false;
            return archive;
        }
    }

    private void ReadRows(ZipArchive archive, string name, List<Record> rows)
    {
        using (var stream = Open(archive, name))
        {
            string line;
            while ((line = stream.ReadLine()) != null)
                rows.Add(ReadRecord(line));
        }
    }

    private static StreamReader Open(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name);
        if (entry == null || entry.Length > (name == "manifest.json" ? MaximumLine : MaximumEntry))
            throw new InvalidDataException(LocalText.Text("Unsupported encounter file."));
        return new StreamReader(entry.Open(), Encoding.UTF8);
    }

    private Record ReadRecord(string line)
    {
        try
        {
            var value = line == null || line.Length > MaximumLine ? null : json.DeserializeObject(line) as Record;
            if (value != null)
                return value;
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        throw new InvalidDataException(LocalText.Text("Unsupported encounter file."));
    }

    public void Export(string path)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
            {
                var manifest = new Record(Manifest);
                manifest["partial"] = Partial;
                manifest.Remove("pid");
                WriteRows(archive, "manifest.json", new[] { manifest });
                WriteRows(archive, "events.jsonl", Events);
                WriteRows(archive, "builds.jsonl", Builds);
            }
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    private void WriteRows(ZipArchive archive, string name, IEnumerable<Record> rows)
    {
        using (var output = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false)))
            foreach (var row in rows)
                output.WriteLine(json.Serialize(row));
    }

    public static object Value(Record row, string key)
    {
        object value;
        return row != null && row.TryGetValue(key, out value) ? value : null;
    }

    public static Record Map(Record row, string key) { return Value(row, key) as Record ?? new Record(); }
    public static object[] Array(Record row, string key) { return Value(row, key) as object[] ?? new object[0]; }
    public static string Text(Record row, string key) { return Convert.ToString(Value(row, key), CultureInfo.InvariantCulture) ?? ""; }

    public static long Integer(Record row, string key)
    {
        long value;
        return Int64.TryParse(Text(row, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
    }

    public long Start { get { return Integer(Manifest, "start_ns"); } }
    public long End
    {
        get
        {
            var end = Integer(Manifest, "end_ns");
            return end > Start ? end : Events.Aggregate(Start, (last, row) => Math.Max(last, Integer(row, "time_ns")));
        }
    }

    public string Actor(string id)
    {
        if (String.IsNullOrEmpty(id) || id == "0")
            return "—";
        var actor = ActorRecord(id);
        var custom = Text(actor, "custom_name");
        if (custom.Length > 0) return custom;
        var name = GameNames.Lookup(Text(actor, "kind"), Text(actor, "config_id"));
        if (name.Length > 0) return name;
        Tuple<Record, bool> slot;
        if (buildUnits.TryGetValue(CanonicalActor(id), out slot))
        {
            name = GameNames.SlotName(slot.Item1, slot.Item2);
            if (name.Length > 0 && name != "—") return name;
        }
        name = GameNames.Lookup("skill", Text(actor, "summon_skill"));
        if (name.Length > 0) return name;
        name = Text(actor, "name");
        return name.Length == 0 ? id : LocalText.Text(GameNames.Localize(name));
    }

    private Record ActorRecord(string id) { return Map(Map(Manifest, "actors"), id); }

    public string CanonicalActor(string id)
    {
        var canonical = Text(ActorRecord(id), "canonical_id");
        return canonical.Length > 0 && canonical != "0" ? canonical : id;
    }

    public string ActionActor(string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (seen.Add(id))
        {
            var canonical = CanonicalActor(id);
            var parent = Text(ActorRecord(canonical), "summoner_id");
            if (parent.Length == 0 || parent == "0") return canonical;
            id = parent;
        }
        return CanonicalActor(id);
    }

    public string ActorKind(string id)
    {
        id = CanonicalActor(id);
        var kind = Text(ActorRecord(id), "kind");
        if (kind.Length > 0) return kind;
        Tuple<Record, bool> slot;
        if (buildUnits.TryGetValue(id, out slot)) return slot.Item2 ? "pet" : "hero";
        ulong unit;
        if (!UInt64.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out unit)) return "";
        return unit >> 56 == 2 ? "pet" : unit >> 56 == 1 ? "hero" : "";
    }

    public string Player(string actor)
    {
        return Text(Map(Map(Manifest, "actors"), actor), "player");
    }

    public string ReportedSkill(Record row)
    {
        var skill = Text(row, "skill");
        // Server damage notices carry an effect configuration ID instead of the cast skill.
        if (Text(row, "route") == "11115" && ActorKind(ActionActor(Text(row, "source"))) == "pet")
        {
            var mapped = GameNames.KiboSkillForEffect(skill);
            if (mapped.Length > 0) return mapped;
        }
        return skill;
    }

    public string Label(Record row)
    {
        var skill = ReportedSkill(row);
        if (GameNames.IsKiboPreparation(skill)) return LocalText.Text("Kibo skill preparation");
        var name = GameNames.Lookup("skill", skill);
        if (name.Length != 0)
            return name;
        name = Text(row, "label");
        if (name.Length != 0) return LocalText.Text(GameNames.Localize(name));
        return skill.Length > 0 && skill != "0" ? skill : Text(row, "buff_id");
    }
}
