"""DPS plugin model and encounter summaries."""

import json
from collections import Counter, defaultdict

from .damage_encounters import DamageEncounters, IDLE_NS
from .damage_packets import BATTLE_ROUTES, SERVER_DAMAGE, DamageBatches
from .combat_builds import BUILD_ROUTES, PARTY_ROUTES
from .combat_history import CombatHistory, HISTORY_ROUTES
if __package__ == "AzurPromilia_Damage_Plugin":
    from Localization.local_text import language, translator
else:
    from .local_text import language, translator


class Plugin:
    packet_routes = BATTLE_ROUTES | BUILD_ROUTES | PARTY_ROUTES | HISTORY_ROUTES | {SERVER_DAMAGE, (1, 11232)} | {
        (2, number) for number in (9103, 9104, 10006, 10008, 10009, 10783, 10805, 10806, 10808,
                                   11046, 11052, 11063, 11064, 11135)
    }

    def __init__(self, live, resources, emit, view):
        self.live = live
        self.emit = emit
        self.view = view
        locale = language()
        names = json.loads(resources["damage-names.json"])
        localized_names = resources.get(f"damage-names.{locale}.json")
        if localized_names:
            for table, values in json.loads(localized_names).items():
                if table in names and isinstance(values, dict):
                    names[table].update(values)
        else:
            published_name = translator(resources.get("publisher-names.tsv"), locale)
            for table in ("hero", "pet", "enemy", "hero_skill", "pet_skill", "enemy_skill"):
                names[table] = {number: published_name(name) for number, name in names[table].items()}
        self.encounter = DamageEncounters(names, translator(resources.get("interface.tsv"), locale))
        self.batches = DamageBatches()
        self.history = CombatHistory(self.encounter, live)
        self._reset()

    def _reset(self):
        self.damage = Counter()
        self.counts = Counter()
        self.server_targets = set()
        self.batch_actions = defaultdict(set)
        self.damage_times = {}
        self.dropped = 0
        self.malformed = 0
        self.error = None

    def dispatch(self, event):
        timestamp = int(event.get("timestamp_ns") or 0)
        reason = self.encounter.boundary(event)
        if (not reason and not self.damage and self.history.active and timestamp and not self.encounter.engaged()
                and timestamp - self.history.last_action >= IDLE_NS):
            reason = "Combat idle"
        if reason and (self.damage or self.history.active):
            self._publish(reason, timestamp)
            self.encounter.next_encounter()
            self._reset()

        changed = self.encounter.read_identity(event)
        if event["kind"] == "capture_gap":
            self.dropped += event["dropped"]
            changed = True
        elif event["kind"] == "capture_error":
            self.error = event["error"]
            changed = True
        hits, malformed = self.batches.decode(event)
        hits = self._record_damage(hits, timestamp, (event.get("direction"), event.get("message_id")) == SERVER_DAMAGE)
        self.history.dispatch(event, self.batches.observations, reason)
        if self.live and event["kind"] == "packet" and (event["direction"], event["message_id"]) == (2, 6031):
            self.view({"kind": "equipment_inventory_received"})
        self.malformed += malformed
        if self.live and (hits or malformed or changed and (self.damage or self.dropped or self.error)):
            self._publish()

    def _record_damage(self, hits, timestamp, server):
        counted = []
        for source, target, skill, element, damage in hits:
            if server and target not in self.server_targets:
                # A server notice supersedes the provisional batch totals for this target.
                self.server_targets.add(target)
                actions = self.batch_actions.pop(target, ())
                for action_source, action_skill, action_element in actions:
                    stats = self.encounter.actions[action_source]
                    self.damage[action_source] -= stats[target, action_skill, action_element, "damage"]
                    self.counts[action_source] -= stats[target, action_skill, action_element, "hits"]
                    if not self.counts[action_source]:
                        del self.damage[action_source], self.counts[action_source]
                self.encounter.remove_batch_actions(target, actions)
                self.damage_times.pop(target, None)
            elif not server and target in self.server_targets:
                continue
            if not server:
                self.batch_actions[target].add((source, skill, element))
            first, last, untimed = self.damage_times.get(target, (None, 0, 0))
            if timestamp:
                first = timestamp if first is None else min(first, timestamp)
                last = max(last, timestamp)
            else:
                untimed += 1
            self.damage_times[target] = first, last, untimed
            self.damage[source] += damage
            self.counts[source] += 1
            counted.append((source, target, skill, element, damage))
        self.encounter.record(counted, timestamp)
        return counted

    def finish(self):
        if self.damage or self.encounter.number == 1 or self.history.active:
            self._publish("Input ended")
        else:
            self.history.before_boundary("Input ended", None, 0)

    def _publish(self, reason=None, timestamp=0):
        self.encounter.reason = reason
        timed = [value for value in self.damage_times.values() if value[0] is not None]
        duration = max(value[1] for value in timed) - min(value[0] for value in timed) if timed else 0
        untimed = sum(value[2] for value in self.damage_times.values())
        actors = [{"source_id": str(source), "damage": damage, "hits": self.counts[source],
                   "observed_dps": damage * 1e9 / duration if duration and not untimed else None}
                  for source, damage in sorted(self.damage.items(), key=lambda entry: (-entry[1], entry[0]))]
        summary, player_summary = self.encounter.summaries({
            "kind": "damage_summary", "observed_duration_ns": duration, "actors": actors,
            "dropped_frames": self.dropped, "malformed_damage_records": self.malformed,
            "untimed_damage_records": untimed, "capture_error": self.error,
            "incomplete": bool(self.dropped or self.malformed or untimed or self.error),
        })
        journal = self.history.active
        if reason:
            self.history.before_boundary(reason, player_summary.copy(), timestamp)
        if self.history.error:
            summary["history_error"] = self.history.error
        self.emit(summary)
        self.view({**player_summary, "history_id": journal.key if journal else None,
                   "history_error": self.history.error}, replace=reason is None)
