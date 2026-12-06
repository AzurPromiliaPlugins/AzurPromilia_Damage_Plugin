"""Decode individual hits from both directional battle report formats."""

from collections import OrderedDict


BATTLE_ROUTES = {(1, 10705), (2, 10706)}
SERVER_DAMAGE = (2, 11115)
BATTLE_TYPE = "Protocal.Cs.BattleInfoReduce"
RECENT_DAMAGE_IDS = 16384


class DamageBatches:
    def __init__(self):
        self._recent_hits = OrderedDict()

    def decode(self, event):
        hits = []
        self.observations = []
        fields = event.get("fields", {})
        route = event.get("direction"), event.get("message_id")
        if route == SERVER_DAMAGE:
            if event.get("type") != "Protocal.Cs.SCDamageInfo" or "from_id" not in fields or "val" not in fields:
                return hits, 1
            if fields["val"] > 0 and not fields.get("mask", 0) & 1:
                hits.append((int(fields["from_id"]), int(fields.get("tar_id", 0)),
                             0, fields.get("element_conf_id", 0), fields["val"]))
                source, target, _, element, damage = hits[-1]
                self.observations.append({"kind": "hit", "source": str(source), "target": str(target),
                                          "skill": element, "damage": damage, "remaining_hp": fields.get("tar_hp")})
            return hits, 0
        if route not in BATTLE_ROUTES:
            return hits, 0
        if event.get("type") != BATTLE_TYPE:
            return hits, 1

        ids = fields.get("uint64_dic", [])
        malformed = int(not fields)
        for entry in fields.get("battle_info", []):
            hurt = entry.get("hurt_info", {})
            hp_change = hurt.get("hp_change", 0)
            if not hurt or hp_change == 0 and not hurt.get("real_damage"):
                continue
            source = self._actor_id(ids, hurt.get("from_id", "0"))
            target = self._actor_id(ids, hurt.get("tar_id", "0"))
            if not source or not target:
                malformed += int(hp_change < 0)
                continue
            damage_id = hurt.get("dmg_inc_id", 0)
            if source == target and not damage_id and not hurt.get("skill_id"):
                continue
            skill = self._actor_id(ids, hurt.get("skill_id", 0))
            duplicate = hp_change < 0 and damage_id and self._seen(source, target, damage_id)
            kind = ("confirmation" if route[0] == 2 else "duplicate") if duplicate else (
                "hit" if hp_change < 0 else "heal" if hp_change > 0 else "zero_hit")
            if kind != "duplicate":
                verify = hurt.get("verify_info", {})
                self.observations.append({
                    "kind": kind, "source": str(source), "target": str(target), "skill": skill,
                    "damage": -hp_change if hp_change < 0 else 0,
                    "healing": hp_change if hp_change > 0 else 0, "damage_id": damage_id,
                    "real_damage": hurt.get("real_damage"), "remaining_hp": hurt.get("cur_hp"),
                    "break": bool(hurt.get("is_break")),
                    "action_ref": str(self._actor_id(ids, verify.get("related_index", 0)) or ""),
                    "effect_instance": str(self._actor_id(ids, hurt.get("element_uniqueId", 0)) or ""),
                })
            if duplicate or hp_change >= 0:
                continue
            hits.append((source, target, skill, 0, -hp_change))
        return hits, malformed

    @staticmethod
    def _actor_id(ids, index):
        # BattleService.IndexToGUID reserves zero and subtracts one before indexing.
        index = int(index)
        return int(ids[index - 1]) if 0 < index <= len(ids) else 0

    def _seen(self, source, target, damage_id):
        # The same hit can appear in both the client report and the server batch.
        key = source, target, damage_id
        if key in self._recent_hits:
            return True
        self._recent_hits[key] = None
        if len(self._recent_hits) > RECENT_DAMAGE_IDS:
            self._recent_hits.popitem(last=False)
        return False
