#!/usr/bin/env python3
"""Validate a Phase 2.2 device trace against the S1-S7 acceptance matrix.

Schema 2 (Phase 2.2-B2 / D3) adds an explicit attempt state column and records the
diagnostic buffer/fault counters in each heartbeat. Schema 1 (D2 and earlier) is still
parsed with its original meaning and the original strict rules; it is never silently
upgraded or reinterpreted.

    P22TRACE|schema=2|mainTid=...|loaderTid=...|firstTickTid=...|attempts=...
    H|ticks|mainTid|attempts|accepted|cancelled|superseded|dropped|identityCount|
      identityExhausted|readErrors|writeErrors|bridgeRefusals|logDropped|recordFaults|
      duplicateCreations|wrongThreadAdvances|staleAttempts|failedAttempts|unknownTransitions
    R|seq|kind|attempt|epoch|tid|mainTid|identity|mode|moved|loaded|outcome|refusal|state
    W|phase|seq|attempt|mode|loaded|player|location|year|season|day|mainTid|currentTid

This tool is read-only and never contacts a device or reads a save file. ``--self-test``
runs synthetic schema-1 compatibility cases and schema-2 state-machine/negative cases in CI.
"""

import argparse
import json
import sys
import tempfile
from collections import Counter
from pathlib import Path

SCENARIOS = ("S1", "S2", "S3", "S4", "S5", "S6", "S7", "generic")

# ---------------------------------------------------------------- schema 1 (legacy)

KNOWN_OUTCOMES_V1 = {
    "ResetBegan",
    "ResetCompleted",
    "ResetCancelledPending",
    "AttemptCreated",
    "CreationWithoutIdentity",
    "AttemptIdentityExhausted",
    "EntryMatchesPending",
    "EntryWithoutPending",
    "EntryIdentityMismatch",
    "EntryUnknownIdentity",
    "NewGameEntry",
    "InProgress",
    "CompletionAccepted",
    "DuplicateCompletion",
    "ForeignAttempt",
    "Cancelled",
    "LoadFailed",
    "AdvanceWithoutPending",
    "AdvanceUnknownIdentity",
    "DayEdgeAfterCompletion",
    "DayEdgeCannotComplete",
    "DayEdgeNoAttempt",
    "InvalidKind",
}

# ---------------------------------------------------------------- schema 2 (B2 / D3)

KNOWN_OUTCOMES_V2 = {
    "ResetBegan",
    "ResetCancelledPending",
    "ResetCompleted",
    "AttemptCreated",
    "AttemptCreatedDuringReset",
    "CreationWithoutIdentity",
    "DuplicateCreation",
    "AttemptIdentityExhausted",
    "EntryMatchesPending",
    "EntryWithoutPending",
    "EntryIdentityMismatch",
    "EntryUnknownIdentity",
    "NewGameEntry",
    "InProgress",
    "CompletionAccepted",
    "DuplicateCompletion",
    "AdvanceAfterCompletion",
    "ForeignAttempt",
    "AdvanceWithoutPending",
    "AdvanceUnknownIdentity",
    "AdvanceFromUnknownState",
    "StaleEpochAdvance",
    "WrongThreadAdvance",
    "LoadFailed",
    "Cancelled",
    "UnknownAdvanceMode",
    "DayEdgeAfterCompletion",
    "DayEdgeCannotComplete",
    "DayEdgeNoAttempt",
    "DayEdgeWrongThread",
    "InvalidKind",
}

VALID_STATES = {
    "NONE", "CREATED", "REGISTERED", "ADVANCING", "COMPLETED",
    "CANCELLED", "SUPERSEDED", "FAILED", "UNKNOWN",
}
PENDING_STATES = {"CREATED", "REGISTERED", "ADVANCING"}
TERMINAL_STATES = {"COMPLETED", "CANCELLED", "SUPERSEDED", "FAILED", "UNKNOWN"}
SUCCESS_OUTCOMES = {"CompletionAccepted"}
BAD_REFUSALS = {
    "IdentityAlreadyRegistered", "ResetInProgress", "IdentitySpaceExhausted",
    "MissingAttemptIdentity", "NoRegisteredLoaderIdentity", "ForeignAttemptIdentity",
    "ForeignAttemptEpoch", "AttemptStateNotAdvanceable", "UnregisteredLoaderIdentity",
    "ResetEpochChanged", "AdvanceOnNonMainThread", "MainThreadUnknown",
    "UnexpectedAdvanceMode", "DayEdgeNotOnMainThread", "CompletionAlreadyAccepted",
}

HEARTBEAT_V2_FIELDS = (
    "ticks", "mainTid", "attempts", "accepted", "cancelled", "superseded",
    "dropped", "identityCount", "identityExhausted", "readErrors", "writeErrors",
    "bridgeRefusals", "logDropped", "recordFaults", "duplicateCreations",
    "wrongThreadAdvances", "staleAdvances", "failedAttempts", "unknownTransitions",
)


class TraceError(Exception):
    pass


def parse_int(value, name, minimum=None):
    try:
        number = int(value)
    except (TypeError, ValueError):
        raise TraceError("%s is not an integer: %r" % (name, value))
    if minimum is not None and number < minimum:
        raise TraceError("%s is below %d: %d" % (name, minimum, number))
    return number


def parse_fixed_heartbeat(parts, line_number, errors, keys):
    if len(parts) != len(keys) + 1:
        errors.append("line %d: H line has %d fields, expected %d" %
                      (line_number, len(parts), len(keys) + 1))
        return None
    try:
        values = {key: parse_int(parts[index + 1], key, 0) for index, key in enumerate(keys)}
    except TraceError as exc:
        errors.append("line %d: %s" % (line_number, exc))
        return None
    return values


def parse_trace(path):
    header = None
    raw = []
    errors = []
    text = Path(path).read_text(encoding="utf-8")
    for line_number, source in enumerate(text.splitlines(), 1):
        line = source.strip().lstrip("\ufeff")
        if not line:
            continue
        parts = line.split("|")
        if parts[0] == "P22TRACE":
            if header is not None:
                errors.append("line %d: duplicate header" % line_number)
                continue
            fields = {}
            for item in parts[1:]:
                if "=" not in item:
                    errors.append("line %d: header field is not key=value: %r" % (line_number, item))
                    continue
                key, value = item.split("=", 1)
                if key in fields:
                    errors.append("line %d: duplicate header field %s" % (line_number, key))
                fields[key] = value
            header = fields
        else:
            raw.append((line_number, parts))

    schema = header.get("schema") if header is not None else "1"
    if schema not in ("1", "2"):
        if header is None:
            schema = "1"
        else:
            errors.append("unsupported trace schema %r" % schema)
            schema = "1"

    heartbeats = []
    records = []
    world = []
    for line_number, parts in raw:
        tag = parts[0]
        if tag == "H":
            if schema == "1":
                if len(parts) != 13:
                    errors.append("line %d: H line has %d fields, expected 13" %
                                  (line_number, len(parts)))
                    continue
                keys = ("ticks", "mainTid", "attempts", "accepted", "cancelled",
                        "superseded", "dropped", "identityCount", "identityExhausted",
                        "readErrors", "writeErrors", "bridgeRefusals")
                parsed = parse_fixed_heartbeat(parts, line_number, errors, keys)
                if parsed is not None:
                    heartbeats.append(parsed)
            else:
                parsed = parse_fixed_heartbeat(parts, line_number, errors, HEARTBEAT_V2_FIELDS)
                if parsed is not None:
                    heartbeats.append(parsed)
        elif tag == "R":
            expected = 13 if schema == "1" else 14
            if len(parts) != expected:
                errors.append("line %d: R line has %d fields, expected %d" %
                              (line_number, len(parts), expected))
                continue
            try:
                moved = parse_int(parts[9], "moved", 0)
                loaded = parse_int(parts[10], "loaded", 0)
                if moved not in (0, 1) or loaded not in (0, 1):
                    raise TraceError("moved/loaded must be 0 or 1")
                item = {
                    "seq": parse_int(parts[1], "seq", 0),
                    "kind": parse_int(parts[2], "kind"),
                    "attempt": parse_int(parts[3], "attempt", 0),
                    "epoch": parse_int(parts[4], "epoch"),
                    "tid": parse_int(parts[5], "tid", 0),
                    "mainTid": parse_int(parts[6], "mainTid", 0),
                    "identity": parse_int(parts[7], "identity", 0),
                    "mode": parse_int(parts[8], "mode"),
                    "moved": bool(moved),
                    "loaded": bool(loaded),
                    "outcome": parts[11],
                    "refusal": parts[12],
                    "line": line_number,
                }
                if schema == "2":
                    item["state"] = parts[13]
                records.append(item)
            except TraceError as exc:
                errors.append("line %d: %s" % (line_number, exc))
        elif tag == "W":
            expected = 12 if schema == "1" else 13
            if len(parts) != expected:
                errors.append("line %d: W line has %d fields, expected %d" %
                              (line_number, len(parts), expected))
                continue
            try:
                item = {
                    "phase": parts[1],
                    "seq": parse_int(parts[2], "seq", 0),
                    "attempt": parse_int(parts[3], "attempt", 0),
                    "mode": parse_int(parts[4], "mode"),
                    "loaded": parse_int(parts[5], "loaded", 0),
                    "player": parse_int(parts[6], "player", 0),
                    "location": parse_int(parts[7], "location", 0),
                    "year": parse_int(parts[8], "year"),
                    "season": parse_int(parts[9], "season"),
                    "day": parse_int(parts[10], "day"),
                    "tid": parse_int(parts[11], "tid", 0),
                    "line": line_number,
                }
                if schema == "2":
                    item["currentTid"] = parse_int(parts[12], "currentTid", 0)
                world.append(item)
            except TraceError as exc:
                errors.append("line %d: %s" % (line_number, exc))
        else:
            errors.append("line %d: unknown line tag %r" % (line_number, tag))

    return {
        "schema": schema,
        "header": header,
        "heartbeats": heartbeats,
        "records": records,
        "world": world,
        "errors": errors,
    }


def latest_heartbeat(heartbeats):
    if not heartbeats:
        return None
    return max(heartbeats, key=lambda h: h["ticks"])


# ---------------------------------------------------------------- schema 1 validation

def validate_v1(trace, scenario):
    reasons = []
    warnings = []
    header = trace["header"]
    records = trace["records"]
    world = trace.get("world", [])
    errors = list(trace["errors"])

    if header is None:
        errors.append("missing P22TRACE header")
    else:
        if header.get("schema") != "1":
            errors.append("header schema is not 1")
        try:
            main_tid = parse_int(header.get("mainTid", "0"), "header.mainTid", 0)
            if main_tid <= 0:
                errors.append("header.mainTid is not set")
        except TraceError as exc:
            errors.append(str(exc))

    if not records:
        warnings.append("no R records (valid for S1 only)")
    if errors:
        return {
            "status": "FAIL",
            "schema": 1,
            "reasons": errors,
            "warnings": warnings,
            "counts": {},
            "header": header,
            "records": len(records),
            "world": world,
        }

    seqs = [r["seq"] for r in records]
    for previous, current in zip(seqs, seqs[1:]):
        if current != previous + 1:
            reasons.append("sequence gap or duplicate: %d -> %d" % (previous, current))

    main_tid = parse_int(header.get("mainTid", "0"), "header.mainTid", 0)
    outcomes = Counter()
    kinds = Counter()
    for record in records:
        outcome = record["outcome"]
        outcomes[outcome] += 1
        kinds[record["kind"]] += 1
        if outcome not in KNOWN_OUTCOMES_V1:
            reasons.append("line %d: unknown outcome %r" % (record["line"], outcome))
        if record["mainTid"] != main_tid:
            reasons.append("line %d: record mainTid %d != header %d" %
                           (record["line"], record["mainTid"], main_tid))
        if record["tid"] <= 0:
            reasons.append("line %d: non-positive thread id" % record["line"])
        if outcome == "CompletionAccepted":
            if not (record["kind"] == 5 and record["mode"] == 3 and
                    record["moved"] and record["loaded"]):
                reasons.append("line %d: CompletionAccepted has the wrong shape" % record["line"])
        if outcome == "DuplicateCompletion" and record["kind"] != 5:
            reasons.append("line %d: DuplicateCompletion is not an advance" % record["line"])
        if outcome == "ForeignAttempt" and record["kind"] != 5:
            reasons.append("line %d: ForeignAttempt is not an advance" % record["line"])
        if outcome == "AttemptCreated" and record["kind"] != 4:
            reasons.append("line %d: AttemptCreated is not a creation" % record["line"])
        if outcome == "EntryMatchesPending" and record["kind"] != 3:
            reasons.append("line %d: EntryMatchesPending is not a load entry" % record["line"])
        if outcome == "DayEdgeAfterCompletion" and record["kind"] != 6:
            reasons.append("line %d: day edge is not kind 6" % record["line"])
        if outcome.endswith("UnknownIdentity") or outcome == "EntryIdentityMismatch":
            reasons.append("line %d: identity is unknown/mismatched" % record["line"])

    heartbeat = latest_heartbeat(trace["heartbeats"])
    if heartbeat:
        if heartbeat["dropped"] > 0:
            reasons.append("ring overflow: dropped=%d" % heartbeat["dropped"])
        if heartbeat["identityExhausted"] > 0:
            reasons.append("identity space exhausted=%d" % heartbeat["identityExhausted"])
        if heartbeat["readErrors"] > 0:
            reasons.append("reader errors=%d" % heartbeat["readErrors"])
        if heartbeat["writeErrors"] > 0:
            reasons.append("writer errors=%d" % heartbeat["writeErrors"])
        if heartbeat["bridgeRefusals"] > 0:
            warnings.append("bridge refusals=%d (binding retried)" % heartbeat["bridgeRefusals"])
    else:
        warnings.append("no H heartbeat; tick/main-thread reference is weaker")

    if scenario == "S1":
        if outcomes["AttemptCreated"] or outcomes["EntryMatchesPending"] or \
                outcomes["CompletionAccepted"] or outcomes["ResetBegan"]:
            reasons.append("S1 title idle contains load/reset activity")
    elif scenario == "S2":
        if outcomes["AttemptCreated"] != 1:
            reasons.append("S2 expected 1 attempt, got %d" % outcomes["AttemptCreated"])
        if outcomes["EntryMatchesPending"] != 1:
            reasons.append("S2 expected 1 matching entry, got %d" %
                           outcomes["EntryMatchesPending"])
        if outcomes["CompletionAccepted"] != 1:
            reasons.append("S2 expected 1 completion, got %d" % outcomes["CompletionAccepted"])
        if outcomes["ForeignAttempt"] or outcomes["DuplicateCompletion"] or \
                outcomes["AdvanceWithoutPending"]:
            reasons.append("S2 has foreign/duplicate/orphan advances")
        completion_world = next((w for w in world if w["phase"] == "after_completion"), None)
        if completion_world is None:
            warnings.append("S2 has no after_completion world snapshot")
        else:
            if not completion_world["player"] or not completion_world["location"]:
                warnings.append("after_completion world snapshot has null player/location")
            if completion_world["year"] < 1 or completion_world["season"] < 0 or \
                    completion_world["day"] < 1:
                warnings.append("after_completion world snapshot has invalid date")
    elif scenario == "S3":
        if outcomes["CompletionAccepted"] != 1:
            reasons.append("S3 completion count changed: %d" % outcomes["CompletionAccepted"])
        if outcomes["DayEdgeAfterCompletion"] < 1:
            reasons.append("S3 has no day edge after completion")
        if outcomes["AttemptCreated"] != 1:
            reasons.append("S3 expected the original attempt only")
        day_world = next((w for w in world if w["phase"] == "after_day"), None)
        if day_world is None:
            warnings.append("S3 has no after_day world snapshot")
        elif not day_world["player"] or not day_world["location"]:
            warnings.append("after_day world snapshot has null player/location")
    elif scenario == "S4":
        if (outcomes["ResetBegan"] + outcomes["ResetCancelledPending"]) < 1 or \
                outcomes["ResetCompleted"] < 1:
            reasons.append("S4 reset entry/exit missing")
        first_reset = next((r["seq"] for r in records
                            if r["outcome"] in ("ResetBegan", "ResetCancelledPending")), None)
        if first_reset is not None:
            after = [r for r in records if r["seq"] > first_reset and
                     r["outcome"] == "CompletionAccepted"]
            if after:
                reasons.append("S4 completion after reset")
    elif scenario == "S5":
        if outcomes["AttemptCreated"] != 2:
            reasons.append("S5 expected 2 attempts, got %d" % outcomes["AttemptCreated"])
        if outcomes["CompletionAccepted"] != 2:
            reasons.append("S5 expected 2 completions, got %d" % outcomes["CompletionAccepted"])
        if outcomes["ForeignAttempt"] or outcomes["DuplicateCompletion"]:
            reasons.append("S5 has foreign/duplicate advances")
    elif scenario == "S6":
        if outcomes["CompletionAccepted"]:
            reasons.append("S6 completion after cancellation")
        if outcomes["Cancelled"] < 1 and outcomes["ResetCancelledPending"] < 1:
            reasons.append("S6 no cancellation/reset signal")
    elif scenario == "S7":
        if outcomes["CompletionAccepted"]:
            reasons.append("S7 saw a completion without an advance")
        if outcomes["InProgress"] or outcomes["LoadFailed"] or outcomes["Cancelled"]:
            warnings.append("S7 saw a non-mode7 advance/lifecycle")
        return {
            "status": "INCONCLUSIVE",
            "schema": 1,
            "reasons": reasons,
            "warnings": warnings + ["S7 is observational: no Advance is not proof of mode 7"],
            "counts": dict(outcomes),
            "header": header,
            "records": len(records),
            "world": world,
        }
    elif scenario != "generic":
        reasons.append("unknown scenario %r" % scenario)

    return {
        "status": "FAIL" if reasons else "PASS",
        "schema": 1,
        "reasons": reasons,
        "warnings": warnings,
        "counts": dict(outcomes),
        "kinds": dict(kinds),
        "header": header,
        "records": len(records),
        "world": world,
        "latest": heartbeat,
    }


# ---------------------------------------------------------------- schema 2 validation

def validate_v2(trace, scenario):
    reasons = []
    warnings = []
    header = trace["header"]
    records = trace["records"]
    world = trace.get("world", [])
    errors = list(trace["errors"])

    if header is None:
        errors.append("missing P22TRACE header")
        main_tid = 0
    else:
        if header.get("schema") != "2":
            errors.append("header schema is not 2")
        try:
            main_tid = parse_int(header.get("mainTid", "0"), "header.mainTid", 0)
            if main_tid <= 0:
                errors.append("header.mainTid is not set")
        except TraceError as exc:
            errors.append(str(exc))
            main_tid = 0

    if errors:
        return {
            "status": "FAIL", "schema": 2, "reasons": errors, "warnings": warnings,
            "counts": {}, "header": header, "records": len(records), "world": world,
        }

    outcomes = Counter()
    attempts = {}
    identity_to_attempt = {}
    active_id = None
    next_attempt_id = 1
    reset_depth = 0
    accepted_ids = []
    accepted_rows = []
    reset_seqs = []
    created_count = 0
    cancelled_count = 0
    superseded_count = 0
    day_completion_seqs = []
    previous_seq = None

    def why(record, message):
        reasons.append("line %d (seq %d): %s" % (record["line"], record["seq"], message))

    def require(condition, record, message):
        if not condition:
            why(record, message)

    def state_matches(record, expected):
        require(record["state"] == expected, record,
                "reported state %s != transition-derived state %s" %
                (record["state"], expected))

    def known_attempt(record, allow_zero=False):
        attempt_id = record["attempt"]
        if attempt_id == 0 and allow_zero:
            return None
        if attempt_id not in attempts:
            why(record, "attempt %d is not registered by a prior creation" % attempt_id)
            return None
        return attempts[attempt_id]

    def require_active(record):
        nonlocal active_id
        attempt = known_attempt(record)
        if attempt is None:
            return None
        if active_id != attempt["id"]:
            why(record, "attempt %d is not the active attempt %s" %
                (attempt["id"], active_id))
            return None
        if attempt["state"] not in PENDING_STATES:
            why(record, "attempt %d is %s, not advanceable" %
                (attempt["id"], attempt["state"]))
            return None
        return attempt

    for record in records:
        seq = record["seq"]
        if previous_seq is None:
            if seq != 0:
                why(record, "first sequence must be 0, got %d" % seq)
        elif seq != previous_seq + 1:
            why(record, "sequence gap or duplicate: %d -> %d" % (previous_seq, seq))
        previous_seq = seq

        outcome = record["outcome"]
        outcomes[outcome] += 1
        if outcome not in KNOWN_OUTCOMES_V2:
            why(record, "unknown outcome %r" % outcome)
        if record["state"] not in VALID_STATES:
            why(record, "unknown attempt state %r" % record["state"])
        if record["mainTid"] != main_tid:
            why(record, "record mainTid %d != header %d" %
                (record["mainTid"], main_tid))
        if record["tid"] <= 0:
            why(record, "non-positive thread id")
        if record["kind"] < 1 or record["kind"] > 6:
            why(record, "signal kind %d outside 1..6" % record["kind"])
        if record["identity"] < 0 or record["identity"] > 255:
            why(record, "identity key %d outside 0..255" % record["identity"])

        kind = record["kind"]

        if outcome == "AttemptCreated":
            require(kind == 4, record, "AttemptCreated must be kind 4")
            require(record["attempt"] == next_attempt_id, record,
                    "new attempt id %d is not sequential %d" %
                    (record["attempt"], next_attempt_id))
            require(record["identity"] > 0, record, "created attempt needs identity > 0")
            require(record["identity"] not in identity_to_attempt, record,
                    "identity re-registered under a new attempt")
            require(reset_depth == 0, record, "creation during reset must be UNKNOWN")
            if active_id in attempts and attempts[active_id]["state"] in PENDING_STATES:
                attempts[active_id]["state"] = "SUPERSEDED"
                superseded_count += 1
            attempt = {
                "id": record["attempt"], "identity": record["identity"],
                "epoch": record["epoch"], "state": "REGISTERED",
            }
            attempts[attempt["id"]] = attempt
            identity_to_attempt[attempt["identity"]] = attempt["id"]
            active_id = attempt["id"]
            next_attempt_id += 1
            created_count += 1
            state_matches(record, "REGISTERED")

        elif outcome == "DuplicateCreation":
            require(kind == 4, record, "DuplicateCreation must be kind 4")
            attempt = known_attempt(record)
            if attempt is not None:
                require(record["identity"] == attempt["identity"], record,
                        "duplicate creation identity differs from registered identity")
                require(record["state"] == attempt["state"], record,
                        "duplicate creation changed state")
            why(record, "duplicate creation of the same identity")

        elif outcome == "AttemptCreatedDuringReset":
            require(kind == 4, record, "AttemptCreatedDuringReset must be kind 4")
            require(reset_depth > 0, record, "AttemptCreatedDuringReset outside reset")
            require(record["attempt"] == next_attempt_id, record,
                    "attempt id is not sequential")
            require(record["identity"] > 0, record, "created attempt needs identity > 0")
            require(record["identity"] not in identity_to_attempt, record,
                    "identity re-registered during reset")
            attempt = {
                "id": record["attempt"], "identity": record["identity"],
                "epoch": record["epoch"], "state": "UNKNOWN",
            }
            attempts[attempt["id"]] = attempt
            identity_to_attempt[attempt["identity"]] = attempt["id"]
            next_attempt_id += 1
            created_count += 1
            state_matches(record, "UNKNOWN")
            why(record, "creation during reset has UNKNOWN ownership")

        elif outcome in ("CreationWithoutIdentity", "AttemptIdentityExhausted"):
            require(kind == 4, record, outcome + " must be kind 4")
            require(record["attempt"] == 0, record, outcome + " must have attempt 0")
            state_matches(record, "UNKNOWN")
            why(record, outcome)

        elif outcome == "EntryMatchesPending":
            require(kind == 3, record, "EntryMatchesPending must be kind 3")
            require(record["loaded"], record, "load-entry observation must have loadedGame=1")
            require(not record["moved"], record, "load-entry observation must have moved=0")
            attempt = require_active(record)
            if attempt is not None:
                require(record["identity"] == attempt["identity"], record,
                        "entry loader identity does not match active attempt")
                require(record["epoch"] == attempt["epoch"], record,
                        "entry epoch differs from creation epoch")
                state_matches(record, attempt["state"])
            # Deliberately no mutation: loadForNewGame has no causal attempt context.

        elif outcome in ("EntryWithoutPending", "EntryIdentityMismatch", "EntryUnknownIdentity"):
            require(kind == 3, record, outcome + " must be kind 3")
            require(record["loaded"], record, outcome + " must have loadedGame=1")
            require(not record["moved"], record, outcome + " must have moved=0")
            if outcome == "EntryIdentityMismatch":
                attempt = known_attempt(record)
                if attempt is not None:
                    require(record["identity"] == attempt["identity"], record,
                            "EntryIdentityMismatch carries a different registered identity")
                why(record, "entry identity mismatch")
            elif outcome == "EntryUnknownIdentity":
                state_matches(record, "UNKNOWN")
                why(record, "entry identity is unknown")
            else:
                why(record, "entry without active pending attempt")

        elif outcome == "NewGameEntry":
            require(kind == 3, record, "NewGameEntry must be kind 3")
            require(not record["loaded"], record, "NewGameEntry must have loadedGame=0")
            require(not record["moved"], record, "NewGameEntry must have moved=0")
            require(record["attempt"] == 0, record, "NewGameEntry must not own an attempt")
            state_matches(record, "NONE")

        elif outcome == "InProgress":
            require(kind == 5, record, "InProgress must be kind 5")
            require(record["moved"], record, "InProgress must have moved=1")
            require(record["mode"] == 6, record, "InProgress must be in loading mode 6")
            require(record["tid"] == main_tid, record,
                    "advance occurred on non-main thread")
            attempt = require_active(record)
            if attempt is not None:
                require(record["identity"] == attempt["identity"], record,
                        "advance identity does not match active attempt")
                require(record["epoch"] == attempt["epoch"], record,
                        "advance epoch differs from creation epoch")
                attempt["state"] = "ADVANCING"
                state_matches(record, "ADVANCING")

        elif outcome == "CompletionAccepted":
            require(kind == 5, record, "CompletionAccepted must be kind 5")
            require(record["moved"] and record["mode"] == 3 and record["loaded"], record,
                    "CompletionAccepted has the wrong success shape")
            require(record["tid"] == main_tid, record,
                    "completion accepted on wrong thread")
            attempt = require_active(record)
            if attempt is not None:
                require(record["identity"] == attempt["identity"], record,
                        "completion identity does not match active attempt")
                require(record["epoch"] == attempt["epoch"], record,
                        "completion epoch differs from creation epoch")
                attempt["state"] = "COMPLETED"
                accepted_ids.append(attempt["id"])
                accepted_rows.append(record)
                state_matches(record, "COMPLETED")

        elif outcome == "DuplicateCompletion":
            require(kind == 5, record, "DuplicateCompletion must be kind 5")
            require(record["moved"] and record["mode"] == 3 and record["loaded"], record,
                    "DuplicateCompletion has the wrong shape")
            attempt = known_attempt(record)
            if attempt is not None:
                require(attempt["state"] == "COMPLETED", record,
                        "DuplicateCompletion for non-completed attempt")
                state_matches(record, "COMPLETED")
            why(record, "duplicate completion")

        elif outcome == "AdvanceAfterCompletion":
            require(kind == 5, record, "AdvanceAfterCompletion must be kind 5")
            attempt = known_attempt(record)
            if attempt is not None:
                require(attempt["state"] == "COMPLETED", record,
                        "AdvanceAfterCompletion for non-completed attempt")
                state_matches(record, "COMPLETED")
            why(record, "advance after completion")

        elif outcome == "ForeignAttempt":
            require(kind == 5, record, "ForeignAttempt must be kind 5")
            require(record["refusal"] != "", record, "ForeignAttempt needs a refusal reason")
            attempt = known_attempt(record)
            if attempt is not None:
                require(attempt["state"] in TERMINAL_STATES or attempt["id"] != active_id,
                        record, "ForeignAttempt labels the active pending attempt as foreign")
                state_matches(record, attempt["state"])
            why(record, "foreign/stale attempt advance")

        elif outcome == "AdvanceWithoutPending":
            require(kind == 5, record, "AdvanceWithoutPending must be kind 5")
            if record["attempt"] != 0:
                attempt = known_attempt(record)
                if attempt is not None:
                    require(attempt["state"] in TERMINAL_STATES, record,
                            "AdvanceWithoutPending attempt is not terminal")
                    state_matches(record, attempt["state"])
            else:
                require(record["state"] in ("NONE", "UNKNOWN"), record,
                        "orphan advance has invalid state")

        elif outcome == "AdvanceUnknownIdentity":
            require(kind == 5, record, "AdvanceUnknownIdentity must be kind 5")
            state_matches(record, "UNKNOWN")
            why(record, "advance with lost/unknown identity")

        elif outcome == "AdvanceFromUnknownState":
            require(kind == 5, record, "AdvanceFromUnknownState must be kind 5")
            attempt = known_attempt(record)
            if attempt is not None:
                require(attempt["state"] == "UNKNOWN", record,
                        "AdvanceFromUnknownState for non-UNKNOWN attempt")
                state_matches(record, "UNKNOWN")
            why(record, "advance from UNKNOWN state")

        elif outcome == "StaleEpochAdvance":
            require(kind == 5, record, "StaleEpochAdvance must be kind 5")
            attempt = require_active(record)
            if attempt is not None:
                attempt["state"] = "UNKNOWN"
                active_id = None
                state_matches(record, "UNKNOWN")
            why(record, "cross-epoch advance refused")

        elif outcome == "WrongThreadAdvance":
            require(kind == 5, record, "WrongThreadAdvance must be kind 5")
            attempt = known_attempt(record)
            if attempt is not None:
                require(attempt["id"] == active_id and attempt["state"] in PENDING_STATES,
                        record, "WrongThreadAdvance is not about active pending attempt")
                state_matches(record, attempt["state"])
            why(record, "advance on wrong thread or unknown main thread")

        elif outcome == "LoadFailed":
            require(kind == 5, record, "LoadFailed must be kind 5")
            if record["refusal"] == "CompletionWithoutLoadedGame":
                require(record["moved"] and record["mode"] == 3 and not record["loaded"],
                        record, "CompletionWithoutLoadedGame has wrong shape")
            else:
                require(not record["moved"], record, "LoadFailed must have moved=0")
            attempt = require_active(record)
            if attempt is not None:
                attempt["state"] = "FAILED"
                active_id = None
                state_matches(record, "FAILED")

        elif outcome == "Cancelled":
            require(kind == 5, record, "Cancelled must be kind 5")
            require(record["moved"] and record["mode"] == 0 and not record["loaded"], record,
                    "Cancelled has wrong title-mode shape")
            attempt = require_active(record)
            if attempt is not None:
                attempt["state"] = "CANCELLED"
                active_id = None
                cancelled_count += 1
                state_matches(record, "CANCELLED")

        elif outcome == "UnknownAdvanceMode":
            require(kind == 5, record, "UnknownAdvanceMode must be kind 5")
            attempt = require_active(record)
            if attempt is not None:
                attempt["state"] = "UNKNOWN"
                active_id = None
                state_matches(record, "UNKNOWN")
            why(record, "unexpected advance mode")

        elif outcome == "InvalidKind":
            require(kind < 1 or kind > 6, record, "InvalidKind has a valid kind")
            require(record["attempt"] == 0, record, "InvalidKind must not own an attempt")
            state_matches(record, "UNKNOWN")
            why(record, "invalid signal kind")

        elif outcome in ("ResetBegan", "ResetCancelledPending"):
            require(kind == 1, record, outcome + " must be kind 1")
            require(reset_depth == 0, record, "nested reset is not supported")
            cancelled_id = 0
            if active_id in attempts and attempts[active_id]["state"] in PENDING_STATES:
                attempts[active_id]["state"] = "CANCELLED"
                cancelled_id = active_id
                cancelled_count += 1
            if active_id is not None and active_id != cancelled_id:
                active_id = None
            if cancelled_id:
                active_id = None
            reset_depth += 1
            reset_seqs.append(seq)
            if cancelled_id:
                require(outcome == "ResetCancelledPending" and record["attempt"] == cancelled_id,
                        record, "reset should report ResetCancelledPending for attempt %d" %
                        cancelled_id)
                state_matches(record, "CANCELLED")
            else:
                require(outcome == "ResetBegan" and record["attempt"] == 0,
                        record, "reset without pending must report ResetBegan/attempt 0")
                state_matches(record, "NONE")

        elif outcome == "ResetCompleted":
            require(kind == 2, record, "ResetCompleted must be kind 2")
            require(reset_depth > 0, record, "ResetCompleted without ResetBegan")
            require(record["attempt"] == 0, record, "ResetCompleted must have attempt 0")
            state_matches(record, "NONE")
            reset_depth = max(0, reset_depth - 1)

        elif outcome == "DayEdgeAfterCompletion":
            require(kind == 6, record, "DayEdgeAfterCompletion must be kind 6")
            require(record["tid"] == main_tid, record, "day edge is not on main thread")
            attempt = known_attempt(record)
            if attempt is not None:
                require(attempt["id"] == active_id and attempt["state"] == "COMPLETED",
                        record, "day edge after completion is not attached to completed attempt")
                state_matches(record, "COMPLETED")
                day_completion_seqs.append(seq)

        elif outcome == "DayEdgeCannotComplete":
            require(kind == 6, record, "DayEdgeCannotComplete must be kind 6")
            attempt = known_attempt(record)
            if attempt is not None:
                require(attempt["id"] == active_id and attempt["state"] in PENDING_STATES,
                        record, "day-edge refusal is not attached to active pending attempt")
                state_matches(record, attempt["state"])

        elif outcome == "DayEdgeNoAttempt":
            require(kind == 6, record, "DayEdgeNoAttempt must be kind 6")
            require(active_id is None and record["attempt"] == 0, record,
                    "DayEdgeNoAttempt while an attempt is active")
            state_matches(record, "NONE")

        elif outcome == "DayEdgeWrongThread":
            require(kind == 6, record, "DayEdgeWrongThread must be kind 6")
            attempt = known_attempt(record)
            if attempt is not None:
                require(attempt["state"] == "COMPLETED", record,
                        "DayEdgeWrongThread for non-completed attempt")
                state_matches(record, "COMPLETED")
            why(record, "day edge observed on wrong thread")

        else:
            # Unknown outcome was already reported above. Freeze safe defaults.
            pass

    if reset_depth != 0:
        reasons.append("unterminated reset: resetDepth=%d" % reset_depth)

    if len(accepted_ids) != len(set(accepted_ids)):
        reasons.append("the same attempt was accepted more than once")

    heartbeat = latest_heartbeat(trace["heartbeats"])
    if heartbeat is None:
        reasons.append("missing H heartbeat")
    else:
        if heartbeat["mainTid"] != main_tid:
            reasons.append("heartbeat mainTid %d != header %d" %
                           (heartbeat["mainTid"], main_tid))
        for key, label in (
                ("dropped", "ring overflow"),
                ("logDropped", "trace record buffer overflow"),
                ("identityExhausted", "identity key space exhausted"),
                ("readErrors", "reader errors"),
                ("writeErrors", "trace writer errors"),
                ("bridgeRefusals", "bridge binding/refusal errors"),
                ("recordFaults", "target bridge record faults"),
                ("duplicateCreations", "duplicate creation observations"),
                ("wrongThreadAdvances", "wrong-thread advances"),
                ("staleAdvances", "stale attempt advances"),
                ("unknownTransitions", "unknown transitions")):
            if heartbeat[key] > 0:
                reasons.append("%s: %s=%d" % (label, key, heartbeat[key]))
        if heartbeat["identityCount"] > 255:
            reasons.append("identity table oversized: identityCount=%d" %
                           heartbeat["identityCount"])
        expected_counters = {
            "attempts": created_count,
            "accepted": len(accepted_ids),
            "cancelled": cancelled_count,
            "superseded": superseded_count,
        }
        for key, expected in expected_counters.items():
            if heartbeat[key] != expected:
                reasons.append("heartbeat %s=%d disagrees with trace-derived %d" %
                               (key, heartbeat[key], expected))

    # World snapshots are separate evidence and must be tied to the accepted completion.
    accepted_by_seq = {row["seq"]: row for row in accepted_rows}
    seen_phases = set()
    for snapshot in world:
        if snapshot["phase"] not in ("after_completion", "after_day"):
            reasons.append("line %d: unknown world snapshot phase %r" %
                           (snapshot["line"], snapshot["phase"]))
            continue
        if snapshot["phase"] in seen_phases:
            reasons.append("line %d: duplicate world snapshot phase %s" %
                           (snapshot["line"], snapshot["phase"]))
        seen_phases.add(snapshot["phase"])
        if snapshot["tid"] != main_tid:
            reasons.append("line %d: world snapshot mainTid mismatch" % snapshot["line"])
        if snapshot.get("currentTid", 0) <= 0:
            reasons.append("line %d: world snapshot currentTid is not positive" %
                           snapshot["line"])
        completion = accepted_by_seq.get(snapshot["seq"])
        if completion is None:
            reasons.append("line %d: world snapshot seq %d has no accepted completion" %
                           (snapshot["line"], snapshot["seq"]))
        else:
            if snapshot["attempt"] != completion["attempt"]:
                reasons.append("line %d: world snapshot attempt differs from completion" %
                               snapshot["line"])
            if snapshot["mode"] != 3 or snapshot["loaded"] != 1:
                reasons.append("line %d: world snapshot is not mode3/loaded1" %
                               snapshot["line"])
        if snapshot["player"] not in (0, 1) or snapshot["location"] not in (0, 1):
            reasons.append("line %d: world presence flags must be 0/1" % snapshot["line"])
        if snapshot["loaded"] not in (0, 1):
            reasons.append("line %d: world loaded flag must be 0/1" % snapshot["line"])

    # Scenario matrix, evaluated against the transition-derived state (not just strings).
    if scenario == "S1":
        for name in ("AttemptCreated", "AttemptCreatedDuringReset", "EntryMatchesPending",
                     "CompletionAccepted", "ResetBegan", "ResetCancelledPending"):
            if outcomes[name]:
                reasons.append("S1 title idle contains %s" % name)
    elif scenario == "S2":
        if outcomes["AttemptCreated"] != 1:
            reasons.append("S2 expected 1 attempt, got %d" % outcomes["AttemptCreated"])
        if outcomes["EntryMatchesPending"] != 1:
            reasons.append("S2 expected 1 matching entry, got %d" %
                           outcomes["EntryMatchesPending"])
        if outcomes["CompletionAccepted"] != 1 or len(accepted_ids) != 1:
            reasons.append("S2 expected 1 completion, got %d (accepted ids=%s)" %
                           (outcomes["CompletionAccepted"], accepted_ids))
        for name in ("ForeignAttempt", "DuplicateCompletion", "AdvanceWithoutPending",
                     "WrongThreadAdvance", "StaleEpochAdvance", "DuplicateCreation",
                     "AttemptCreatedDuringReset", "AttemptIdentityExhausted"):
            if outcomes[name]:
                reasons.append("S2 has forbidden %s" % name)
        if active_id is None or attempts.get(active_id, {}).get("state") != "COMPLETED":
            reasons.append("S2 did not end with its active attempt COMPLETED")
        if "after_completion" not in seen_phases:
            warnings.append("S2 has no after_completion world snapshot")
        else:
            snap = next(w for w in world if w["phase"] == "after_completion")
            if snap["player"] != 1 or snap["location"] != 1:
                warnings.append("after_completion world snapshot has null player/location")
            if snap["year"] < 1 or snap["season"] < 0 or snap["day"] < 1:
                warnings.append("after_completion world snapshot has invalid date")
    elif scenario == "S3":
        if outcomes["AttemptCreated"] != 1:
            reasons.append("S3 expected the original attempt only, got %d attempts" %
                           outcomes["AttemptCreated"])
        if outcomes["CompletionAccepted"] != 1:
            reasons.append("S3 completion count changed: %d" % outcomes["CompletionAccepted"])
        if outcomes["DayEdgeAfterCompletion"] < 1:
            reasons.append("S3 has no day edge after completion")
        if "after_day" not in seen_phases:
            warnings.append("S3 has no after_day world snapshot")
        else:
            snap = next(w for w in world if w["phase"] == "after_day")
            if snap["player"] != 1 or snap["location"] != 1:
                warnings.append("after_day world snapshot has null player/location")
    elif scenario == "S4":
        if not reset_seqs or not any(r["outcome"] == "ResetCompleted" for r in records):
            reasons.append("S4 reset entry/exit missing")
        if accepted_rows and reset_seqs and max(reset_seqs) < max(accepted_rows, key=lambda r: r["seq"])["seq"]:
            reasons.append("S4 has no reset after its last completion")
        if active_id is not None and attempts.get(active_id, {}).get("state") in PENDING_STATES:
            reasons.append("S4 ended with a pending attempt")
    elif scenario == "S5":
        if outcomes["AttemptCreated"] != 2:
            reasons.append("S5 expected 2 attempts, got %d" % outcomes["AttemptCreated"])
        if outcomes["CompletionAccepted"] != 2 or len(set(accepted_ids)) != 2:
            reasons.append("S5 expected 2 distinct completions, got %d ids=%s" %
                           (outcomes["CompletionAccepted"], accepted_ids))
        for name in ("ForeignAttempt", "DuplicateCompletion"):
            if outcomes[name]:
                reasons.append("S5 has %s" % name)
    elif scenario == "S6":
        if outcomes["CompletionAccepted"]:
            reasons.append("S6 completion after cancellation")
        if outcomes["Cancelled"] < 1 and outcomes["ResetCancelledPending"] < 1:
            reasons.append("S6 no cancellation/reset signal")
        if active_id is not None and attempts.get(active_id, {}).get("state") in PENDING_STATES:
            reasons.append("S6 ended with pending attempt")
    elif scenario == "S7":
        if outcomes["CompletionAccepted"]:
            reasons.append("S7 saw a completion without an observed advance")
        for name in ("InProgress", "LoadFailed", "Cancelled", "CompletionAccepted"):
            if outcomes[name]:
                warnings.append("S7 saw non-mode7 lifecycle signal %s" % name)
        status = "FAIL" if reasons else "INCONCLUSIVE"
        return {
            "status": status,
            "schema": 2,
            "reasons": reasons,
            "warnings": warnings + ["S7 is observational: no Advance is not proof of mode 7"],
            "counts": dict(outcomes),
            "header": header,
            "records": len(records),
            "world": world,
            "latest": heartbeat,
            "attempts": len(attempts),
            "accepted_ids": accepted_ids,
        }
    elif scenario != "generic":
        reasons.append("unknown scenario %r" % scenario)

    return {
        "status": "FAIL" if reasons else "PASS",
        "schema": 2,
        "reasons": reasons,
        "warnings": warnings,
        "counts": dict(outcomes),
        "header": header,
        "records": len(records),
        "world": world,
        "latest": heartbeat,
        "attempts": len(attempts),
        "accepted_ids": accepted_ids,
    }


def validate(trace, scenario):
    return validate_v2(trace, scenario) if trace.get("schema") == "2" else validate_v1(trace, scenario)


# ---------------------------------------------------------------- self-test

def legacy_trace_text(records, ticks=600, dropped=0, identity_exhausted=0,
                      read_errors=0, write_errors=0, bridge_refusals=0, main_tid=1):
    lines = [
        "P22TRACE|schema=1|mainTid=%d|loaderTid=%d|firstTickTid=%d|attempts=0|accepted=0|"
        "cancelled=0|superseded=0" % (main_tid, main_tid, main_tid),
        "H|%d|%d|0|0|0|0|%d|0|%d|%d|%d|%d" %
        (ticks, main_tid, dropped, identity_exhausted, read_errors, write_errors,
         bridge_refusals),
    ]
    for seq, kind, attempt, mode, moved, loaded, outcome, refusal, identity in records:
        lines.append("R|%d|%d|%d|1|1|%d|%d|%d|%d|%d|%s|%s" %
                     (seq, kind, attempt, main_tid, identity, mode, int(moved),
                      int(loaded), outcome, refusal))
    return "\n".join(lines) + "\n"


def rec2(seq, kind, attempt, identity, mode, moved, loaded, outcome, refusal, state,
         epoch=0, tid=1):
    return (seq, kind, attempt, epoch, tid, identity, mode, int(bool(moved)),
            int(bool(loaded)), outcome, refusal, state)


def v2_trace_text(records, ticks=600, dropped=0, log_dropped=0, identity_exhausted=0,
                  read_errors=0, write_errors=0, bridge_refusals=0, record_faults=0,
                  duplicate_creations=0, wrong_thread=0, stale=0, failed=0,
                  unknown_transitions=0, main_tid=1, world=None, header_attempts=None,
                  header_accepted=None, header_cancelled=None, header_superseded=None,
                  heartbeat_overrides=None):
    outcomes = Counter(item[9] for item in records)
    attempts = outcomes["AttemptCreated"] + outcomes["AttemptCreatedDuringReset"]
    accepted = outcomes["CompletionAccepted"]
    cancelled = outcomes["ResetCancelledPending"] + outcomes["Cancelled"]
    if header_attempts is None:
        header_attempts = attempts
    if header_accepted is None:
        header_accepted = accepted
    if header_cancelled is None:
        header_cancelled = cancelled
    if header_superseded is None:
        header_superseded = 0
    lines = [
        "P22TRACE|schema=2|mainTid=%d|loaderTid=%d|firstTickTid=%d|attempts=%d|accepted=%d|"
        "cancelled=%d|superseded=%d" %
        (main_tid, main_tid, main_tid, header_attempts, header_accepted,
         header_cancelled, header_superseded),
    ]
    for seq, kind, attempt, epoch, tid, identity, mode, moved, loaded, outcome, refusal, state in records:
        lines.append("R|%d|%d|%d|%d|%d|%d|%d|%d|%d|%d|%s|%s|%s" %
                     (seq, kind, attempt, epoch, tid, main_tid, identity, mode,
                      moved, loaded, outcome, refusal, state))
    if world:
        lines.extend(world)
    h = {
        "ticks": ticks, "mainTid": main_tid, "attempts": header_attempts,
        "accepted": header_accepted, "cancelled": header_cancelled,
        "superseded": header_superseded, "dropped": dropped,
        "identityCount": max((item[5] for item in records), default=0),
        "identityExhausted": identity_exhausted, "readErrors": read_errors,
        "writeErrors": write_errors, "bridgeRefusals": bridge_refusals,
        "logDropped": log_dropped, "recordFaults": record_faults,
        "duplicateCreations": duplicate_creations, "wrongThreadAdvances": wrong_thread,
        "staleAdvances": stale, "failedAttempts": failed,
        "unknownTransitions": unknown_transitions,
    }
    if heartbeat_overrides:
        h.update(heartbeat_overrides)
    lines.append("H|" + "|".join(str(h[key]) for key in HEARTBEAT_V2_FIELDS))
    return "\n".join(lines) + "\n"


def run_self_test():
    cases = []

    def with_temp(text, callback):
        with tempfile.NamedTemporaryFile("w", suffix=".txt", delete=False, encoding="utf-8") as f:
            f.write(text)
            path = f.name
        try:
            return callback(path)
        finally:
            Path(path).unlink(missing_ok=True)

    def expect_legacy(name, text, scenario, status):
        result = with_temp(text, lambda p: validate(parse_trace(p), scenario))
        ok = result["status"] == status
        cases.append((name, ok, "%s (expected %s)" % (result["status"], status)))
        if not ok:
            print("  reasons: " + "; ".join(result["reasons"]))

    def expect2(name, text, scenario, status):
        result = with_temp(text, lambda p: validate(parse_trace(p), scenario))
        ok = result["status"] == status
        cases.append((name, ok, "%s (expected %s)" % (result["status"], status)))
        if not ok:
            print("  reasons: " + "; ".join(result["reasons"]))
        return result

    # Legacy schema-1 compatibility: the original 11 checks remain unchanged.
    legacy_base = [
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 3, 1, 6, False, True, "EntryMatchesPending", "", 11),
        (2, 5, 1, 3, True, True, "CompletionAccepted", "", 11),
    ]
    expect_legacy("legacy S1 title idle", legacy_trace_text([]), "S1", "PASS")
    expect_legacy("legacy S2 one load", legacy_trace_text(legacy_base), "S2", "PASS")
    expect_legacy("legacy S3 cross-day", legacy_trace_text(
        legacy_base + [(3, 6, 1, 3, False, True, "DayEdgeAfterCompletion", "", 11)]),
        "S3", "PASS")
    expect_legacy("legacy S4 reset", legacy_trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 1, 1, 63, False, False, "ResetCancelledPending", "", 11),
        (2, 2, 0, 63, False, False, "ResetCompleted", "", 0),
        (3, 5, 0, 3, True, True, "AdvanceWithoutPending", "NoPendingAttempt", 11),
    ]), "S4", "PASS")
    expect_legacy("legacy S5 reload twice", legacy_trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 5, 1, 3, True, True, "CompletionAccepted", "", 11),
        (2, 4, 2, 6, False, False, "AttemptCreated", "", 12),
        (3, 5, 2, 3, True, True, "CompletionAccepted", "", 12),
    ]), "S5", "PASS")
    expect_legacy("legacy S6 cancel", legacy_trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 5, 1, 0, True, False, "Cancelled", "TitleMode", 11),
    ]), "S6", "PASS")
    expect_legacy("legacy S7 blind spot", legacy_trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
    ]), "S7", "INCONCLUSIVE")
    expect_legacy("legacy sequence gap rejected", legacy_trace_text(
        [legacy_base[0], (2, 3, 1, 6, False, True, "EntryMatchesPending", "", 11)]),
        "S2", "FAIL")
    expect_legacy("legacy completion shape rejected", legacy_trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 5, 1, 6, True, True, "CompletionAccepted", "", 11),
    ]), "S2", "FAIL")
    expect_legacy("legacy missing mainTid rejected", legacy_trace_text(
        legacy_base, main_tid=0), "S1", "FAIL")
    legacy_world = legacy_trace_text(legacy_base) + \
        "W|after_completion|2|1|3|1|1|1|1|0|1|1\n"
    world_result = with_temp(legacy_world, lambda p: validate(parse_trace(p), "S2"))
    cases.append(("legacy S2 world snapshot parsed",
                  world_result["status"] == "PASS" and len(world_result["world"]) == 1 and
                  world_result["world"][0]["player"] == 1,
                  "%s, world=%d" % (world_result["status"], len(world_result["world"]))))

    # The real D2 S2 bug shape remains a legacy FAIL: loadedGame was packed as moved.
    d2_bug = legacy_trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 1),
        (1, 3, 0, 6, True, False, "NewGameEntry", "NotLoadAttempt", 1),
        (2, 5, 1, 3, True, True, "CompletionAccepted", "", 1),
    ])
    expect_legacy("legacy D2 wrong packed entry remains FAIL", d2_bug, "S2", "FAIL")

    # Schema-2 positive S1-S7 cases.
    s2 = [
        rec2(0, 4, 1, 11, 6, False, False, "AttemptCreated", "", "REGISTERED", epoch=1),
        rec2(1, 3, 1, 11, 6, False, True, "EntryMatchesPending", "", "REGISTERED",
             epoch=1, tid=14),
        rec2(2, 5, 1, 11, 6, True, False, "InProgress", "", "ADVANCING", epoch=1),
        rec2(3, 5, 1, 11, 3, True, True, "CompletionAccepted", "", "COMPLETED", epoch=1),
    ]
    s2_world = [
        "W|after_completion|3|1|3|1|1|1|1|0|2|1|1",
    ]
    s3 = s2 + [
        rec2(4, 6, 1, 11, 3, False, True, "DayEdgeAfterCompletion", "", "COMPLETED", epoch=1),
    ]
    s3_world = s2_world + ["W|after_day|3|1|3|1|1|1|1|0|2|1|1"]
    s4 = [
        rec2(0, 4, 1, 41, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(1, 1, 1, 41, 63, False, False, "ResetCancelledPending", "", "CANCELLED",
             epoch=1),
        rec2(2, 2, 0, 0, 63, False, False, "ResetCompleted", "", "NONE", epoch=1),
        rec2(3, 5, 1, 41, 3, True, True, "AdvanceWithoutPending", "NoPendingAttempt",
             "CANCELLED", epoch=1),
    ]
    s5 = [
        rec2(0, 4, 1, 51, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(1, 5, 1, 51, 3, True, True, "CompletionAccepted", "", "COMPLETED"),
        rec2(2, 4, 2, 52, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(3, 5, 2, 52, 3, True, True, "CompletionAccepted", "", "COMPLETED"),
    ]
    s6 = [
        rec2(0, 4, 1, 61, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(1, 5, 1, 61, 0, True, False, "Cancelled", "TitleMode", "CANCELLED"),
    ]
    s7 = [
        rec2(0, 4, 1, 71, 6, False, False, "AttemptCreated", "", "REGISTERED"),
    ]
    expect2("schema2 S1 title idle", v2_trace_text([]), "S1", "PASS")
    expect2("schema2 S2 one load", v2_trace_text(s2, world=s2_world), "S2", "PASS")
    expect2("schema2 S3 cross-day", v2_trace_text(s3, world=s3_world), "S3", "PASS")
    expect2("schema2 S4 reset cancels pending", v2_trace_text(s4), "S4", "PASS")
    result_s5 = expect2("schema2 S5 reload twice", v2_trace_text(s5), "S5", "PASS")
    cases.append(("schema2 S5 completions map to distinct attempts",
                  result_s5["accepted_ids"] == [1, 2], str(result_s5["accepted_ids"])))
    expect2("schema2 S6 cancel", v2_trace_text(s6), "S6", "PASS")
    expect2("schema2 S7 blind spot", v2_trace_text(s7), "S7", "INCONCLUSIVE")

    # World snapshot schema-2 parse and currentTid.
    world_result = with_temp(v2_trace_text(s2, world=s2_world),
                             lambda p: validate(parse_trace(p), "S2"))
    cases.append(("schema2 S2 world snapshot currentTid parsed",
                  world_result["status"] == "PASS" and len(world_result["world"]) == 1 and
                  world_result["world"][0]["currentTid"] == 1 and
                  world_result["world"][0]["player"] == 1,
                  "%s, world=%d" % (world_result["status"], len(world_result["world"]))))
    expect2("schema2 world currentTid=0 rejected",
            v2_trace_text(s2, world=["W|after_completion|3|1|3|1|1|1|1|0|2|1|0"]),
            "S2", "FAIL")

    # Missing/gap/duplicate records.
    expect2("schema2 sequence gap rejected",
            v2_trace_text([s2[0], rec2(2, 3, 1, 11, 6, False, True,
                                       "EntryMatchesPending", "", "REGISTERED", epoch=1),
                           s2[2], s2[3]]), "S2", "FAIL")
    expect2("schema2 duplicate sequence rejected",
            v2_trace_text([s2[0], s2[1], s2[2], rec2(3, 5, 1, 11, 3, True, True,
                                                     "CompletionAccepted", "", "COMPLETED", epoch=1),
                           rec2(3, 6, 1, 11, 3, False, True, "DayEdgeAfterCompletion", "",
                                "COMPLETED", epoch=1)]), "S2", "FAIL")
    expect2("schema2 missing entry rejected", v2_trace_text([s2[0], s2[2], s2[3]]), "S2", "FAIL")
    expect2("schema2 missing completion rejected", v2_trace_text(s2[:3]), "S2", "FAIL")
    expect2("schema2 missing ResetCompleted rejected", v2_trace_text(s4[:2]), "S4", "FAIL")
    expect2("schema2 missing header rejected", "\n".join(v2_trace_text(s2).splitlines()[1:]),
            "S2", "FAIL")
    expect2("schema2 missing heartbeat rejected", "\n".join(v2_trace_text(s2).splitlines()[:-1]),
            "S2", "FAIL")

    # Overflow/fault counters must invalidate PASS.
    expect2("schema2 ring dropped rejected", v2_trace_text(s2, dropped=1), "S2", "FAIL")
    expect2("schema2 record buffer overflow rejected", v2_trace_text(s2, log_dropped=1), "S2", "FAIL")
    expect2("schema2 identity exhaustion rejected",
            v2_trace_text(s2, identity_exhausted=1), "S2", "FAIL")
    expect2("schema2 reader errors rejected", v2_trace_text(s2, read_errors=1), "S2", "FAIL")
    expect2("schema2 writer errors rejected", v2_trace_text(s2, write_errors=1), "S2", "FAIL")
    expect2("schema2 bridge refusal rejected", v2_trace_text(s2, bridge_refusals=1), "S2", "FAIL")
    expect2("schema2 target record fault rejected", v2_trace_text(s2, record_faults=1), "S2", "FAIL")

    # Duplicate/unknown/error-path traces.
    duplicate = s2 + [
        rec2(4, 5, 1, 11, 3, True, True, "CompletionAccepted", "", "COMPLETED", epoch=1),
    ]
    expect2("schema2 second CompletionAccepted rejected", v2_trace_text(duplicate), "S2", "FAIL")
    duplicate_label = s2[:3] + [
        rec2(3, 5, 1, 11, 3, True, True, "CompletionAccepted", "", "COMPLETED", epoch=1),
        rec2(4, 5, 1, 11, 3, True, True, "DuplicateCompletion",
             "CompletionAlreadyAccepted", "COMPLETED", epoch=1),
    ]
    expect2("schema2 DuplicateCompletion rejected", v2_trace_text(duplicate_label), "S2", "FAIL")
    expect2("schema2 wrong-thread completion rejected",
            v2_trace_text([s2[0], s2[1], s2[2], rec2(3, 5, 1, 11, 3, True, True,
                                                       "CompletionAccepted", "", "COMPLETED",
                                                       epoch=1, tid=2)]), "S2", "FAIL")
    unknown_state = s2[:3] + [
        rec2(3, 5, 1, 11, 3, True, True, "CompletionAccepted", "", "BOGUS", epoch=1),
    ]
    expect2("schema2 unknown state rejected", v2_trace_text(unknown_state), "S2", "FAIL")
    unknown_outcome = s2 + [
        rec2(4, 6, 1, 11, 3, False, True, "MadeUpSuccess", "", "COMPLETED", epoch=1),
    ]
    expect2("schema2 unknown outcome rejected", v2_trace_text(unknown_outcome), "S2", "FAIL")

    # Stale attempt late and cross-epoch misassociation.
    stale = [
        rec2(0, 4, 1, 201, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(1, 4, 2, 202, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(2, 5, 1, 201, 3, True, True, "ForeignAttempt", "AttemptSuperseded",
             "SUPERSEDED"),
        rec2(3, 5, 2, 202, 3, True, True, "CompletionAccepted", "", "COMPLETED"),
    ]
    stale_result = expect2("schema2 stale A late cannot complete B (anomaly FAIL)",
                           v2_trace_text(stale), "generic", "FAIL")
    cases.append(("schema2 stale trace accepted only attempt 2",
                  stale_result.get("accepted_ids") == [2], str(stale_result.get("accepted_ids"))))
    stealing = [
        rec2(0, 4, 1, 211, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(1, 4, 2, 212, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(2, 5, 1, 211, 3, True, True, "CompletionAccepted", "", "COMPLETED"),
    ]
    expect2("schema2 stale A falsely claiming completion rejected",
            v2_trace_text(stealing), "S2", "FAIL")
    cross_epoch = [
        rec2(0, 4, 1, 221, 6, False, False, "AttemptCreated", "", "REGISTERED", epoch=5),
        rec2(1, 5, 1, 221, 3, True, True, "CompletionAccepted", "", "COMPLETED", epoch=6),
    ]
    expect2("schema2 cross-epoch completion rejected", v2_trace_text(cross_epoch), "S2", "FAIL")
    entry_epoch = [
        rec2(0, 4, 1, 222, 6, False, False, "AttemptCreated", "", "REGISTERED", epoch=5),
        rec2(1, 3, 1, 222, 6, False, True, "EntryMatchesPending", "", "REGISTERED", epoch=6),
    ]
    expect2("schema2 cross-epoch entry match rejected", v2_trace_text(entry_epoch), "generic", "FAIL")
    expect2("schema2 unknown signal kind rejected",
            v2_trace_text([s2[0], rec2(1, 9, 0, 0, 6, False, False, "InvalidKind",
                                      "UnknownSignalKind", "UNKNOWN")]),
            "generic", "FAIL")
    expect2("schema2 duplicate creation rejected",
            v2_trace_text([s2[0], rec2(1, 4, 1, 11, 6, False, False, "DuplicateCreation",
                                      "IdentityAlreadyRegistered", "REGISTERED")]),
            "generic", "FAIL")
    expect2("schema2 heartbeat/header counter mismatch rejected",
            v2_trace_text(s2, heartbeat_overrides={"accepted": 2}), "S2", "FAIL")
    expect2("schema2 header mainTid=0 rejected", v2_trace_text(s2, main_tid=0), "S1", "FAIL")

    # Fail-closed error/unknown states are structurally recognized but cannot be acceptance PASS.
    failed_reload = [
        rec2(0, 4, 1, 231, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(1, 5, 1, 231, 9, False, False, "LoadFailed", "SelectGameMode", "FAILED"),
        rec2(2, 4, 2, 232, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(3, 5, 2, 232, 3, True, True, "CompletionAccepted", "", "COMPLETED"),
    ]
    expect2("schema2 failed attempt then reload accepted",
            v2_trace_text(failed_reload, failed=1), "generic", "PASS")
    unknown_path = [
        rec2(0, 4, 1, 241, 6, False, False, "AttemptCreated", "", "REGISTERED"),
        rec2(1, 5, 1, 241, 7, True, True, "UnknownAdvanceMode",
             "UnexpectedAdvanceMode", "UNKNOWN"),
    ]
    expect2("schema2 unknown advance path never succeeds",
            v2_trace_text(unknown_path, unknown_transitions=1), "generic", "FAIL")

    passed = sum(1 for _, ok, _ in cases if ok)
    for name, ok, detail in cases:
        print(("PASS " if ok else "FAIL ") + name + "  " + detail)
    print("\n%d checks, %d passed, %d failed" % (len(cases), passed, len(cases) - passed))
    return 0 if passed == len(cases) else 1


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--trace")
    ap.add_argument("--scenario", choices=SCENARIOS, default="generic")
    ap.add_argument("--json-out")
    ap.add_argument("--self-test", action="store_true")
    args = ap.parse_args(argv)

    if args.self_test:
        return run_self_test()
    if not args.trace:
        ap.error("--trace is required unless --self-test is used")

    trace = parse_trace(args.trace)
    result = validate(trace, args.scenario)
    if args.json_out:
        Path(args.json_out).write_text(json.dumps(result, indent=2, ensure_ascii=False),
                                       encoding="utf-8")
    print("scenario : " + args.scenario)
    print("status   : " + result["status"])
    print("records  : " + str(result["records"]))
    print("header   : " + json.dumps(result["header"], ensure_ascii=False))
    print("counts   : " + json.dumps(result["counts"], ensure_ascii=False))
    for reason in result["reasons"]:
        print("FAIL " + reason)
    for warning in result["warnings"]:
        print("WARN " + warning)
    if args.json_out:
        print("report   : " + args.json_out)
    return 0 if result["status"] == "PASS" else (2 if result["status"] == "INCONCLUSIVE" else 1)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
