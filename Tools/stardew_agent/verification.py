"""Action acceptance registry used by the autonomous task scheduler.

Synthetic tests prove host logic, not that a game action is safe to schedule on a real
save.  The v4 planner therefore only emits actions whose exact variant has a recorded
real-device acceptance.  Capability support is necessary but not sufficient.
"""

from dataclasses import dataclass, field
import json
from typing import Dict, Iterable, List, Optional


@dataclass(frozen=True)
class VerificationRecord:
    action: str
    variant: str = ""
    level: str = "synthetic_only"  # real_device | synthetic_only | unsupported
    status: str = "NOT_RUN"
    evidence: str = ""
    notes: str = ""

    @property
    def key(self) -> str:
        return "%s:%s" % (self.action, self.variant) if self.variant else self.action

    def to_dict(self):
        return {
            "action": self.action, "variant": self.variant, "level": self.level,
            "status": self.status, "evidence": self.evidence, "notes": self.notes,
        }


class VerificationRegistry:
    """Small explicit allow-list; unknown variants are never autonomous-task eligible."""

    def __init__(self, records: Optional[Iterable[VerificationRecord]] = None,
                 allow_synthetic=False):
        self.records: Dict[str, VerificationRecord] = {}
        self.allow_synthetic = bool(allow_synthetic)
        for record in records or ():
            self.records[record.key] = record

    @staticmethod
    def _key(action, variant=""):
        return "%s:%s" % (action, variant) if variant else action

    def record(self, action, variant="", level="synthetic_only", status="NOT_RUN",
               evidence="", notes=""):
        entry = VerificationRecord(action, variant, level, status, evidence, notes)
        self.records[entry.key] = entry
        return entry

    def get(self, action, variant="") -> Optional[VerificationRecord]:
        return self.records.get(self._key(action, variant)) or self.records.get(action)

    def is_real_device_verified(self, action, variant="") -> bool:
        entry = self.get(action, variant)
        return bool(entry and entry.level == "real_device" and entry.status == "PASS")

    def may_schedule(self, action, variant="") -> bool:
        if self.is_real_device_verified(action, variant):
            return True
        if self.allow_synthetic:
            entry = self.get(action, variant)
            return bool(entry and entry.level == "synthetic_only" and entry.status == "PASS")
        return False

    def summary(self):
        return {
            "allowSyntheticForUnitTests": self.allow_synthetic,
            "records": [self.records[k].to_dict() for k in sorted(self.records)],
        }

    @classmethod
    def default(cls) -> "VerificationRegistry":
        # v3 evidence is in docs/audit/automation-v3-report.md and agent-live-05.
        records = [
            VerificationRecord("walk_to", "tile", "real_device", "PASS",
                               ".tmp/automation-v3-evidence/mumu/agent-live-05/report.json",
                               "PathFindController movement; route chosen by the game. NO_PATH is handled per stand tile."),
            VerificationRecord("use_tool", "hoe", "real_device", "PASS",
                               ".tmp/automation-v3-evidence/mumu/agent-live-05/report.json",
                               "Only accepted after get_tile proves HoeDirt was created."),
            VerificationRecord("use_tool", "wateringcan", "real_device", "PASS",
                               ".tmp/automation-v3-evidence/mumu/agent-live-05/report.json",
                               "Accepted only after get_tile proves watered=true and waterLeft decreased."),
            VerificationRecord("use_tool", "axe_twig", "real_device", "PASS",
                               ".tmp/automation-v4-evidence/mumu/standalone/v4-standalone-03-axe-twig.json + -07/-08",
                               "Paused dedicated save: select_slot(0), Axe on Twig (60,20); Twig disappeared, Wood +1, stamina 270->268. "
                               "The initial attempt with active slot 0 but activeItem null failed harmlessly (slot does not hold a tool); planner prepares slot first."),
            VerificationRecord("use_tool", "pickaxe_stone", "real_device", "PASS",
                               ".tmp/automation-v4-evidence/mumu/standalone/v4-standalone-10-pickaxe-stone.json + -11/-12",
                               "Stone (59,21) removed and stamina 268->266 immediately; Stone +1 inventory appeared after debris collection (settled state evidence)."),
            VerificationRecord("use_tool", "axe_weeds", "real_device", "PASS",
                               ".tmp/automation-v4-evidence/mumu/standalone/v4-standalone-14-axe-weeds.json + -15/-16",
                               "Weeds (59,19) removed and stamina 266->264 immediately; Fiber +1 appeared after debris collection. Covers id 675; ids 674/784 share name/type classification but are not separately claimed."),
            VerificationRecord("interact", "litter_same_tile", "real_device", "PASS",
                               ".tmp/automation-v2-evidence/mumu + v3 report",
                               "checkAction only clears Litter when the farmer occupies its tile; walk_to cannot target it."),
            VerificationRecord("talk", "npc_greet", "real_device", "PASS",
                               ".tmp/automation-v2-evidence/mumu (Town Alex talk + close_menu)",
                               "Greeting dialogue was opened and closed in v2; autonomous Agent path uses the same structured actions."),
            VerificationRecord("close_menu", "dialogue", "real_device", "PASS",
                               ".tmp/automation-v2-evidence/mumu (DialogueBox.closeDialogue)"),
            VerificationRecord("harvest", "ready_crop", "synthetic_only", "PASS",
                               "Tools/tests/test_stardew_agent.py + AutomationTests",
                               "NOT_RUN on real device: dedicated save has no mature crop."),
            VerificationRecord("plant", "seed_on_hoedirt", "synthetic_only", "PASS",
                               "Tools/tests/test_stardew_agent.py + AutomationTests",
                               "NOT_RUN on real device: dedicated save has no seed."),
            VerificationRecord("consume", "edible_item", "synthetic_only", "PASS",
                               "Tools/tests/test_stardew_agent.py + AutomationTests",
                               "NOT_RUN on real device: dedicated save has no food."),
            VerificationRecord("answer_dialogue", "question_option", "synthetic_only", "PASS",
                               "Tools/tests/AutomationTests",
                               "NOT_RUN on real device: no real question with options observed."),
            VerificationRecord("advance_dialogue", "npc_dialogue", "synthetic_only", "PASS",
                               "Tools/tests/AutomationTests",
                               "NOT_RUN on real device: advance was not revalidated on the dedicated save."),
        ]
        return cls(records)

    @classmethod
    def load(cls, path=None, allow_synthetic=False):
        registry = cls.default()
        registry.allow_synthetic = bool(allow_synthetic)
        if not path:
            return registry
        with open(path, "r", encoding="utf-8-sig") as fh:
            data = json.load(fh)
        for raw in data.get("records", []) if isinstance(data, dict) else []:
            if not isinstance(raw, dict) or not isinstance(raw.get("action"), str):
                continue
            entry = VerificationRecord(
                action=raw["action"], variant=str(raw.get("variant") or raw.get("signature") or ""),
                level=str(raw.get("level") or "synthetic_only"), status=str(raw.get("status") or "NOT_RUN"),
                evidence=str(raw.get("evidence") or ""), notes=str(raw.get("notes") or ""),
            )
            registry.records[entry.key] = entry
        return registry


def variant_for_use_tool(tool) -> str:
    text = str(tool or "").strip().lower().replace(" ", "").replace("_", "")
    return {"wateringcan": "wateringcan", "can": "wateringcan"}.get(text, text)
