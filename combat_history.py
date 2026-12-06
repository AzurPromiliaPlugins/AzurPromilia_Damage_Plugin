"""An incremental combat journal and portable encounter archive."""

from collections import Counter, deque
from copy import deepcopy
import json
import os
from pathlib import Path
from time import time_ns
from uuid import uuid4
from zipfile import ZIP_DEFLATED, ZipFile

from .combat_builds import CombatBuilds, select, unit_id
from .damage_packets import BATTLE_ROUTES, BATTLE_TYPE, SERVER_DAMAGE, DamageBatches


ACTION_ROUTES = {(1, 11100), (1, 11102), (2, 11101), (2, 11103), (2, 10796)}
HISTORY_ROUTES = ACTION_ROUTES | {(2, i) for i in (9590, 9608, 10795, 11131)}
SECOND = 1_000_000_000
SERVER_NOTICE_DELAY_NS = 250_000_000


def json_line(row):
    return json.dumps(row, ensure_ascii=True, separators=(",", ":")) + "\n"


def history_path():
    if root := os.environ.get("AZUR_DAMAGE_HISTORY"):
        return Path(root)
    if root := os.environ.get("LOCALAPPDATA"):
        return Path(root) / "AzurPromilia" / "DamageCounter" / "History"
    return None


class Journal:
    def __init__(self, root, start, map_id, revision, live, local_player):
        self.key = uuid4().hex
        root.mkdir(parents=True, exist_ok=True)
        self.partial = root / (self.key + ".partial")
        self.final = root / (self.key + ".azurfight")
        self.meta = {"version": 1, "id": self.key, "recorded_ns": str(time_ns()), "start_ns": str(start),
                     "map_id": map_id, "catalog": revision, "live": live, "pid": os.getpid(),
                     "buff_ids_decoded": True, "damage_policy": "server_per_target"}
        if local_player:
            self.meta["local_player"] = str(local_player)
        self.append([{"kind": "header", **self.meta}])

    def append(self, rows):
        if rows:
            with self.partial.open("a", encoding="utf-8", newline="\n") as output:
                output.writelines(json_line(row) for row in rows)

    def finish(self):
        temporary = self.final.with_suffix(".tmp")
        server_targets = set(self.meta.get("server_damage_targets", ()))
        try:
            with ZipFile(temporary, "w", compression=ZIP_DEFLATED) as archive:
                archive.writestr("manifest.json", json_line(self.meta))
                for filename in ("events.jsonl", "builds.jsonl"):
                    with self.partial.open(encoding="utf-8") as source, archive.open(filename, "w") as output:
                        for line in source:
                            if line.startswith(('{"kind":"header",', '{"kind":"summary",')):
                                continue
                            if line.startswith('{"kind":"build",') == (filename == "builds.jsonl"):
                                if server_targets and line.startswith('{"kind":"hit",'):
                                    row = json.loads(line)
                                    if row["route"] in (10705, 10706) and row["target"] in server_targets:
                                        row["kind"] = "batch_estimate"
                                        line = json_line(row)
                                output.write(line.encode("utf-8"))
            with temporary.open("rb+") as stream:
                os.fsync(stream.fileno())
            os.replace(temporary, self.final)
            self.partial.unlink(missing_ok=True)
        finally:
            temporary.unlink(missing_ok=True)


class CombatHistory:
    def __init__(self, encounter, live):
        self.encounter = encounter
        self.live = live
        self.root = history_path()
        self.builds = CombatBuilds()
        self.active = None
        self.pending = None
        self.recording_failed = False
        self.error = None
        self.reset_map()
        self.last_time = 0
        self.last_action = 0

    def reset_map(self):
        self.buffs = {}
        self.action_keys = {}
        self.action_refs = {}
        self.effect_refs = {}
        self.effect_actions = {}
        self.effect_configs = {}
        self.notice_matches = {}
        self.active_actions = {}
        self.previous_events = deque()

    def before_boundary(self, reason, summary, timestamp):
        try:
            self._close_encounter(reason, summary, timestamp)
        except (OSError, ValueError, TypeError) as exc:
            self.error = str(exc)
        if reason == "Input ended":
            self._finish_pending()

    def _close_encounter(self, reason, summary, timestamp):
        if self.active:
            journal = self.active
            self.active = None
            if not self.saw_combat:
                journal.partial.unlink(missing_ok=True)
                return
            self._finish_pending()
            if reason == "Combat idle":
                timestamp = self.encounter.last_hit or self.last_action or timestamp
            last_hit = self.encounter.last_hit or 0
            if self.last_clear and last_hit <= self.last_clear + SERVER_NOTICE_DELAY_NS:
                timestamp = max(last_hit, self.last_clear)
                journal.meta["end_marker"] = "clear"
            coverage = dict(self.coverage)
            estimates = sum(self.batch_candidates[target] for target in self.server_targets)
            if estimates:
                coverage["hit"] -= estimates
                coverage["batch_estimate"] = estimates
            journal.meta.update({"end_ns": str(timestamp or self.last_time or int(journal.meta["start_ns"])),
                                 "reason": reason, "summary": summary, "actors": self._actors(),
                                 "coverage": coverage, "server_damage_targets": sorted(self.server_targets)})
            if self.encounter.local_player:
                journal.meta.setdefault("local_player", str(self.encounter.local_player))
            journal.append([{"kind": "summary", **journal.meta}])
            self.pending = journal
            if reason in ("Map change", "Input ended"):
                self._finish_pending()

    def _finish_pending(self):
        if self.pending:
            journal = self.pending
            self.pending = None
            try:
                journal.finish()
            except (OSError, ValueError, TypeError) as exc:
                # Keep the journal readable if writing the archive fails.
                self.error = str(exc)
            else:
                self.error = None

    def _actors(self):
        actors = {}
        for unit in self.units:
            instance = int(unit)
            owner = self.encounter.owner(instance)
            canonical = self.encounter.pet_instances.get(instance, instance)
            kind, config, custom = self.encounter.units.get(canonical, (None, 0, ""))
            parent, summon_skill = self.encounter.summoners.get(canonical, (0, 0))
            actors[unit] = {"name": self.encounter.unit_name(instance), "player": str(owner) if owner else None,
                            "kind": kind, "canonical_id": str(canonical)}
            if config:
                actors[unit]["config_id"] = config
            if custom:
                actors[unit]["custom_name"] = custom
            if parent:
                actors[unit]["summoner_id"] = str(parent)
            if summon_skill:
                actors[unit]["summon_skill"] = summon_skill
        return actors

    def dispatch(self, event, observations, reason):
        if self.root is None:
            return
        if reason:
            self.recording_failed = False
        try:
            self._dispatch(event, observations, reason)
        except (OSError, ValueError, TypeError) as exc:
            self.error = str(exc)
            # Leave the saved rows in the partial journal and resume at the next boundary.
            self.active = None
            self.recording_failed = True

    def _dispatch(self, event, observations, reason):
        timestamp = int(event.get("timestamp_ns") or 0)
        self.last_time = max(self.last_time, timestamp)
        route = event.get("direction"), event.get("message_id")
        fields = event.get("fields", {})
        if reason == "Map change":
            self._finish_pending()
            self.reset_map()
            self.builds.formations.clear()
            self.builds.visible_slots.clear()
            self.builds.control.clear()
            self.builds.invalidate_attribute_totals()
        previous_control = dict(self.builds.control)
        if event["kind"] == "packet" and route[0] == 2:
            self.builds.read(route[1], fields, self.encounter)

        rows = list(observations)
        issue = event["kind"] in ("capture_gap", "capture_error", "packet_error", "untyped_packet")
        if issue:
            rows.append({"kind": "gap", "issue": event["kind"], **select(event, ("dropped", "error"))})
            self.buffs.clear()
            self.action_keys.clear()
            self.action_refs.clear()
            self.effect_refs.clear()
            self.effect_actions.clear()
            self.effect_configs.clear()
            self.notice_matches.clear()
            self.active_actions.clear()
            self.builds.control.clear()
            if event["kind"] in ("capture_gap", "capture_error"):
                self.builds.pending_player_data.clear()
                self.builds.invalidate_attribute_totals()
        if route in ACTION_ROUTES and fields:
            if action := self._action(route, fields):
                rows.append(action)
        if route in {(2, 11052), (2, 5008), (2, 9103), (2, 9104)} and reason != "Map change":
            for owner, unit in self.builds.control.items():
                if previous_control.get(owner) and previous_control[owner] != unit:
                    rows.append({"kind": "swap", "source": unit, "previous": previous_control.get(owner)})
        if route == (2, 10009):
            for info in fields.get("infos", ()):
                if info.get("alive_state") == 1 and info.get("hp") == 0:
                    rows.append({"kind": "death", "source": unit_id(info.get("uuid")),
                                 "target": unit_id(info.get("final_blow_guid"))})
        if route == (2, 9103) and fields.get("cmd") == 48:
            for item in fields.get("map_info", {}).get("objs", ()):
                if item.get("complete") and "battle_group" in item.get("expand_data", {}):
                    rows.append({"kind": "clear", "object_id": item.get("obj_id")})

        if route in {(2, 9590), (2, 9608)} and fields.get("info"):
            rows.extend(self._official(route[1], fields))

        starts = any(row["kind"] == "hit" or row["kind"] == "action" and
                     self.encounter.owner(int(row["source"])) for row in rows)
        if starts and timestamp:
            self.last_action = timestamp
        stamp = {"time_ns": str(timestamp or (self.last_time if issue else 0)),
                 "time_estimated": bool(issue and not timestamp), "sequence": event.get("sequence"), "direction": route[0],
                 "route": route[1]}
        if not self.active and starts and not self.recording_failed:
            self._finish_pending()
            key = self.encounter.map_key
            self.active = Journal(self.root, timestamp, key[0] if key else None,
                                  self.encounter.names.get("revision"), self.live, self.encounter.local_player)
            self.snapshot = None
            self.last_actors = {}
            self.units = set()
            self.participants = set()
            self.coverage = Counter()
            self.batch_candidates = Counter()
            self.server_targets = set()
            self.last_clear = 0
            self.saw_combat = False
            baseline = [{**buff, **stamp, "kind": "buff_baseline"} for buff in self.buffs.values()]
            self.active.append(baseline)
            self.units.update(row["target"] for row in baseline)
            self.units.update(row["source"] for row in baseline if row.get("source"))
            self.active.append([row for row in self.previous_events if row["kind"] == "gap"])
            self.previous_events.clear()

        rows.extend(self._buff_rows(route, event))
        for row in observations:
            action = self.action_refs.get(row.get("action_ref")) or self.effect_actions.get(row.get("effect_instance"))
            if action and action[0] == row["source"]:
                row["execution"] = action[2]
                row["execution_skill"] = action[1]
                row["execution_label"] = self.encounter.names["skill"].get(str(action[1]))
            if row["kind"] == "hit" and timestamp:
                self._link_server_notice(route, row, timestamp)
        for row in rows:
            row.update(stamp)
            if row.get("skill"):
                row["label"] = self.encounter.names["skill"].get(str(row["skill"]))
            if row.get("source") and row["kind"] in ("hit", "heal", "zero_hit", "action"):
                source = int(row["source"])
                owner = self.encounter.owner(source)
                active = self.builds.control.get(owner)
                if active:
                    canonical = str(self.encounter.pet_instances.get(source, source))
                    pairs = self.builds.formations.get(owner, ())
                    if any(canonical in pair for pair in pairs):
                        row["on_field"] = any(active == hero and canonical in (hero, pet) for hero, pet in pairs)
        if self.active:
            if route == SERVER_DAMAGE:
                self.server_targets.update(row["target"] for row in observations if row["kind"] == "hit")
            elif route in BATTLE_ROUTES:
                self.batch_candidates.update(row["target"] for row in observations if row["kind"] == "hit")
            self.saw_combat |= self.encounter.engaged() or any(row["kind"] == "hit" for row in observations)
            for row in rows:
                if row["kind"] == "clear":
                    self.last_clear = timestamp
                self.units.update(row[key] for key in ("source", "target") if row.get(key) and row[key] != "0")
                self.coverage[row["kind"]] += 1
                if row["kind"] in ("hit", "action") and row.get("source"):
                    if owner := self.encounter.owner(int(row["source"])):
                        self.participants.add(owner)
            builds = self.builds.snapshot(self.encounter, self.participants)
            update = {key: build for key, build in builds.items()
                      if self.snapshot is None or self.snapshot.get(key) != build}
            removed = sorted(self.snapshot.keys() - builds.keys()) if self.snapshot else []
            if self.snapshot is None or update or removed:
                rows.insert(0, {"kind": "build", **stamp, "players": update, "players_removed": removed})
                self.snapshot = deepcopy(builds)
            actors = self._actors()
            if changed_actors := {unit: info for unit, info in actors.items() if self.last_actors.get(unit) != info}:
                rows.insert(0, {"kind": "actors", **stamp, "actors": changed_actors})
                self.last_actors = actors
            self.active.append(rows)
        elif self.pending:
            if timestamp and timestamp - int(self.pending.meta["end_ns"]) > 30 * SECOND:
                self._finish_pending()
            else:
                try:
                    self.pending.append([row for row in rows if row["kind"] in (
                        "official", "confirmation", "action_echo", "stop_echo", "clear", "gap")])
                except (OSError, ValueError, TypeError) as exc:
                    self.error = str(exc)
                    self.pending = None
        else:
            self.previous_events.extend(row for row in rows if row["kind"] == "gap")
            while len(self.previous_events) > 16:
                self.previous_events.popleft()

    def _action(self, route, fields):
        source = unit_id(fields.get("unit_id") or fields.get("uint_id"))
        details = fields.get("skill", {})
        skill = int(details.get("skill_id") or fields.get("skill_id") or 0)
        if source == "0" or not skill:
            return None
        release = route[1] == 10796
        start = route[1] in (11100, 11101)
        clock = fields.get("op_time") or details.get("begin_time")
        key = (source, skill, str(clock), start)
        existing = self.action_keys.get(key) if clock and not release else None
        unit_skill = (source, skill)
        execution = existing or (uuid4().hex if start else self.active_actions.get(unit_skill))
        if clock and not release:
            self.action_keys[key] = execution
        ref = fields.get("verify_info", {}).get("battle_index")
        if start:
            if not existing:
                self.active_actions[unit_skill] = execution
            if ref:
                self.action_refs[str(ref)] = (source, skill, execution)
        elif not release and not existing:
            self.active_actions.pop(unit_skill, None)
        self._trim(self.action_keys)
        self._trim(self.action_refs)
        kind = "action_echo" if existing else "action"
        if not start:
            kind = "release" if release else "stop_echo" if existing else "action_stop"
        return {"kind": kind,
                "source": source, "skill": skill, "execution": execution, "game_time": clock, "battle_ref": ref,
                **select(details, ("slot", "index", "segment", "self_cd", "public_cd", "gcd"))}

    def _official(self, route, fields):
        for player in fields["info"]:
            if route == 9590:
                yield {"kind": "official", **select(player, ("player_id", "sum_dmg", "boss_dmg"))}
                continue
            units = []
            for pair in player.get("heros", ()):
                units.append({slot: self._official_unit(pair[slot], kind)
                              for slot, kind in (("hero_info", "hero"), ("kibo_info", "pet")) if slot in pair})
            yield {"kind": "official", "player_id": player.get("player_id"), "units": units}

    def _official_unit(self, unit, kind):
        values = select(unit, ("guid", "config_id", "level", "dmg", "heal", "take_dmg", "boss_dmg",
                               "boss_heal", "boss_take_dmg"))
        values["name"] = self.encounter.names[kind].get(str(unit.get("config_id"))) or self.encounter.unit_name(
            int(unit.get("guid") or 0))
        return values

    def _buff_rows(self, route, event):
        fields = event.get("fields", {})
        ids = fields.get("uint64_dic", ())
        batches = []
        if route in BATTLE_ROUTES and event.get("type") == BATTLE_TYPE:
            batches = [(item["element_info"], True) for item in fields.get("battle_info", ()) if "element_info" in item]
        elif route in {(2, 10795), (2, 11131)}:
            batches = [(item, False) for item in (fields.get("data", ()) if route[1] == 11131 else
                                                  (fields.get("chgInfo", {}),))]
        elif route in {(2, 11063), (2, 11064), (2, 11135)}:
            appearances = fields.get("obj", ()) if route[1] == 11064 else (fields,)
            units = fields.get("infos", ()) if route[1] == 11135 else (
                unit.get("cli_battle_data", {}) for item in appearances for unit in item.get("obj", {}).get("obj_data", ()))
            batches = [({**item, "tar_id": item.get("tar_id") or unit.get("unit_id")}, False)
                       for unit in units for item in unit.get("element_infos", ())]
        for item, indexed in batches:
            def resolve(value):
                return str(DamageBatches._actor_id(ids, value or 0)) if indexed else unit_id(value)

            target = resolve(item.get("tar_id"))
            instance = resolve(item.get("uniqueId"))
            info = item.get("buff", {})
            op = item.get("op")
            if target == "0" or instance == "0" or not op:
                continue
            key = target, instance
            old = self.buffs.get(key, {})
            raw_config = info.get("cfg_id")
            config = int(resolve(raw_config)) if raw_config else 0
            if config:
                self.effect_configs[instance] = config
                self._trim(self.effect_configs)
            begin = info.get("begin_time")
            if indexed and begin is not None and fields.get("base_time"):
                begin = str(int(fields["base_time"]) + int(begin))
            reference = item.get("verify_info", {})
            related = resolve(reference.get("related_index"))
            parent = resolve(item.get("parentUniqueId"))
            action = self.action_refs.get(related) or self.effect_refs.get(related) or self.effect_actions.get(parent)
            if action:
                if ref := reference.get("battle_index"):
                    self.effect_refs[str(ref)] = action
                    self._trim(self.effect_refs)
                self.effect_actions[instance] = action
                self._trim(self.effect_actions)
            duration = info.get("total_time") or info.get("duration_time_p")
            if not duration and (not config or config == old.get("buff_id")):
                duration = old.get("game_duration")
            row = {"kind": "buff", "target": target, "instance": instance, "op": op,
                   "buff_id": config or old.get("buff_id"),
                   "source": resolve(info.get("attacker_id") or info.get("source_id")) if
                   info.get("attacker_id") or info.get("source_id") else old.get("source"),
                   "stacks": info.get("layer", old.get("stacks")), "game_begin": begin,
                   "game_duration": duration}
            if action:
                row.update({"execution": action[2], "execution_skill": action[1], "battle_ref": reference.get("battle_index"),
                            "related_ref": related, "parent_instance": parent})
            if op in ("BuffOpe_Del", "BuffOpe_RemoteDel", 2, 12):
                self.buffs.pop(key, None)
            elif op in ("BuffOpe_Add", "BuffOpe_RemoteAdd", "BuffOpe_Chg", "BuffOpe_Combine", 1, 10, 3, 7) and row["buff_id"]:
                self.buffs[key] = row.copy()
            yield row

    @staticmethod
    def _trim(records):
        if len(records) > 8192:
            del records[next(iter(records))]

    def _link_server_notice(self, route, row, timestamp):
        server = route == SERVER_DAMAGE
        config = row["skill"] if server else self.effect_configs.get(row.get("effect_instance"))
        if not config or not (server or row.get("execution")):
            return
        key = row["source"], row["target"], row["damage"], config
        recent = self.notice_matches.get(key)
        if recent is not None:
            while recent and timestamp - recent[0][0] > SERVER_NOTICE_DELAY_NS:
                recent.popleft()
        if server:
            # The notice has no instance ID. Link only an unambiguous recent hit of the same effect.
            if recent and len(recent) == 1 and recent[0][0] <= timestamp:
                _, batch = recent.popleft()
                row.update(select(batch, ("execution", "execution_skill", "execution_label", "effect_instance")))
            if not recent:
                self.notice_matches.pop(key, None)
        else:
            if recent is None:
                recent = self.notice_matches[key] = deque(maxlen=8)
                self._trim(self.notice_matches)
            recent.append((timestamp, row))
