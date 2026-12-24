#!/usr/bin/env python3
"""Validate a Phase 2.2-A device trace against the S1-S7 acceptance matrix.

The device-side reader writes a small, anonymous text trace:

    P22TRACE|schema=1|mainTid=...|loaderTid=...|firstTickTid=...|attempts=...
    H|ticks|mainTid|attempts|accepted|cancelled|superseded|dropped|identityCount|...
    R|seq|kind|attempt|epoch|tid|mainTid|identity|mode|moved|loaded|outcome|refusal

This tool is deliberately strict: a trace with a sequence gap, an unknown outcome,
a missing main-thread reference, a dropped ring entry or a completion that is not
``kind=5, mode=3, moved=1, loaded=1`` fails closed. It never contacts a device and
never reads a save file. ``--self-test`` exercises the validator with synthetic
traces, so it runs in CI without an APK or device.
"""

import argparse
import json
import sys
import tempfile
from collections import Counter
from pathlib import Path

SCENARIOS = ("S1", "S2", "S3", "S4", "S5", "S6", "S7", "generic")
KNOWN_OUTCOMES = {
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


class TraceError(Exception):
    pass


def parse_int(value, name, minimum=None):
    try:
        number = int(value)
    except ValueError:
        raise TraceError("%s is not an integer: %r" % (name, value))
    if minimum is not None and number < minimum:
        raise TraceError("%s is below %d: %d" % (name, minimum, number))
    return number


def parse_trace(path):
    header = None
    heartbeats = []
    records = []
    world = []
    errors = []
    text = Path(path).read_text(encoding="utf-8")
    for line_number, raw in enumerate(text.splitlines(), 1):
        line = raw.strip().lstrip("\ufeff")
        if not line:
            continue
        parts = line.split("|")
        tag = parts[0]
        if tag == "P22TRACE":
            if header is not None:
                errors.append("line %d: duplicate header" % line_number)
                continue
            fields = {}
            for item in parts[1:]:
                if "=" not in item:
                    errors.append("line %d: header field is not key=value: %r" % (line_number, item))
                    continue
                key, value = item.split("=", 1)
                fields[key] = value
            header = fields
        elif tag == "H":
            if len(parts) != 13:
                errors.append("line %d: H line has %d fields, expected 13" % (line_number, len(parts)))
                continue
            try:
                heartbeats.append({
                    "ticks": parse_int(parts[1], "ticks", 0),
                    "mainTid": parse_int(parts[2], "mainTid", 0),
                    "attempts": parse_int(parts[3], "attempts", 0),
                    "accepted": parse_int(parts[4], "accepted", 0),
                    "cancelled": parse_int(parts[5], "cancelled", 0),
                    "superseded": parse_int(parts[6], "superseded", 0),
                    "dropped": parse_int(parts[7], "dropped", 0),
                    "identityCount": parse_int(parts[8], "identityCount", 0),
                    "identityExhausted": parse_int(parts[9], "identityExhausted", 0),
                    "readErrors": parse_int(parts[10], "readErrors", 0),
                    "writeErrors": parse_int(parts[11], "writeErrors", 0),
                    "bridgeRefusals": parse_int(parts[12], "bridgeRefusals", 0),
                })
            except TraceError as exc:
                errors.append("line %d: %s" % (line_number, exc))
        elif tag == "R":
            if len(parts) != 13:
                errors.append("line %d: R line has %d fields, expected 13" % (line_number, len(parts)))
                continue
            try:
                moved = parse_int(parts[9], "moved", 0)
                loaded = parse_int(parts[10], "loaded", 0)
                if moved not in (0, 1) or loaded not in (0, 1):
                    raise TraceError("moved/loaded must be 0 or 1")
                records.append({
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
                })
            except TraceError as exc:
                errors.append("line %d: %s" % (line_number, exc))
        elif tag == "W":
            if len(parts) != 12:
                errors.append("line %d: W line has %d fields, expected 12" % (line_number, len(parts)))
                continue
            try:
                world.append({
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
                })
            except TraceError as exc:
                errors.append("line %d: %s" % (line_number, exc))
        else:
            errors.append("line %d: unknown line tag %r" % (line_number, tag))

    return {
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


def validate(trace, scenario):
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
        if outcome not in KNOWN_OUTCOMES:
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
        "reasons": reasons,
        "warnings": warnings,
        "counts": dict(outcomes),
        "kinds": dict(kinds),
        "header": header,
        "records": len(records),
        "world": world,
        "latest": heartbeat,
    }


# ---------------------------------------------------------------- self-test

def trace_text(records, ticks=600, dropped=0, identity_exhausted=0,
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


def run_self_test():
    cases = []
    base = [
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 3, 1, 6, False, True, "EntryMatchesPending", "", 11),
        (2, 5, 1, 3, True, True, "CompletionAccepted", "", 11),
    ]
    s1 = trace_text([])
    s2 = trace_text(base)
    s3 = trace_text(base + [(3, 6, 1, 3, False, True, "DayEdgeAfterCompletion", "", 11)])
    s4 = trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 1, 1, 63, False, False, "ResetCancelledPending", "", 11),
        (2, 2, 0, 63, False, False, "ResetCompleted", "", 0),
        (3, 5, 0, 3, True, True, "AdvanceWithoutPending", "NoPendingAttempt", 11),
    ])
    s5 = trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 5, 1, 3, True, True, "CompletionAccepted", "", 11),
        (2, 4, 2, 6, False, False, "AttemptCreated", "", 12),
        (3, 5, 2, 3, True, True, "CompletionAccepted", "", 12),
    ])
    s6 = trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 5, 1, 0, True, False, "Cancelled", "TitleMode", 11),
    ])
    s7 = trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
    ])
    gap = trace_text([base[0], (2, 3, 1, 6, False, True, "EntryMatchesPending", "", 11)])
    wrong_shape = trace_text([
        (0, 4, 1, 6, False, False, "AttemptCreated", "", 11),
        (1, 5, 1, 6, True, True, "CompletionAccepted", "", 11),
    ])
    no_main = trace_text(base, main_tid=0)

    def expect(name, text, scenario, status):
        with tempfile.NamedTemporaryFile("w", suffix=".txt", delete=False, encoding="utf-8") as f:
            f.write(text)
            path = f.name
        try:
            result = validate(parse_trace(path), scenario)
        finally:
            Path(path).unlink(missing_ok=True)
        ok = result["status"] == status
        cases.append((name, ok, "%s (expected %s)" % (result["status"], status)))
        if not ok:
            print("  reasons: " + "; ".join(result["reasons"]))

    expect("S1 title idle", s1, "S1", "PASS")
    expect("S2 one load", s2, "S2", "PASS")
    expect("S3 cross-day", s3, "S3", "PASS")
    expect("S4 reset", s4, "S4", "PASS")
    expect("S5 reload twice", s5, "S5", "PASS")
    expect("S6 cancel", s6, "S6", "PASS")
    expect("S7 blind spot", s7, "S7", "INCONCLUSIVE")
    expect("sequence gap rejected", gap, "S2", "FAIL")
    expect("completion shape rejected", wrong_shape, "S2", "FAIL")
    expect("missing mainTid rejected", no_main, "S1", "FAIL")

    s2_world = s2 + "W|after_completion|2|1|3|1|1|1|1|0|1|1\n"
    with tempfile.NamedTemporaryFile("w", suffix=".txt", delete=False, encoding="utf-8") as f:
        f.write(s2_world)
        path = f.name
    try:
        result = validate(parse_trace(path), "S2")
    finally:
        Path(path).unlink(missing_ok=True)
    world_ok = (result["status"] == "PASS" and len(result["world"]) == 1 and
                result["world"][0]["phase"] == "after_completion" and
                result["world"][0]["player"] == 1 and result["world"][0]["location"] == 1)
    cases.append(("S2 world snapshot parsed", world_ok,
                  "%s, world=%d" % (result["status"], len(result["world"]))))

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
