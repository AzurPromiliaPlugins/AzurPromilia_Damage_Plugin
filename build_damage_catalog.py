"""Build the embedded DPS catalogs from the pinned client tables."""

import argparse
import json
import re
import struct
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.request import Request, urlopen


REVISION = "33c71b4ba89bba5be3de0723489f2b0fc0ae3e29"
BASE = f"https://raw.githubusercontent.com/X-Zero-L/AzurPromiliaData/{REVISION}/"
TABLES = ("hero", "pet", "enemy", "skill")
REGIONS = {"zh-CN": "CN", "ja-JP": "JP"}
KIBO_ACTION_SLOTS = ("signatureSkillList", "breakSkillList", "skillList", "kiboSkillList", "mountSkill")
BUILD_ATTRIBUTES = {
    1: "Attack", 3: "Defense", 5: "HP", 6: "Max energy", 7: "Crit rate", 8: "Crit damage",
    21: "Damage bonus", 22: "Damage reduction", 23: "Healing bonus", 24: "Healing received bonus",
    29: "Defense penetration", 51: "Neutral damage bonus", 52: "Fire damage bonus",
    53: "Wind damage bonus", 54: "Earth damage bonus", 55: "Wood damage bonus", 56: "Ice damage bonus",
    57: "Water damage bonus", 58: "Lightning damage bonus", 59: "Light damage bonus", 60: "Dark damage bonus",
    105: "Energy recovery bonus", 107: "Flat physical defense penetration", 110: "Energy per second",
    115: "Cooldown reduction", 118: "Star Chime cooldown reduction", 222: "Stagger damage bonus",
    228: "Energy recovery from attacks",
    229: "EX intensity", 230: "Break value", 231: "EX crit rate", 1001: "Attack",
    1003: "Defense", 1005: "HP", 1229: "EX intensity", 2001: "Attack", 2003: "Defense", 2005: "HP",
    2229: "EX intensity",
}
# The installed client's DataPropertyUtility applies fixed-point scaling to these flat values.
FIXED_POINT_ATTRIBUTES = {1, 3, 5, 201, 229, 230}
BUILD_TABLES = ("battle_info", "soulessence", "talent_rune", "common_item", "buff_info", "pet_dna")
EQUIPMENT_TABLES = ("accessory", "accessory_quality", "accessory_set", "battle_info")


def read_table(table, locale):
    with urlopen(f"{BASE}{REGIONS[locale]}/tables/{table}.json", timeout=30) as response:
        return json.load(response)


def slot_skills(row, fields):
    return {skill for field in fields for entry in row.get(field, "").split("|")
            if (skill := entry.partition("#")[2].partition("#")[0]) not in ("", "0")}


def kibo_action_catalog(pets):
    active = {int(skill) for pet in pets for skill in slot_skills(pet, KIBO_ACTION_SLOTS)}
    blink = {int(skill) for pet in pets for skill in slot_skills(pet, ("blinkSkillList",))}
    effects = defaultdict(set)
    for row in read_table("skillsub_ele_value", "zh-CN")["rows"]:
        if row["elementId"] and row["skillId"]:
            effects[row["elementId"]].add(row["skillId"])
    return {"kibo_preparation_skills": sorted(blink - active),
            "kibo_effect_skills": {effect: next(iter(skills)) for effect, skills in effects.items()
                                   if len(skills) == 1 and skills <= active}}


def names(table, locale):
    data = read_table(table, locale)
    texts = data["texts"][locale]
    rows = {row["id"]: row for row in data["rows"]}
    result = {}
    for number, row in rows.items():
        seen = {number}
        name = texts.get(str(row.get("name")), "").strip()
        while not name and table == "skill" and (parent := row.get("parentSkill")) in rows and parent not in seen:
            seen.add(parent)
            row = rows[parent]
            name = texts.get(str(row.get("name")), "").strip()
        if name:
            result[str(number)] = name
    if table == "skill":
        return {table: result}
    families = defaultdict(set)
    for row in rows.values():
        match = re.search(r"/Enemy/(\d+)\.asset", row.get("skillBytesPath", "")) if table == "enemy" else None
        label = result.get(match[1] if match else str(row["id"])) or result.get(str(row["id"]))
        if label:
            skills = slot_skills(row, KIBO_ACTION_SLOTS if table == "pet" else ("skillList",))
            if table == "hero":
                skills.update(row.get("backupSkillList", "").split("|"))
                skills.add(str(row.get("attackSkill", 0)))
            for skill in skills - {"", "0"}:
                families[skill].add(label)
    catalog = {table: result, table + "_skill": {skill: next(iter(labels))
               for skill, labels in families.items() if len(labels) == 1}}
    if table == "pet" and locale == "zh-CN":
        catalog.update(kibo_action_catalog(rows.values()))
    return catalog


def build(locale, filename):
    with ThreadPoolExecutor() as pool:
        tables = pool.map(names, TABLES, (locale,) * len(TABLES))
        catalog = {key: value for table in tables for key, value in table.items()}
    catalog["revision"] = REVISION
    Path(__file__).with_name(filename).write_text(
        json.dumps(catalog, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")


def build_labels():
    labels = {"revision": REVISION, "attributes": {}, "attribute_groups": {}}
    for locale in REGIONS:
        with ThreadPoolExecutor() as pool:
            tables = dict(zip(BUILD_TABLES, pool.map(read_table, BUILD_TABLES, (locale,) * len(BUILD_TABLES))))

        def table_names(table, field="name"):
            data = tables[table]
            texts = data["texts"][locale]
            return {str(row["id"]): name for row in data["rows"] if (name := texts.get(str(row.get(field))))}

        data = tables["battle_info"]
        for row in data["rows"]:
            number = row["attrVal"]
            if number not in BUILD_ATTRIBUTES:
                continue
            attr = labels["attributes"].setdefault(str(number), {
                "en": BUILD_ATTRIBUTES[number], "percent": bool(row["isRatio"]),
                "divisor": 10000 if row["isRatio"] or number in FIXED_POINT_ATTRIBUTES else 1,
            })
            attr[locale] = data["texts"][locale][str(row["name"])]
            if locale == "zh-CN" and row["attrGroup"]:
                root, kind = row["attrGroup"].split("|")
                labels["attribute_groups"].setdefault(root, {})[kind] = number
        items = table_names("common_item")
        labels[locale] = {
            "essence": table_names("soulessence"),
            "genes": table_names("pet_dna"),
            "buffs": {key: label for key, label in table_names("buff_info").items() if label.strip() not in ("", "-")},
            "buff_descriptions": {
                key: caption for key, text in table_names("buff_info", "desc").items()
                if (caption := " ".join(re.sub(r"<[^>]*>", "", text).split())) not in ("", "-")
            },
            "gifts": {str(row["id"]): items[str(row["runeItem"])] for row in tables["talent_rune"]["rows"]
                      if str(row["runeItem"]) in items},
        }
        if locale == "zh-CN":
            labels["gene_rarity"] = {row["id"]: row["rarity"] for row in tables["pet_dna"]["rows"]}
    progression_tables = ("soulessence_grade", "soulessence_rank", "soulessence_value", "soulessence", "hero", "pet", "skill",
                          "skillsub_logic")
    with ThreadPoolExecutor() as pool:
        progression = dict(zip(progression_tables, pool.map(read_table, progression_tables, ("zh-CN",) * len(progression_tables))))
    labels["hero_rarity"] = {row["id"]: row["rarity"] + 1 for row in progression["hero"]["rows"]}
    labels["essence_rarity"] = {row["id"]: row["rarity"] + 1 for row in progression["soulessence"]["rows"]}
    labels["hero_elements"] = {
        row["id"]: [row["element"]] + ([row["subElement"]] if row["subElement"] not in (0, row["element"]) else [])
        for row in progression["hero"]["rows"]
    }
    labels["kibo_elements"] = {row["id"]: list(dict.fromkeys(map(int, filter(None, row["element"].split("|")))))
                              for row in progression["pet"]["rows"]}
    essence_skills = defaultdict(set)
    essence_grades = defaultdict(lambda: defaultdict(set))
    for row in progression["soulessence_grade"]["rows"]:
        item = str(row["soulessenceId"])
        if row["skillId"] and item in labels["zh-CN"]["essence"]:
            essence_skills[row["skillId"]].add(item)
            essence_grades[item][f'{row["skillId"]}:{row["skillLv"]}'].add(row["grade"])
    labels["essence_skills"] = {skill: next(iter(items)) for skill, items in essence_skills.items() if len(items) == 1}
    labels["essence_grades"] = {
        item: {skill: next(iter(grades)) for skill, grades in skills.items() if len(grades) == 1}
        for item, skills in essence_grades.items()
    }
    rank_bonuses = {row["relatedId"] for row in progression["soulessence_rank"]["rows"]
                    if row["rankUpAttribute"] or row["rankUpAttributeAll"]}
    level_stats = defaultdict(lambda: defaultdict(set))
    for row in progression["soulessence_value"]["rows"]:
        group, level = divmod(row["id"], 1000)
        signature = "|".join(sorted(part for part in row["baseAttribute"].split("|") if part))
        if level and signature:
            level_stats[group][signature].add(level)
    labels["essence_level_groups"] = {
        row["id"]: row["attribute"] for row in progression["soulessence"]["rows"]
        if row["id"] not in rank_bonuses and row["attribute"] in level_stats
    }
    labels["essence_levels"] = {
        group: {signature: next(iter(levels)) for signature, levels in level_stats[group].items() if len(levels) == 1}
        for group in sorted(set(labels["essence_level_groups"].values()))
    }
    # Logic type 6 is Passive. The skill table also marks passive display and talent/system skills.
    passive = {row["skillId"] for row in progression["skillsub_logic"]["rows"] if row["skillLogicType"] == 6}
    passive.update(row["id"] for row in progression["skill"]["rows"]
                   if row["skillDisplayType"] == 3 or row["skillType"] == 2)
    labels["timeline_passive_skills"] = sorted(passive)
    Path(__file__).with_name("build-labels.json").write_text(
        json.dumps(labels, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")


def build_equipment():
    requests = [(table, locale) for locale in REGIONS for table in EQUIPMENT_TABLES]
    requests.extend((table, "zh-CN") for table in ("accessory_level", "accessory_main", "hero", "game", "skillsub_attrup"))
    with ThreadPoolExecutor() as pool:
        tables = dict(zip(requests, pool.map(lambda request: read_table(*request), requests)))
    mainland = {table: data["rows"] for (table, locale), data in tables.items() if locale == "zh-CN"}

    def localized_names(table, key):
        names_by_id = defaultdict(dict)
        for locale in REGIONS:
            data = tables[table, locale]
            texts = data["texts"][locale]
            for row in data["rows"]:
                label = texts.get(str(row["name"]), "")
                if label and label != "-":
                    names_by_id[row[key]][locale] = label
        return names_by_id

    caps = defaultdict(int)
    for row in mainland["accessory_level"]:
        caps[row["accessoryId"]] = max(caps[row["accessoryId"]], row["level"])
    names = localized_names("accessory", "id")
    items = {
        row["id"]: {"name": names[row["id"]], "slot": row["type"], "stars": row["rarity"] + 1,
                    "max_level": caps[row["id"]], "set_id": row["setId"], "main_group": row["mainAttr"],
                    "element_group": row["elementAttr"], "profession": row["position"]}
        for row in mainland["accessory"]
    }
    used_groups = {item[key] for item in items.values() for key in ("main_group", "element_group")} - {0}
    stats = defaultdict(lambda: defaultdict(dict))
    for row in mainland["accessory_main"]:
        if row["groupId"] in used_groups and row["battleInfo"]:
            stat = int(row["battleInfo"].partition("|")[0])
            stats[row["groupId"]][row["level"]][stat] = row["value"]
    labels = localized_names("battle_info", "attrVal")
    used_stats = {stat for levels in stats.values() for attributes in levels.values() for stat in attributes}
    attributes = {row["attrVal"]: {"name": labels[row["attrVal"]], "percent": bool(row["isRatio"])}
                  for row in mainland["battle_info"] if row["attrVal"] in used_stats}
    set_skills = {}
    for row in mainland["accessory_set"]:
        for bonus in filter(None, row["skill"].split("|")):
            pieces, skill = bonus.split("#")
            set_skills[int(skill)] = {"set_id": row["id"], "pieces": int(pieces)}
    set_attributes = {row["id"]: dict(tuple(map(int, pair.split("#"))) for pair in row["attributeList"].split("|") if pair)
                      for row in mainland["skillsub_attrup"] if row["id"] in set_skills}
    database = {"revision": REVISION, "items": items, "sets": localized_names("accessory_set", "id"),
                "set_skills": set_skills, "set_attributes": set_attributes,
                "stats": stats, "attributes": attributes, "quality_names": localized_names("accessory_quality", "id"),
                "quality_bonus": {row["id"]: row["value"] for row in mainland["accessory_quality"]},
                "hero_professions": {row["id"]: row["position"] for row in mainland["hero"]},
                "profession_bonus": next(int(row["value"]) for row in mainland["game"]
                                         if row["title"] == "ACCESSORY_POSITION_MATCH")}
    Path(__file__).with_name("equipment-catalog.json").write_text(
        json.dumps(database, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")


def install_element_icons(destinations):
    source = "https://ap-cbt3.csxylic.com/icons/pet"
    elements = read_table("element_type", "zh-CN")["rows"]
    urls = {
        f"kibo-element-{row['id']}.png": f"{source}/{Path(row['petElem']).name}"
        for row in elements
    }

    def read_icon(url):
        with urlopen(Request(url, headers={"User-Agent": "Mozilla/5.0"}), timeout=20) as response:
            image = response.read(1024 * 1024 + 1)
        if len(image) < 24 or len(image) > 1024 * 1024 or not image.startswith(b"\x89PNG\r\n\x1a\n"):
            raise ValueError(f"Invalid element PNG from {url}")
        if not all(1 <= size <= 1024 for size in struct.unpack_from(">II", image, 16)):
            raise ValueError(f"Invalid element PNG dimensions from {url}")
        return image

    with ThreadPoolExecutor(max_workers=6) as pool:
        icons = dict(zip(urls, pool.map(read_icon, urls.values())))
    for destination in destinations:
        destination.mkdir(parents=True, exist_ok=True)
        for name, image in icons.items():
            (destination / name).write_bytes(image)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--build-labels", action="store_true", help="Refresh the Build page catalog")
    cli.add_argument("--build-equipment", action="store_true", help="Refresh the equipment catalog")
    cli.add_argument("--install-element-icons", type=Path, action="append", metavar="ICON_DIR",
                     help="Install the original element sprites in a local plugin icons directory, repeatable")
    args = cli.parse_args()
    if args.build_labels:
        build_labels()
    if args.build_equipment:
        build_equipment()
    if args.install_element_icons:
        install_element_icons(args.install_element_icons)
    if not (args.build_labels or args.build_equipment or args.install_element_icons):
        build("zh-CN", "damage-names.json")
        build("ja-JP", "damage-names.ja.json")
