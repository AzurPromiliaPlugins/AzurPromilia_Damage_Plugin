"""Encounter boundaries and actor attribution for the Azur DPS plugin."""

from base64 import b64decode
from collections import Counter, defaultdict


IDLE_NS = 12_000_000_000
ENTITY_PACKETS = {11063, 11064, 11135}
PLAYER_PACKETS = {10783, 11046}
KINDS = {1: "Character", 2: "Kibo", 3: "Enemy", 4: "Enemy", 7: "Enemy"}
SKILL_FAMILY = {1: "hero_skill", 2: "pet_skill", 3: "enemy_skill", 4: "enemy_skill", 7: "enemy_skill"}
FIGHT_TO_NORMAL = 5


def packet_name(value):
    if not value:
        return ""
    try:
        return b64decode(value, validate=True).decode("utf-8").strip("\x00 ")
    except ValueError:
        return ""


class DamageEncounters:
    def __init__(self, names, translate=None):
        self.names = names
        self._text = translate if translate is not None else str
        self.number = 1
        self.map_key = None
        self.local_player = 0
        self.players = {}
        self.owners = {}
        self.units = {}
        self.summoners = {}
        self.pet_instances = {}
        self.source_families = {}
        self.relations = set()
        self.actions = defaultdict(Counter)
        self.last_hit = None
        self.reason = None

    def boundary(self, event):
        if event["kind"] in ("capture_gap", "capture_error"):
            self.relations.clear()
        if event["kind"] == "packet":
            route = event["direction"], event["message_id"]
            fields = event["fields"]
            if route in {(2, 9103), (2, 9104)}:
                key = self._map_key(fields)
                changed_map = key is not None and key != self.map_key
                left_map = fields.get("cmd") == 6 and fields.get("player_id") == self.local_player
                if self.map_key is not None and (changed_map or left_map):
                    return "Map change"
            if route in {(2, 10805), (2, 10806), (2, 10808)}:
                was_engaged = self.engaged()
                self._update_relations(route[1], fields)
                if was_engaged and not self.engaged():
                    return "Out of combat"
            if route in {(2, 10008), (2, 10009)} and self.local_player and not self.engaged():
                for info in fields.get("infos", ()):
                    unit = int(info.get("uuid") or info.get("guid") or 0)
                    if info.get("reason") == FIGHT_TO_NORMAL and self.owner(unit) == self.local_player:
                        return "Out of combat"
            if route == (1, 11232) and fields.get("combo_num") and not self.engaged():
                return "Combo ended"
        if self.last_hit and not self.engaged() and int(event.get("timestamp_ns", 0)) - self.last_hit >= IDLE_NS:
            return "Combat idle"
        return None

    @staticmethod
    def _map_key(fields):
        if fields.get("cmd") not in (None, 256, 257):
            return None
        world = fields.get("map_info", {})
        map_id = fields.get("map_id") or world.get("map_id")
        creator = fields.get("creator_id") or world.get("creator_id")
        return (map_id, creator) if map_id and creator else None

    def _update_relations(self, message_id, fields):
        def edges(node, player):
            ident = int(node.get("id", 0))
            return {((player, ident), (other_is_player, int(other)))
                    for other_is_player, key in ((False, "target_obj_ids"), (True, "player_obj_ids"))
                    for other in node.get(key, ()) if ident and int(other)}

        if message_id == 10808:
            self.relations = {edge for player, key in ((False, "obj_info"), (True, "player_info"))
                              for node in fields.get(key, ()) for edge in edges(node, player)}
        else:
            changed = edges(fields.get("info", {}), message_id == 10806)
            if fields.get("inc", False):
                self.relations.update(changed)
            else:
                self.relations.difference_update(changed)

    def engaged(self):
        return self.local_player != 0 and any(
            (ident == self.local_player if player else self.owners.get(ident) == self.local_player)
            for edge in self.relations for player, ident in edge)

    def read_identity(self, event):
        if event["kind"] != "packet" or event["direction"] != 2:
            return False
        message_id, fields = event["message_id"], event["fields"]
        changed = False
        if message_id in (9103, 9104):
            key = self._map_key(fields)
            if key is not None and key != self.map_key:
                self.map_key = key
                self.units = {unit: info for unit, info in self.units.items() if unit in self.owners}
                self.relations.clear()
                self.summoners.clear()
                self.pet_instances.clear()
                self.source_families.clear()
            elif fields.get("cmd") == 6 and fields.get("player_id") == self.local_player:
                self.relations.clear()
            if fields.get("cmd") == 256 and fields.get("player_id"):
                self.local_player = fields["player_id"]
            world = fields.get("map_info", fields)
            for player in world.get("players", ()):
                changed |= self._player(player)
            for obj in world.get("objs", ()):
                for monster in obj.get("expand_data", {}).get("battle_group", {}).get("monsters", ()):
                    unit, config = int(monster.get("uid", 0)), monster.get("enemy_pack") or monster.get("id", 0)
                    if unit and config:
                        changed |= self._unit(unit, "enemy", config)
        elif message_id in PLAYER_PACKETS:
            for player in fields.get("players", ()):
                changed |= self._view_player(player)
        elif message_id in (10006, 10008):
            for info in fields.get("heros" if message_id == 10006 else "infos", ()):
                unit = int(info.get("hero_guid") or info.get("guid") or 0)
                config = info.get("hero_conf_id") or info.get("conf_id")
                if unit and config:
                    changed |= self._unit(unit, "pet" if unit >> 56 == 2 else "hero", config)
                if unit and fields.get("pid"):
                    changed |= self.owners.get(unit) != fields["pid"]
                    self.owners[unit] = fields["pid"]
        elif message_id == 11052:
            info = fields.get("player_info", {})
            changed |= self._view_player(info)
            entering, leaving = int(fields.get("enter_uuid", 0)), int(fields.get("leave_uuid", 0))
            owner = info.get("player_id") or self.owners.get(leaving)
            if entering and owner:
                changed |= self.owners.get(entering) != owner
                self.owners[entering] = owner
        elif message_id in ENTITY_PACKETS:
            if message_id == 11135:
                for battle in fields.get("infos", ()):
                    changed |= self._battle_entity(battle)
            else:
                for appearance in fields.get("obj", ()) if message_id == 11064 else (fields,):
                    changed |= self._view_player(appearance.get("player", {}))
                    for item in appearance.get("obj", {}).get("obj_data", ()):
                        changed |= self._battle_entity(item.get("cli_battle_data", {}))
        return changed

    def _player(self, fields, player_id=0):
        player_id = fields.get("player_id") or player_id
        if not player_id:
            return False
        changed = False
        name = packet_name(fields.get("name"))
        if name and self.players.get(player_id) != name:
            self.players[player_id] = name
            changed = True
        group = fields.get("group", {})
        for kind, units_key, ids_key in (("hero", "heros", "hero_mid"), ("pet", "pets", "pet_cfgid")):
            configs = group.get(ids_key, ())
            for index, raw in enumerate(group.get(units_key, ())):
                if unit := int(raw):
                    changed |= self.owners.get(unit) != player_id
                    self.owners[unit] = player_id
                    if index < len(configs) and int(configs[index]):
                        changed |= self._unit(unit, kind, int(configs[index]))
        if control := int(group.get("control", 0)):
            changed |= self.owners.get(control) != player_id
            self.owners[control] = player_id
        return changed

    def _view_player(self, view):
        player_id = view.get("player_id") or view.get("player_info", {}).get("player_id")
        changed = self._player(view.get("player_info", {}), player_id)
        if player_id:
            for kind, item_key in (("hero", "hero"), ("pet", "pet_base_info")):
                item = view.get(item_key, {})
                battle = view.get(kind + "_battle_data", {})
                hp = view.get(kind + "_battle_info", {})
                unit = int(battle.get("unit_id") or hp.get("uuid") or item.get("guid") or 0)
                if unit:
                    changed |= self.owners.get(unit) != player_id
                    self.owners[unit] = player_id
                    config = item.get("config_id") or item.get("conf_id")
                    name = packet_name(item.get("pet_name")) if kind == "pet" else ""
                    if config or name:
                        changed |= self._unit(unit, kind, config or 0, name)
        return changed

    def _battle_entity(self, battle):
        unit = int(battle.get("unit_id", 0))
        if not unit:
            return False
        if summon := battle.get("summon_base_data"):
            link = int(summon.get("top_unit_id", 0)), summon.get("skill_id", 0)
            changed = self.summoners.get(unit) != link
            self.summoners[unit] = link
            return changed
        if pet := int(battle.get("pet_base_data", {}).get("source_pet_guid", 0)):
            if pet != unit:
                changed = self.pet_instances.get(unit) != pet
                self.pet_instances[unit] = pet
                return changed
        monster = battle.get("mon_base_data", {})
        config = monster.get("enemy_pack") or monster.get("mob_cfg_id")
        return self._unit(unit, "enemy", config) if config else False

    def _unit(self, unit, kind, config, name=""):
        old = self.units.get(unit)
        if old and old[:2] == (kind, config) and not name:
            return False
        self.units[unit] = kind, config, name
        return old != self.units[unit]

    def owner(self, unit):
        seen = set()
        while unit not in seen:
            if unit in self.owners:
                return self.owners[unit]
            player_id = unit & 0xffffffff
            if unit >> 56 in (1, 2) and player_id and (player_id == self.local_player or player_id in self.players):
                return player_id
            parent = self.pet_instances.get(unit) or self.summoners.get(unit, (0, 0))[0]
            if not parent:
                break
            seen.add(unit)
            unit = parent
        return 0

    def unit_name(self, unit):
        unit = self.pet_instances.get(unit, unit)
        if unit in self.units:
            kind, config, custom = self.units[unit]
            return custom or self.names[kind].get(str(config)) or self._fallback_name(unit)
        if unit in self.summoners:
            skill = self.summoners[unit][1]
            return self.names["skill"].get(str(skill), self._text("Summon"))
        return self._fallback_name(unit)

    def _fallback_name(self, unit):
        families = self.source_families.get(unit, ())
        if len(families) == 1:
            return next(iter(families))
        return self._text(KINDS.get(unit >> 56, "Unknown source"))

    def record(self, hits, timestamp):
        if hits:
            self.last_hit = max(self.last_hit or 0, timestamp)
        for source, target, skill, element, damage in hits:
            family_table = SKILL_FAMILY.get(source >> 56)
            if family_table and (family := self.names[family_table].get(str(skill))):
                self.source_families.setdefault(source, set()).add(family)
            counts = self.actions[source]
            counts[target, skill, element, "damage"] += damage
            counts[target, skill, element, "hits"] += 1

    def remove_batch_actions(self, target, actions):
        for source, skill, element in actions:
            counts = self.actions[source]
            del counts[target, skill, element, "damage"]
            del counts[target, skill, element, "hits"]

    def summaries(self, event):
        rows = {}
        kibo_effects = self.names.get("kibo_effect_skills", {})
        for actor in event["actors"]:
            source = int(actor["source_id"])
            owner = self.owner(source)
            key = owner != 0, owner or source
            name = self.unit_name(source)
            player = self.players.get(owner) or self._text("You" if owner == self.local_player else "Unnamed player")
            row = rows.setdefault(key, {"source_id": str(key[1]), "name": player if owner else name,
                                        "damage": 0, "hits": 0, "observed_dps": None, "sources": []})
            row["damage"] += actor["damage"]
            row["hits"] += actor["hits"]
            if actor["observed_dps"] is not None:
                row["observed_dps"] = (row["observed_dps"] or 0) + actor["observed_dps"]
            actions = {}
            counts = self.actions[source]
            canonical = self.pet_instances.get(source, source)
            unit = self.units.get(canonical, ())
            if summon := self.summoners.get(canonical):
                canonical = self.pet_instances.get(summon[0], summon[0])
                unit = self.units.get(canonical, ())
            is_kibo = unit[0] == "pet" if unit else canonical >> 56 == 2
            for (target, skill, element, stat), damage in counts.items():
                if stat == "damage":
                    resolved = kibo_effects.get(str(element), 0) if is_kibo and not skill else 0
                    key = (target, resolved, 0) if resolved else (target, skill, element)
                    action_id = resolved or skill or element
                    action = actions.setdefault(key, {
                        "name": self.names["skill"].get(str(action_id), self._text("Unknown action")),
                        "action_id": action_id,
                        "target": self.unit_name(target) if target else self._text("Unknown target"),
                        "target_id": str(target), "damage": 0, "hits": 0})
                    action["damage"] += damage
                    action["hits"] += counts[target, skill, element, "hits"]
            row["sources"].append({"source_id": str(source), "name": name, "damage": actor["damage"],
                                   "hits": actor["hits"], "actions": sorted(actions.values(), key=lambda a: -a["damage"])})
        ranked = sorted(rows.items(), key=lambda item: -item[1]["damage"])
        summary = {**event, "encounter_id": self.number, "end_reason": self.reason,
                   "map_id": self.map_key[0] if self.map_key else None,
                   "actors": [row for _, row in ranked]}
        player_summary = {**summary, "actors": [row for (owned, _), row in ranked if owned]}
        return summary, player_summary

    def next_encounter(self):
        self.actions.clear()
        self.last_hit = None
        self.reason = None
        self.number += 1
