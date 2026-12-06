"""Exercise the independent plugin model with decoded capture packets."""

import os
import sys
import unittest
from base64 import b64encode
from contextlib import contextmanager
from pathlib import Path
from unittest.mock import patch

REPO = Path(__file__).resolve().parents[1]
PARSER_SOURCE = Path(os.environ.get("AZUR_PARSER_SOURCE") or
                     REPO.parent / "AzurPromilia_PacketParser").resolve()
if not (PARSER_SOURCE / "analyze_capture.py").is_file():
    raise RuntimeError("Set AZUR_PARSER_SOURCE to the parser source directory containing analyze_capture.py.")
sys.path.insert(0, str(PARSER_SOURCE))
from analyze_capture import packet_events
from hook_source import HEARTBEAT, INPUT_LOSS, RECORD, Frame
from managed_plugin import EmbeddedModules
from packet_parser import PacketParser

DAMAGE_250 = bytes.fromhex("080A101418FA01")
DAMAGE_150 = bytes.fromhex("081E1014189601")
DAMAGE_ID = 11115
SECOND = 1_000_000_000
NAMES = (REPO / "damage-names.json").read_bytes()


@contextmanager
def plugin_model():
    sources = {name: (REPO / name).read_bytes() for name in (
        "dps_plugin.py", "damage_packets.py", "damage_encounters.py", "combat_builds.py", "combat_history.py")}
    sources["local_text.py"] = (REPO / "Localization/local_text.py").read_bytes()
    modules = EmbeddedModules(sources)
    try:
        yield modules.load("dps_plugin")
    finally:
        modules.close()


def record(sequence, message_id, body, timestamp=0, direction=2, kind=RECORD, dropped=0):
    return Frame(kind, sequence, dropped, direction, message_id, timestamp, body)


@contextmanager
def meter(*, live, emit, view=None):
    with plugin_model() as plugin:
        yield plugin(live, {"damage-names.json": NAMES}, emit, view or (lambda *args, **kwargs: None))


class DpsTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.parser = PacketParser()

    def test_live_inventory_notice_does_not_require_a_fight(self):
        shown = []
        with meter(live=True, emit=lambda event: None, view=lambda row, **_: shown.append(row)) as plugin:
            for number in (6029, 6031):
                plugin.dispatch({"kind": "packet", "direction": 2, "message_id": number,
                                 "type": self.parser.message_class(2, number).DESCRIPTOR.full_name,
                                 "fields": {"ornaments": [{"guid": 61, "id": 1010211}]}})
        self.assertEqual(shown, [{"kind": "equipment_inventory_received"}])

    def test_publisher_and_client_names_use_the_selected_locale(self):
        folder = REPO
        resources = {name: (folder / name).read_bytes() for name in (
            "damage-names.json", "damage-names.ja.json", "interface.tsv", "publisher-names.tsv")}
        unit = (1 << 56) | 42
        for locale, name in (("ja-JP", "アニス"), ("en", "Anais"), ("ko-KR", "애니스"), ("zh-HK", "艾妮絲")):
            with self.subTest(locale=locale), patch.dict("os.environ", {"AZUR_PROMILIA_LANGUAGE": locale}):
                with plugin_model() as plugin:
                    encounter = plugin(False, resources, None, None).encounter
                encounter._unit(unit, "hero", 112002)
                self.assertEqual(encounter.unit_name(unit), name)
                encounter._unit(unit, "hero", 112002, "Custom name")
                self.assertEqual(encounter.unit_name(unit), "Custom name")

    def test_kibo_damage_effects_use_the_named_skill_without_changing_damage(self):
        player, target = 42, (3 << 56) | 99
        kibo, hero = (2 << 56) | player, (1 << 56) | player
        with meter(live=False, emit=None) as plugin:
            encounter = plugin.encounter
            encounter.local_player = player
            encounter._unit(kibo, "pet", 500070)
            encounter._unit(hero, "hero", 101010)
            encounter.record([(kibo, target, 0, 500070001, 700), (kibo, target, 0, 500070002, 300),
                              (kibo, target, 50007001, 0, 200), (hero, target, 0, 500070001, 100)], SECOND)
            _, summary = encounter.summaries({"actors": [
                {"source_id": str(kibo), "damage": 1200, "hits": 3, "observed_dps": 1200},
                {"source_id": str(hero), "damage": 100, "hits": 1, "observed_dps": 100}]})
        actor = summary["actors"][0]
        self.assertEqual(actor["damage"], 1300)
        self.assertEqual([(a["action_id"], a["name"], a["hits"], a["damage"]) for a in actor["sources"][0]["actions"]],
                         [(50007001, "雷暴旋风", 3, 1200)])
        self.assertEqual(actor["sources"][1]["actions"][0]["action_id"], 500070001)

    def test_replay_summarizes_damage_and_capture_gaps(self):
        frames = [
            record(1, DAMAGE_ID, DAMAGE_250, SECOND),
            record(2, DAMAGE_ID, DAMAGE_150, 2 * SECOND),
            record(3, 11117, b"", 2 * SECOND),
            record(4, DAMAGE_ID, DAMAGE_150, 3 * SECOND, direction=1),
            record(5, DAMAGE_ID, DAMAGE_250, 3 * SECOND),
            record(7, 0, b"", direction=0, kind=HEARTBEAT, dropped=1),
        ]
        emitted = []
        with meter(live=False, emit=emitted.append) as plugin:
            self.assertLessEqual({(1, 10705), (2, 10706), (2, 11115), (1, 11232), (2, 9103)}, plugin.packet_routes)
            for event in packet_events(frames, self.parser, {DAMAGE_ID}):
                plugin.dispatch(event)
            plugin.finish()
        summary = [event for event in emitted if event.get("kind") == "damage_summary"]
        self.assertEqual(len(summary), 1)
        self.assertTrue(summary[0]["actors"])
        self.assertIn("observed_dps", summary[0]["actors"][0])
        self.assertTrue(summary[0]["incomplete"])


    def test_live_battle_damage_uses_batch_indices_and_counts_echo_once(self):
        actor_id = 72057612558184984
        target_id = 72057629738054168
        outgoing = self.parser.message_class(1, 10705)()
        outgoing.uint64_dic.extend((actor_id, target_id))
        hurt = outgoing.battle_info.add().hurt_info
        hurt.from_id = 1
        hurt.tar_id = 2
        hurt.hp_change = -250
        hurt.real_damage = -350
        hurt.dmg_inc_id = 19
        incoming = self.parser.message_class(2, 10706)()
        incoming.uint64_dic.extend((target_id, actor_id))
        for source, target, change, damage_id in ((2, 1, -250, 19), (2, 1, -150, 20), (2, 1, 40, 21),
                                                  (2, 2, -20, 0), (3, 1, -99, 22)):
            hurt = incoming.battle_info.add().hurt_info
            hurt.from_id = source
            hurt.tar_id = target
            hurt.hp_change = change
            hurt.dmg_inc_id = damage_id
        incoming.battle_info.add().attr_change.uuid = 2
        legacy_heal = DAMAGE_150 + bytes.fromhex("3001")
        events = iter(packet_events([
            record(1, 10705, outgoing.SerializeToString(), SECOND, direction=1),
            record(2, 10706, incoming.SerializeToString(), 2 * SECOND),
            record(3, DAMAGE_ID, legacy_heal, 3 * SECOND),
        ], self.parser))
        emitted = []
        with meter(live=True, emit=emitted.append) as plugin:
            plugin.dispatch(next(events))
            self.assertEqual([{key: actor[key] for key in ("source_id", "damage", "hits", "observed_dps")}
                               for actor in emitted[-1]["actors"]], [
                {"source_id": str(actor_id), "damage": 250, "hits": 1, "observed_dps": None},
            ])
            for event in events:
                plugin.dispatch(event)
        self.assertEqual(len(emitted), 2)
        self.assertEqual([{key: actor[key] for key in ("source_id", "damage", "hits", "observed_dps")}
                               for actor in emitted[-1]["actors"]], [
            {"source_id": str(actor_id), "damage": 400, "hits": 2, "observed_dps": 400.0},
        ])
        self.assertEqual(emitted[-1]["malformed_damage_records"], 1)


    def test_dps_groups_formation_and_closes_on_combat_exit_and_map_change(self):
        heroes = [72057612558184984, 72057595378315800, 72057616853152280]
        pets = [144159569313313304, 144160308047688216, 144159676687495704]
        enemy = 216172782114983810
        player_id = 123
        roster = {"player_id": player_id, "name": b64encode("Test Player".encode()).decode(),
                  "group": {"heros": list(map(str, heroes)), "pets": list(map(str, pets)),
                            "hero_mid": ["101010", "199001", "199008"], "pet_cfgid": [500185, 500371, 500370]}}
        emitted = []
        displayed = []

        def send(plugin, direction, number, second, fields, type_name=None):
            kind = self.parser.message_class(direction, number)
            plugin.dispatch({"kind": "packet", "direction": direction, "message_id": number,
                             "timestamp_ns": str(second * SECOND), "fields": fields,
                             "type": type_name or kind.DESCRIPTOR.full_name})

        def hit(plugin, source, second, count, target=enemy):
            send(plugin, 1, 10705, second, {"uint64_dic": list(map(str, (source, target, 10101021))),
                 "battle_info": [{"hurt_info": {"from_id": "1", "tar_id": "2", "skill_id": 3,
                                                "hp_change": -100, "dmg_inc_id": count}}]})

        with meter(live=False, emit=emitted.append,
                   view=lambda summary, **kwargs: displayed.append(summary)) as plugin:
            send(plugin, 2, 9103, 1, {"cmd": 256, "map_id": 100, "creator_id": player_id,
                                    "player_id": player_id, "map_info": {"players": [roster]}})
            send(plugin, 2, 11135, 2, {"infos": [{"unit_id": str(enemy), "mon_base_data": {"enemy_pack": 400062}}]})
            edge = {"id": str(enemy), "player_obj_ids": [player_id]}
            send(plugin, 2, 10805, 2, {"inc": True, "info": edge})
            for index, source in enumerate(heroes + pets):
                hit(plugin, source, 3 + index, index + 1)
            hit(plugin, enemy, 9, 8, target=heroes[0])
            send(plugin, 2, 10805, 10, {"inc": False, "info": edge})
            hit(plugin, pets[0], 11, 9)
            send(plugin, 2, 9103, 12, {"cmd": 257, "map_id": 632, "creator_id": 456})
            hit(plugin, heroes[0], 13, 10)
            plugin.finish()

        self.assertEqual([record["end_reason"] for record in emitted],
                         ["Out of combat", "Map change", "Input ended"])
        self.assertEqual([record["map_id"] for record in emitted], [100, 100, 632])
        self.assertEqual([len(record["actors"]) for record in emitted], [2, 1, 1])
        self.assertEqual([len(record["actors"]) for record in displayed], [1, 1, 1])
        first = displayed[0]["actors"][0]
        self.assertEqual((first["name"], first["damage"], first["hits"]), ("Test Player", 600, 6))
        self.assertEqual(len(first["sources"]), 6)
        self.assertTrue(all(source["name"] not in ("Character", "Kibo") for source in first["sources"]))
        self.assertTrue(all(source["actions"][0]["name"] != "Unknown action" for source in first["sources"]))
        self.assertEqual(first["sources"][0]["actions"][0]["target"], emitted[0]["actors"][1]["name"])


    def test_publisher_loss_marks_plugin_output_incomplete(self):
        frames = [
            record(1, DAMAGE_ID, DAMAGE_250, SECOND),
            Frame(INPUT_LOSS, 1, 0, 0, 0, 0, b""),
        ]
        emitted = []
        with meter(live=False, emit=emitted.append) as plugin:
            for event in packet_events(frames, self.parser):
                plugin.dispatch(event)
            plugin.finish()
        summary = [event for event in emitted if event.get("kind") == "damage_summary"]
        self.assertEqual(len(summary), 1)
        self.assertTrue(summary[0]["incomplete"])



if __name__ == "__main__":
    unittest.main()
