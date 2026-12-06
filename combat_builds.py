"""Build data observed before and during a pull."""

from collections import deque

from .damage_encounters import packet_name


BUILD_ROUTES = {(2, number) for number in (5008, 6029, 6031, 6517, 10005, 10006)}
PARTY_ROUTES = {(2, number) for number in (9520, 9543, 9549, 9567, 11823, 11825, 11826)}
HERO_FIELDS = "hero_lv hero_rank hero_star hero_grade system_skill_levels rune_ids conf_id wguid oguid ornament_set_id pet_id trail".split()
FIGHT_FIELDS = "hero_conf_id lv rank star star_gifts skills winfo oinfo suitSkills attrs".split()
PET_FIELDS = "config_id lv rank grade talent_id talent_grade gene_infos inherent_skills attrs soul_link_level favor_lv".split()
GEAR_FIELDS = "guid id lv group grade quality infos affixes ele_group".split()
ESSENCE_FIELDS = "id lv advance rank".split()
HERO_ATTRIBUTE_MODULES = {"0", "1", "2", "3", "8", "9", "10", "11", "12"}
KIBO_ATTRIBUTE_MODULES = {"4", "5", "6"}


def select(data, keys):
    return {key: data[key] for key in keys if key in data}


def unit_id(value):
    return str(int(value or 0))


class CombatBuilds:
    def __init__(self):
        self.heroes = {}
        self.pets = {}
        self.gear = {}
        self.essence = {}
        self.formations = {}
        self.visible_slots = {}
        self.control = {}
        self.party = None
        self.party_builds = {}
        self.pending_player_data = deque(maxlen=16)

    def read(self, number, fields, encounter):
        if number == 5008 and (player := fields.get("basic_info", {}).get("id")):
            if encounter.local_player and encounter.local_player != player:
                self.__init__()
            encounter.local_player = player
        player = encounter.local_player
        if player:
            while self.pending_player_data:
                self._read_owned_build(self.pending_player_data.popleft(), player, encounter)

        if number == 5008:
            if not player:
                # The build can arrive just before the map packet identifies the local player.
                # Its formation may describe the map being left.
                self.pending_player_data.append(select(fields, ("basic_info", "heros_info", "soulessence_infos")))
                return
            self._read_owned_build(fields, player, encounter)
            for manager in fields.get("group_mgrs", ()):
                for group in manager.get("groups", ()):
                    if group.get("id") == manager.get("cur_group") and group.get("heros"):
                        self._formation(player, [item.get("hero_id") for item in group["heros"]],
                                        [item.get("pet_id") for item in group["heros"]], group.get("control"))
                        return
                    if group.get("control") and player in self.formations:
                        self.control[player] = unit_id(group["control"])
        elif number in (6029, 6031):
            if number == 6031:
                self.gear.clear()
            else:
                for guid in fields.get("guid", ()):
                    self.gear.pop(guid, None)
            for item in fields.get("ornaments", ()):
                if item.get("del") and item.get("guid"):
                    self.gear.pop(item["guid"], None)
                elif item.get("guid"):
                    self.gear.setdefault(item["guid"], {}).update(select(item, (*GEAR_FIELDS, "wear_hero")))
        elif number == 6517:
            bag = fields.get("pet_infos", {})
            for pet in bag.get("pets", ()):
                self._pet(pet)
            for guid in bag.get("guid", ()):
                self.pets.pop(unit_id(guid), None)
        elif number in (10005, 10006):
            for data in fields.get("heros", ()):
                unit = data.get("hero_guid")
                if unit:
                    unit = self._resolve_hero(unit, data.get("hero_conf_id"), encounter) if number == 10005 else unit_id(unit)
                    store = self.pets if number == 10006 and int(unit) >> 56 == 2 else self.heroes
                    values = select(data, FIGHT_FIELDS if number == 10005 else ("hero_conf_id",))
                    build = store.setdefault(unit, {})
                    build.update(values)
                    if number == 10006:
                        self._attribute_modules(build, data, store is self.pets)
                    if pet := data.get("pinfo"):
                        linked = next((kibo for pairs in self.formations.values() for hero, kibo in pairs
                                       if hero == unit and kibo != "0"), None)
                        self._pet(pet, linked)
        elif number in (9103, 9104):
            for player in fields.get("map_info", fields).get("players", ()):
                self._world_player(player)
        elif (2, number) in PARTY_ROUTES:
            self._read_party(number, fields, encounter)
        elif number in (10783, 11046, 11052, 11063, 11064):
            if number in (10783, 11046):
                views = fields.get("players", ())
            elif number == 11052:
                views = (fields.get("player_info", {}),)
            elif number == 11063:
                views = (fields.get("player", {}),)
            else:
                views = (item.get("player", {}) for item in fields.get("obj", ()))
            for view in views:
                world = view.get("player_info", {})
                player = view.get("player_id") or world.get("player_id")
                if not player:
                    continue
                self._world_player(world, player)
                hero = view.get("hero", {})
                pet = view.get("pet_base_info", {})
                hero_unit = view.get("hero_battle_data", {}).get("unit_id") or hero.get("guid")
                pet_unit = view.get("pet_battle_data", {}).get("unit_id") or pet.get("guid")
                self._hero(hero, player, encounter, hero_unit)
                self._pet(pet, pet_unit)
                if hero_unit:
                    self.visible_slots.setdefault(player, {})[unit_id(hero_unit)] = unit_id(pet_unit or hero.get("pet_id"))
                for attr in (view.get("hero_attr", {}), view.get("pet_attr", {}), view.get("pet_full_attr", {})):
                    if (uid := attr.get("hero_guid") or attr.get("guid")) and "modules" in attr:
                        companion = attr is not view.get("hero_attr")
                        store = self.pets if companion else self.heroes
                        self._attribute_modules(store.setdefault(unit_id(uid), {}), attr, companion)
            if number == 11052 and fields.get("enter_uuid"):
                player = encounter.owner(int(fields["enter_uuid"]))
                if player:
                    self.control[player] = unit_id(fields["enter_uuid"])

    @staticmethod
    def _attribute_modules(build, data, companion):
        if "modules" not in data:
            return
        incoming = {str(module["module_type"]): module.get("sub_modules", ())
                    for module in data["modules"] if "module_type" in module}
        required = KIBO_ATTRIBUTE_MODULES if companion else HERO_ATTRIBUTE_MODULES
        if required <= incoming.keys():
            build["attribute_modules"] = incoming
            build["attribute_modules_complete"] = True
            build.pop("attrs", None)
        else:
            build.setdefault("attribute_modules", {}).update(incoming)
            build.setdefault("attribute_modules_complete", False)

    def invalidate_attribute_totals(self):
        for store in (self.heroes, self.pets):
            for build in store.values():
                if "attribute_modules" in build:
                    build["attribute_modules_complete"] = False
                build.pop("attrs", None)

    def _read_owned_build(self, fields, player, encounter):
        encounter._player({"player_id": player, "name": fields.get("basic_info", {}).get("name")})
        for hero in fields.get("heros_info", {}).get("heros", ()):
            if self._hero(hero, player, encounter) and hero.get("pet_id"):
                encounter.owners[int(hero["pet_id"])] = player
        if "soulessence_infos" in fields:
            self.essence = {item["guid"]: select(item, ESSENCE_FIELDS)
                            for item in fields["soulessence_infos"].get("soulessences", ()) if item.get("guid")}

    def _hero(self, hero, player, encounter, uid=None):
        unit = int(uid or hero.get("guid") or 0)
        if unit:
            encounter.owners[unit] = player
            if hero.get("conf_id"):
                encounter._unit(unit, "hero", hero["conf_id"])
            self.heroes.setdefault(str(unit), {}).update(select(hero, HERO_FIELDS))
        return unit

    def _pet(self, pet, uid=None):
        uid = uid or pet.get("guid")
        if uid:
            self.pets.setdefault(unit_id(uid), {}).update(select(pet, PET_FIELDS))
            if name := packet_name(pet.get("pet_name")):
                self.pets[unit_id(uid)]["name"] = name

    def _world_player(self, info, player=None):
        player = player or info.get("player_id")
        group = info.get("group", {})
        if player and group.get("heros"):
            self._formation(player, group["heros"], group.get("pets", ()), group.get("control"))

    def _formation(self, player, heroes, pets, control):
        self.formations[player] = [(unit_id(hero), unit_id(pets[i]) if i < len(pets) else "0")
                                   for i, hero in enumerate(heroes) if int(hero or 0)]
        if control:
            self.control[player] = unit_id(control)

    def _read_party(self, number, fields, encounter):
        if number in (9543, 9549, 11826):
            removed = fields.get("player_id")
            if number == 9549 or removed == encounter.local_player:
                self.party = {encounter.local_player} if encounter.local_player else None
                self.party_builds.clear()
            elif self.party is not None:
                self.party.discard(removed)
                self.party_builds.pop(removed, None)
            return
        if number == 9520:
            members = fields.get("team", {}).get("members", ())
        elif number == 9567:
            members = fields.get("player_list", ())
        elif number == 11823:
            members = fields.get("team", {}).get("member_list", ())
        else:
            if self.party is None:
                return
            members = (fields.get("member", {}),)
        roster = set()
        for member in members:
            player = member.get("pid") or member.get("player_id")
            if not player:
                continue
            roster.add(player)
            data = member.get("data", member)
            if data.get("name"):
                encounter.players[player] = data["name"]
            lineup = []
            for role in data.get("group", {}).get("hero_list", data.get("heros", ())):
                pet = role.get("pet", {})
                hero_id = role.get("hero_id")
                if not hero_id:
                    continue
                pet_id = pet.get("pet_id") or role.get("pet_id")
                lineup.append({"character_id": "0", "kibo_id": "0",
                               "character_name": encounter.names["hero"].get(str(hero_id), encounter._text("Character")),
                               "kibo_name": encounter.names["pet"].get(str(pet_id), encounter._text("Kibo")),
                               "character": select(role, ("hero_id", "hero_level")),
                               "kibo": select(pet, ("pet_id", "level", "special", "color", "colorful")) or
                                       select(role, ("pet_id", "pet_special_type", "color", "colorful"))})
            if lineup:
                self.party_builds[player] = lineup
                if number == 9567 and player == encounter.local_player and player not in self.formations:
                    self._resolve_local_formation(player, lineup, data.get("group", {}).get("control_hero"), encounter)
        if roster and (not encounter.local_player or encounter.local_player in roster or number == 11825):
            self.party = (self.party | roster) if number == 11825 else roster

    def _resolve_local_formation(self, player, lineup, control, encounter):
        configs = {}
        for unit, build in self.heroes.items():
            if encounter.owner(int(unit)) == player and build.get("conf_id"):
                configs.setdefault(build["conf_id"], []).append(unit)
        heroes, pets = [], []
        for slot in lineup:
            matches = configs.get(slot["character"].get("hero_id"), ())
            if len(matches) != 1:
                return
            hero = matches[0]
            heroes.append(hero)
            pets.append(self.heroes[hero].get("pet_id"))
        current = configs.get(control, ())
        self._formation(player, heroes, pets, current[0] if len(current) == 1 and current[0] in heroes else None)
        for uid, slot in zip(pets, lineup):
            if uid and (pet := slot["kibo"]):
                self._pet({field: pet[key] for key, field in (("pet_id", "config_id"), ("level", "lv"))
                           if key in pet}, uid)

    @staticmethod
    def _resolve_hero(unit, config, encounter):
        number = int(unit)
        if number in encounter.units or not config or number > 0xffffffff:
            return str(number)
        matches = [candidate for candidate, info in encounter.units.items()
                   if info[:2] == ("hero", config) and candidate & 0xffffffff == number]
        return str(matches[0] if len(matches) == 1 else number)

    def snapshot(self, encounter, participants):
        builds = {}
        known = set(self.formations) | set(self.visible_slots) | set(self.party_builds)
        visible = self.party if self.party is not None else participants
        for player in known.intersection(visible | {encounter.local_player}):
            pairs = []
            slots = self.formations.get(player) or list(self.visible_slots.get(player, {}).items())
            for hero, pet in slots:
                character = dict(self.heroes.get(hero, {}))
                if player == encounter.local_player and hero != "0":
                    positions = {guid: slot for slot, guid in enumerate(character.get("oguid", ()), 1) if guid}
                    gear = []
                    for guid, item in self.gear.items():
                        worn = item.get("wear_hero")
                        if unit_id(worn) == hero or worn is None and guid in positions:
                            gear.append({**select(item, GEAR_FIELDS), "slot": positions.get(guid)})
                    if gear:
                        character["equipment"] = sorted(gear, key=lambda item: (item["slot"] or 0, item["guid"]))
                    if essence := self.essence.get(character.get("wguid")):
                        character["soul_essence"] = essence
                pet_data = self.pets.get(pet, {})
                pet_name = pet_data.get("name") or encounter.unit_name(int(pet))
                pairs.append({"character_id": hero, "character_name": encounter.unit_name(int(hero)),
                              "character": character, "kibo_id": pet,
                              "kibo_name": pet_name, "kibo": pet_data})
            builds[str(player)] = {"name": encounter.players.get(player) or encounter._text(
                "You" if player == encounter.local_player else "Unnamed player"),
                "active_character": self.control.get(player), "slots": pairs or self.party_builds.get(player, []),
                "formation_observed": player in self.formations or bool(self.party_builds.get(player)),
                "party_confirmed": player == encounter.local_player or self.party is not None}
        return builds
