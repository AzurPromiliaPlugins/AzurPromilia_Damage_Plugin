using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

internal sealed class DamageSummary
{
    public readonly ulong DurationNs;
    public readonly DamageActor[] Actors;
    public readonly decimal TotalDamage;
    public readonly double? TotalDps;
    public readonly bool Incomplete;
    public readonly ulong EncounterId;
    public readonly string EndReason;
    public string HistoryId;
    public string HistoryError;

    private DamageSummary(ulong durationNs, DamageActor[] actors, bool incomplete, ulong encounterId, string endReason)
    {
        DurationNs = durationNs;
        Actors = actors;
        Incomplete = incomplete;
        EncounterId = encounterId;
        EndReason = endReason;
        foreach (var actor in actors)
        {
            TotalDamage += actor.Damage;
            if (actor.Dps.HasValue)
                TotalDps = (TotalDps ?? 0) + actor.Dps.Value;
        }
    }

    public static bool TryRead(string json, out DamageSummary result, out bool equipmentInventoryReceived)
    {
        result = null;
        equipmentInventoryReceived = false;
        Dictionary<string, object> summary;
        try
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
            summary = serializer.DeserializeObject(json) as Dictionary<string, object>;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }

        object kind, actorValues, incomplete;
        ulong duration;
        if (summary == null || !summary.TryGetValue("kind", out kind)) return false;
        equipmentInventoryReceived = (kind as string) == "equipment_inventory_received";
        if ((kind as string) != "damage_summary" ||
            !ReadUnsigned(summary, "observed_duration_ns", out duration) ||
            !summary.TryGetValue("incomplete", out incomplete) || !(incomplete is bool) ||
            !summary.TryGetValue("actors", out actorValues) || !(actorValues is object[]))
            return false;

        var values = (object[])actorValues;
        var actors = new DamageActor[values.Length];
        for (var i = 0; i < values.Length; ++i)
        {
            var actor = values[i] as Dictionary<string, object>;
            ulong id, damage;
            object rate;
            if (actor == null || !ReadUnsigned(actor, "source_id", out id) ||
                !ReadUnsigned(actor, "damage", out damage) || damage == 0 ||
                !actor.TryGetValue("observed_dps", out rate))
                return false;

            double dps = 0;
            if (rate != null &&
                (!Double.TryParse(Convert.ToString(rate, CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out dps) || Double.IsNaN(dps) || Double.IsInfinity(dps) || dps < 0))
                return false;
            var name = ReadText(actor, "name");
            actors[i] = new DamageActor(id, damage, rate == null ? (double?)null : dps,
                String.IsNullOrEmpty(name) ? LocalText.Text("Unknown source") : name, ReadDetails(actor));
        }
        ulong encounterId;
        ReadUnsigned(summary, "encounter_id", out encounterId);
        result = new DamageSummary(duration, actors, (bool)incomplete, encounterId, ReadText(summary, "end_reason"));
        result.HistoryId = ReadText(summary, "history_id");
        result.HistoryError = ReadText(summary, "history_error");
        return true;
    }

    private static string ReadText(Dictionary<string, object> record, string key)
    {
        object raw;
        return record.TryGetValue(key, out raw) ? raw as string : null;
    }

    private static IEnumerable<Dictionary<string, object>> ReadEntries(Dictionary<string, object> record, string key)
    {
        object raw;
        if (!record.TryGetValue(key, out raw) || !(raw is object[]))
            yield break;
        foreach (var value in (object[])raw)
        {
            var entry = value as Dictionary<string, object>;
            if (entry != null)
                yield return entry;
        }
    }

    private static DamageDetail[] ReadDetails(Dictionary<string, object> actor)
    {
        var details = new List<DamageDetail>();
        foreach (var source in ReadEntries(actor, "sources"))
        {
            ulong damage, hits;
            var name = ReadText(source, "name");
            if (ReadUnsigned(source, "damage", out damage) && ReadUnsigned(source, "hits", out hits))
                details.Add(new DamageDetail(name, "", "", damage, hits, true));
            foreach (var action in ReadEntries(source, "actions"))
            {
                var actionName = ReadText(action, "name");
                ulong actionId;
                if (actionName == "Unknown action")
                {
                    actionName = LocalText.Text("Unknown action");
                    if (ReadUnsigned(action, "action_id", out actionId) && actionId != 0)
                        actionName += " (" + actionId.ToString(CultureInfo.InvariantCulture) + ")";
                }
                if (ReadUnsigned(action, "damage", out damage) && ReadUnsigned(action, "hits", out hits))
                    details.Add(new DamageDetail(name, actionName, ReadText(action, "target"),
                        damage, hits, false));
            }
        }
        return details.ToArray();
    }

    private static bool ReadUnsigned(Dictionary<string, object> record, string key, out ulong value)
    {
        object raw;
        value = 0;
        return record.TryGetValue(key, out raw) && UInt64.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture),
            NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}

internal sealed class DamageActor
{
    public readonly ulong Id;
    public readonly ulong Damage;
    public readonly double? Dps;
    public readonly string Name;
    public readonly DamageDetail[] Details;

    public DamageActor(ulong id, ulong damage, double? dps, string name, DamageDetail[] details)
    {
        Id = id;
        Damage = damage;
        Dps = dps;
        Name = name;
        Details = details;
    }

    public override string ToString()
    {
        return Name + ", " + Damage.ToString("N0") + " damage, " +
            (Dps.HasValue ? Dps.Value.ToString("N1") + " DPS" : "DPS unavailable");
    }
}

internal sealed class DamageDetail
{
    public readonly string Source;
    public readonly string Action;
    public readonly string Target;
    public readonly ulong Damage;
    public readonly ulong Hits;
    public readonly bool IsTotal;

    public DamageDetail(string source, string action, string target, ulong damage, ulong hits, bool isTotal)
    {
        Source = source;
        Action = action;
        Target = target;
        Damage = damage;
        Hits = hits;
        IsTotal = isTotal;
    }
}
