import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from test_dps_plugin import meter, SECOND
from packet_parser import PacketParser


class CombatHistoryTests(unittest.TestCase):
    @staticmethod
    def hit(plugin, sequence, damage):
        plugin.dispatch({"kind": "packet", "direction": 2, "message_id": 11115, "sequence": sequence,
                         "timestamp_ns": str(sequence * SECOND), "type": "Protocal.Cs.SCDamageInfo",
                         "fields": {"from_id": "10", "tar_id": "20", "val": damage}})

    def test_archive_write_failure_preserves_journal_and_saves_next_encounter(self):
        with tempfile.TemporaryDirectory() as folder, patch.dict(os.environ, {"AZUR_DAMAGE_HISTORY": folder}):
            with meter(live=True, emit=lambda row: None) as plugin:
                self.hit(plugin, 1, 10)
                journal = plugin.history.active
                with patch.object(journal, "finish", side_effect=PermissionError("archive held open")):
                    self.hit(plugin, 20, 20)
                self.assertIn("archive held open", plugin.history.error)
                plugin.finish()

            rows = [json.loads(line) for line in journal.partial.read_text(encoding="utf-8").splitlines()]
            self.assertTrue(any(row["kind"] == "hit" for row in rows))
            self.assertEqual(rows[-1]["kind"], "summary")
            with ZipFile(next(Path(folder).glob("*.azurfight"))) as report:
                events = [json.loads(line) for line in report.read("events.jsonl").splitlines()]
            self.assertEqual([row["sequence"] for row in events if row["kind"] == "hit"], [20])
            self.assertIsNone(plugin.history.error)

    def test_append_failure_keeps_saved_rows_and_resumes_after_boundary(self):
        with tempfile.TemporaryDirectory() as folder, patch.dict(os.environ, {"AZUR_DAMAGE_HISTORY": folder}):
            with meter(live=True, emit=lambda row: None) as plugin:
                self.hit(plugin, 1, 10)
                journal = plugin.history.active
                with patch.object(journal, "append", side_effect=OSError("disk unavailable")):
                    self.hit(plugin, 2, 20)
                self.hit(plugin, 3, 30)
                self.hit(plugin, 20, 40)
                plugin.finish()

            rows = [json.loads(line) for line in journal.partial.read_text(encoding="utf-8").splitlines()]
            self.assertEqual([row["sequence"] for row in rows if row["kind"] == "hit"], [1])
            self.assertFalse(any(row["kind"] == "summary" for row in rows))
            with ZipFile(next(Path(folder).glob("*.azurfight"))) as report:
                events = [json.loads(line) for line in report.read("events.jsonl").splitlines()]
            self.assertEqual([row["sequence"] for row in events if row["kind"] == "hit"], [20])

    def test_partial_attribute_packets_do_not_restore_totals_after_a_gap(self):
        player = 42
        hero = str((1 << 56) + player)
        parser = PacketParser()
        with meter(live=False, emit=lambda row: None) as plugin:
            def send(modules):
                plugin.dispatch({"kind": "packet", "direction": 2, "message_id": 10006,
                                 "timestamp_ns": str(SECOND),
                                 "type": parser.message_class(2, 10006).DESCRIPTOR.full_name,
                                 "fields": {"pid": player, "heros": [{"hero_guid": hero, "type": 1,
                                     "modules": [{"module_type": index} for index in modules]}]}})

            full = (0, 1, 2, 3, 8, 9, 10, 11, 12)
            send(full[:4])
            send(full[4:])
            build = plugin.history.builds.heroes[hero]
            self.assertFalse(build["attribute_modules_complete"])
            send(full)
            self.assertTrue(build["attribute_modules_complete"])
            plugin.dispatch({"kind": "capture_gap", "dropped": 1, "timestamp_ns": str(2 * SECOND)})
            send((12,))
            self.assertFalse(build["attribute_modules_complete"])
            send(full)
            self.assertTrue(build["attribute_modules_complete"])

    def test_build_before_local_identity_uses_duty_roster_and_equipment_inventory(self):
        parser = PacketParser()
        player = 42
        solo, first, second = ((1 << 56) + (index << 32) + player for index in range(3))
        with tempfile.TemporaryDirectory() as folder, patch.dict(os.environ, {"AZUR_DAMAGE_HISTORY": folder}):
            with meter(live=False, emit=lambda row: None) as plugin:
                def send(number, sequence, fields):
                    plugin.dispatch({"kind": "packet", "direction": 2, "message_id": number, "sequence": sequence,
                                     "timestamp_ns": str(sequence * SECOND), "fields": fields,
                                     "type": parser.message_class(2, number).DESCRIPTOR.full_name})

                send(5008, 1, {"heros_info": {"heros": [
                    {"guid": str(first), "conf_id": 199008, "hero_grade": 6, "oguid": [0, 61, 62], "trail": False},
                    {"guid": str(second), "conf_id": 199001, "hero_grade": 0}]},
                    "group_mgrs": [{"type": 8, "cur_group": 1, "groups": [
                        {"id": 1, "heros": [{"hero_id": str(solo)}]}]}]})
                send(5008, 2, {"heros_info": {"heros": [{"guid": str(first), "hero_lv": 70}]}})
                send(6031, 3, {"ornaments": [{"guid": 61, "id": 1010211, "lv": 8, "grade": 2, "quality": 5},
                                            {"guid": 62, "id": 1010311, "lv": 3}]})
                send(6029, 4, {"guid": [62]})
                send(9103, 5, {"cmd": 256, "map_id": 639, "creator_id": 100, "player_id": player})
                send(9567, 6, {"player_list": [{"pid": player, "data": {"group": {
                    "control_hero": 199008, "hero_list": [{"hero_id": 199008}, {"hero_id": 199001}]}}},
                    {"pid": 51, "data": {"group": {"hero_list": [{"hero_id": 199008}]}}}]})
                send(11115, 7, {"from_id": str(first), "tar_id": "10", "val": 50})
                plugin.finish()
                self.assertIsNone(plugin.history.error)

            with ZipFile(next(Path(folder).glob("*.azurfight"))) as report:
                manifest = json.loads(report.read("manifest.json"))
                opening = json.loads(report.read("builds.jsonl").splitlines()[0])["players"]
            self.assertEqual(manifest["local_player"], str(player))
            slots = opening[str(player)]["slots"]
            self.assertEqual([slot["character_id"] for slot in slots], [str(first), str(second)])
            self.assertEqual([slot["character"]["hero_grade"] for slot in slots], [6, 0])
            self.assertEqual(slots[0]["character"]["hero_lv"], 70)
            self.assertFalse(slots[0]["character"]["trail"])
            self.assertEqual(slots[0]["character"]["equipment"],
                             [{"guid": 61, "id": 1010211, "lv": 8, "grade": 2, "quality": 5, "slot": 2}])
            self.assertNotIn("hero_grade", opening["51"]["slots"][0]["character"])

    def test_server_notices_replace_batch_damage_only_for_matching_targets(self):
        parser = PacketParser()
        player = 42
        hero = (1 << 56) + player
        handled_enemy = 200
        other_enemy = 300
        skill = 10101001
        with tempfile.TemporaryDirectory() as folder, patch.dict(os.environ, {"AZUR_DAMAGE_HISTORY": folder}):
            with meter(live=False, emit=lambda row: None) as plugin:
                def send(direction, number, sequence, fields):
                    plugin.dispatch({"kind": "packet", "direction": direction, "message_id": number,
                                     "sequence": sequence, "timestamp_ns": str(sequence * SECOND),
                                     "type": parser.message_class(direction, number).DESCRIPTOR.full_name, "fields": fields})

                def batch(target, sequence, amount):
                    send(1, 10705, sequence, {"uint64_dic": list(map(str, (hero, target, skill))),
                         "battle_info": [{"hurt_info": {"from_id": "1", "tar_id": "2", "skill_id": 3,
                                                        "dmg_inc_id": sequence, "hp_change": -amount}}]})

                def notice(sequence, amount, mask=0):
                    send(2, 11115, sequence, {"from_id": str(hero), "tar_id": str(handled_enemy),
                                             "val": amount, "mask": mask})

                send(2, 9103, 1, {"cmd": 256, "map_id": 100, "creator_id": player, "player_id": player})
                batch(handled_enemy, 2, 40)
                notice(3, 20, mask=1)
                self.assertEqual(plugin.damage[hero], 40)
                batch(other_enemy, 4, 50)
                notice(5, 35)
                self.assertEqual(plugin.damage[hero], 85)
                notice(6, 35)
                batch(handled_enemy, 7, 60)
                self.assertEqual(plugin.damage[hero], 120)
                self.assertEqual(plugin.counts[hero], 3)
                plugin.finish()

            with ZipFile(next(Path(folder).glob("*.azurfight"))) as report:
                manifest = json.loads(report.read("manifest.json"))
                events = list(map(json.loads, report.read("events.jsonl").splitlines()))
            self.assertEqual(manifest["summary"]["observed_duration_ns"], 2 * SECOND)
            self.assertEqual(manifest["coverage"]["batch_estimate"], 2)
            self.assertEqual([e["sequence"] for e in events if e["kind"] == "hit"], [4, 5, 6])
            self.assertEqual([e["sequence"] for e in events if e["kind"] == "batch_estimate"], [2, 7])

    def test_saved_builds_casts_buffs_and_duty_totals(self):
        parser = PacketParser()

        hero = (1 << 56) + 42
        other = hero + (1 << 32)
        third = other + (1 << 32)
        pet = (2 << 56) + 42
        summoned = pet + (1 << 32)
        enemy = (3 << 56) + 123
        sent = 0
        emitted = []
        with tempfile.TemporaryDirectory() as folder:
            with patch.dict(os.environ, {"AZUR_DAMAGE_HISTORY": folder}):
                with meter(live=False, emit=emitted.append) as plugin:
                    def send(direction, number, second, fields):
                        nonlocal sent
                        sent += 1
                        message = parser.message_class(direction, number)
                        plugin.dispatch({"kind": "packet", "direction": direction, "message_id": number,
                                         "type": message.DESCRIPTOR.full_name, "sequence": sent,
                                         "timestamp_ns": str(int(second * SECOND)), "fields": fields})

                    send(2, 9103, 1, {"cmd": 256, "map_id": 99, "creator_id": 100, "player_id": 42})
                    send(2, 5008, 1, {"heros_info": {"heros": [
                        {"guid": str(hero), "conf_id": 101010, "hero_grade": 2, "rune_ids": [88], "pet_id": str(pet)}]}})
                    send(2, 6031, 1, {"ornaments": [{"guid": 61, "id": 999, "wear_hero": str(hero), "lv": 5,
                                                      "infos": [{"key": 1, "val": 100}]}]})
                    send(2, 6517, 1, {"pet_infos": {"pets": [{"guid": str(pet), "config_id": 500185, "lv": 35,
                                                              "talent_id": 10, "gene_infos": [{"gene_id": 5}]}]}})
                    def map_packet(map_id):
                        return {"cmd": 256, "map_id": map_id, "creator_id": 100, "player_id": 42,
                                "map_info": {"players": [
                                    {"player_id": 42, "group": {"heros": list(map(str, (hero, other, third))),
                                     "pets": [str(pet), "0", "0"], "control": str(hero)}},
                                    {"player_id": 51, "group": {"heros": [str(hero + 9)]}}]}}

                    send(2, 9103, 2, {"cmd": 256, "map_id": 100, "creator_id": 100, "player_id": 42,
                                      "map_info": {"players": map_packet(100)["map_info"]["players"][1:]}})
                    send(2, 9567, 2, {"player_list": [{"pid": 42, "data": {"group": {
                        "control_hero": 101010, "hero_list": [{"hero_id": 101010}]}}}, {"pid": 51}]})
                    send(2, 11135, 2, {"infos": [{"unit_id": str(summoned), "pet_base_data": {
                        "source_pet_guid": str(pet)}}]})
                    def batch(direction, second, *entries):
                        send(direction, 10705 if direction == 1 else 10706, second,
                             {"uint64_dic": list(map(str, (hero, pet, enemy, 10101001, 89, summoned, 700, 44))),
                              "battle_info": entries})

                    def buff(op, **fields):
                        return {"element_info": {"op": op, "tar_id": "1", "uniqueId": "5",
                                                 "buff": {"attacker_id": "1", **fields}}}

                    def hit(source, damage_id, effect=False):
                        return {"hurt_info": {"from_id": str(source), "tar_id": "3", "skill_id": 4,
                                              "hp_change": -100, "dmg_inc_id": damage_id,
                                              **({"element_uniqueId": "5"} if effect else
                                                 {"verify_info": {"related_index": "8"}})}}

                    batch(1, 2.5, buff("BuffOpe_Add", cfg_id=7, layer=1, total_time="4000"))
                    action = {"unit_id": str(hero), "op_time": "3000", "skill": {"skill_id": 10101001}}
                    send(1, 11100, 3, {**action, "verify_info": {"battle_index": "44"}})
                    send(2, 9103, 3.005, map_packet(100))
                    send(2, 11101, 3.01, action)
                    effect = buff("BuffOpe_Chg", layer=2)
                    effect["element_info"]["verify_info"] = {"related_index": "8"}
                    batch(1, 3.2, hit(1, 1), effect, hit(1, 2, effect=True))
                    batch(2, 3.3, hit(1, 1), hit(1, 2))
                    batch(1, 3.4, hit(6, 3))
                    send(2, 11052, 4, {"enter_uuid": str(other), "leave_uuid": str(hero)})
                    batch(1, 4.1, hit(6, 4), buff("BuffOpe_Del"))
                    send(1, 11100, 4.2, {"unit_id": str(other), "op_time": "4200", "skill": {"skill_id": 123}})
                    send(2, 9590, 4.3, {"info": [{"player_id": 42, "sum_dmg": "300", "boss_dmg": "250"}]})
                    send(2, 9608, 4.4, {"info": [{"player_id": 42, "heros": [{"hero_info": {
                        "guid": str(hero), "dmg": "200"}}]}]})
                    plugin.dispatch({"kind": "capture_gap", "timestamp_ns": str(5 * SECOND), "dropped": 3})
                    self.assertEqual(len(list(Path(folder).glob("*.partial"))), 1)
                    send(2, 9103, 6, map_packet(200))
                    send(2, 6029, 6, {"ornaments": [{"guid": 61, "lv": 6}]})
                    batch(1, 6.5, hit(1, 5))
                    send(2, 9103, 7, {"cmd": 48, "map_info": {"objs": [
                        {"obj_id": 8, "complete": True, "expand_data": {"battle_group": {}}}]}})
                    send(2, 9103, 8, map_packet(300))
                    send(1, 11100, 9, {"unit_id": str(hero), "op_time": "9000", "skill": {"skill_id": 123}})
                    plugin.finish()
                    self.assertIsNone(plugin.history.error)

            reports = []
            for path in Path(folder).glob("*.azurfight"):
                with ZipFile(path) as report:
                    reports.append((json.loads(report.read("manifest.json")),
                                    list(map(json.loads, report.read("events.jsonl").splitlines())),
                                    list(map(json.loads, report.read("builds.jsonl").splitlines()))))
            self.assertEqual(len(reports), 2)
            report, events, builds = next(r for r in reports if r[0]["map_id"] == 100)
            self.assertEqual(report["summary"]["actors"][0]["damage"], 400)
            self.assertEqual(report["actors"][str(hero)]["config_id"], 101010)
            self.assertEqual(report["actors"][str(summoned)]["canonical_id"], str(pet))
            self.assertTrue(report["summary"]["incomplete"])
            slots = builds[0]["players"]["42"]["slots"]
            self.assertEqual([s["character_id"] for s in slots], [str(hero)])
            self.assertTrue(any([s["character_id"] for s in b["players"]["42"]["slots"]] ==
                                list(map(str, (hero, other, third))) for b in builds if "42" in b["players"]))
            self.assertEqual(slots[0]["character"]["hero_grade"], 2)
            self.assertEqual(slots[0]["character"]["equipment"][0]["lv"], 5)
            self.assertEqual(slots[0]["kibo"]["talent_id"], 10)
            self.assertEqual(builds[0]["players"]["51"]["slots"][0]["character"], {})
            updated = next(r for r in reports if r[0]["map_id"] == 200)
            self.assertEqual(updated[2][0]["players"]["42"]["slots"][0]["character"]["equipment"][0]["lv"], 6)
            self.assertEqual((updated[0]["end_marker"], int(updated[0]["end_ns"])), ("clear", 7 * SECOND))
            actions = [e for e in events if e["kind"] == "action"]
            hits = [e for e in events if e["kind"] == "hit"]
            self.assertEqual(len(actions), 2)
            self.assertEqual([h["execution"] for h in hits[:2]], [actions[0]["execution"]] * 2)
            self.assertEqual([h["on_field"] for h in hits], [True, True, True, False])
            self.assertEqual([e["kind"] for e in events].count("confirmation"), 2)
            self.assertEqual([e["stacks"] for e in events if e["kind"] in ("buff_baseline", "buff")], [1, 2, 2])
            self.assertEqual({e["buff_id"] for e in events if e["kind"] in ("buff_baseline", "buff")}, {700})
            self.assertEqual({e["game_duration"] for e in events if e["kind"] in ("buff_baseline", "buff")}, {"4000"})
            self.assertEqual([e["route"] for e in events if e["kind"] == "official"], [9590, 9608])
            self.assertEqual(list(Path(folder).glob("*.partial")), [])
