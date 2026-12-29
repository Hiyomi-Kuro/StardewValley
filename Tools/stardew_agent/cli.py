"""Command-line entry point for the host-side autonomous Stardew Valley agent."""

import argparse
import json
import os
import sys

try:
    from Tools.mumu_control import ControlError, ControlTimeout, MuMuControl, ProcessLostError, TickStallError
except ImportError:  # direct Tools/mumu_agent.py execution
    from mumu_control import ControlError, ControlTimeout, MuMuControl, ProcessLostError, TickStallError

from .controller import AgentController, TaskStatus
from .models import snapshot_core_summary
from .observer import GameObserver, ObservationError
from .planner import TaskSpec
from .verification import VerificationRegistry


def _parse_clock_minutes(text):
    value = str(text).strip()
    if value.isdigit():
        return int(value)
    if ":" in value:
        hour, minute = value.split(":", 1)
        return int(hour) * 60 + int(minute)
    raise argparse.ArgumentTypeError("time must be HH:MM or minutes after midnight")


def build_parser():
    parser = argparse.ArgumentParser(
        prog="mumu_agent.py",
        description="Autonomous Stardew Valley host agent (real JSON state + structured v2 actions only).",
    )
    parser.add_argument("--serial", help="adb serial, e.g. 127.0.0.1:16384")
    parser.add_argument("--adb", help="path to adb executable (auto-detected otherwise)")
    parser.add_argument("--remote-ipc", default=None, help="override remote MuMu.Automation ipc directory")
    parser.add_argument("--adb-timeout", type=float, default=15.0)
    parser.add_argument("--poll-interval", type=float, default=0.12)
    parser.add_argument("--stall-timeout", type=float, default=8.0,
                        help="seconds without Tick progress before declaring a stall (<=0 disables)")
    parser.add_argument("--heartbeat-interval", type=float, default=0.5)
    sub = parser.add_subparsers(dest="command", required=True)

    inspect = sub.add_parser("inspect", help="read capabilities and print parsed real state summary")
    inspect.add_argument("--raw", action="store_true", help="print raw state instead of parsed summary")

    run = sub.add_parser("run", help="run legacy farm_daily or v4 autonomous_day/long_term")
    run.add_argument("--task", default="farm_daily", choices=["farm_daily", "autonomous_day", "long_term"])
    run.add_argument("--clear-litter", type=int, default=0)
    run.add_argument("--till", type=int, default=1, dest="till_soil")
    run.add_argument("--water", type=int, default=1, dest="water_soil")
    run.add_argument("--no-harvest", action="store_true", help="do not opportunistically harvest ready crops")
    run.add_argument("--max-resource", type=int, default=0, dest="resource_actions",
                     help="v4: number of verified resource-clearing tasks to complete (twig/stone/weeds)")
    run.add_argument("--map-probe-budget", type=int, default=32,
                     help="v4: maximum read-only boundary probes used for map exploration")
    run.add_argument("--max-exploration-transitions", type=int, default=1,
                     help="v4: stop optional boundary exploration after N observed transitions (-1 = no cap)")
    run.add_argument("--no-explore-map", dest="explore_map", action="store_false",
                     help="v4: disable boundary/exit exploration tasks")
    run.set_defaults(explore_map=True)
    run.add_argument("--explore-beyond-farm", action="store_true",
                     help="v4: also explore boundary exits while already on Farm (default stops after reaching Farm)")
    run.add_argument("--min-stamina-reserve", type=float, default=8.0,
                     help="v4: do not start stamina-consuming tasks that would dip below this reserve")
    run.add_argument("--work-end", type=_parse_clock_minutes, default=1080,
                     help="v4: in-game work cut-off as HH:MM or minutes after midnight (default 18:00)")
    run.add_argument("--max-npc-greetings", type=int, default=2)
    run.add_argument("--memory", default=None,
                     help="v4: optional JSON path for long-term memory (provenance-separated facts/inferences/unverified)")
    run.add_argument("--verification-registry", default=None,
                     help="optional JSON overrides for action acceptance; synthetic-only variants stay unschedulable")
    run.add_argument("--scan-radius", type=int, default=8)
    run.add_argument("--work-x", type=int, default=-1, help="optional preferred plot tile X (with --work-y)")
    run.add_argument("--work-y", type=int, default=-1, help="optional preferred plot tile Y (with --work-x)")
    run.add_argument("--max-steps", type=int, default=80)
    run.add_argument("--timeout", type=float, default=240.0)
    run.add_argument("--max-replans", type=int, default=8)
    run.add_argument("--command-retries", type=int, default=2)
    run.add_argument("--report-dir", default=None, help="directory for report/raw JSON/execution log")
    run.add_argument("--resume", default=None, help="path to previous report.json to resume from")
    run.add_argument("--allow-process-recovery", action="store_true",
                     help="on Tick stall/process loss, explicitly force-stop/relaunch AFTER recording; never replays side effects")
    run.add_argument("--load-save", default=None,
                     help="optional explicit host bootstrap: load this dedicated test save through v2 load_save first")
    run.add_argument("--load-timeout", type=float, default=90.0)
    run.add_argument("--load-settle-ticks", type=int, default=300)
    run.add_argument("--json", action="store_true", help="print compact final summary JSON")

    load = sub.add_parser("load-save", help="safe v2 SaveGame.Load helper with Tick-stall detection")
    load.add_argument("save")
    load.add_argument("--timeout", type=float, default=90.0)
    load.add_argument("--settle-ticks", type=int, default=300)
    return parser


def _control_from_args(args):
    kwargs = {"serial": args.serial, "adb": args.adb, "timeout": args.adb_timeout,
              "poll_interval": args.poll_interval, "stall_timeout": args.stall_timeout,
              "heartbeat_interval": args.heartbeat_interval}
    if args.remote_ipc:
        kwargs["remote_ipc"] = args.remote_ipc
    return MuMuControl(**kwargs)


def main(argv=None):
    args = build_parser().parse_args(argv)
    try:
        control = _control_from_args(args)
        if args.command == "inspect":
            observer = GameObserver(control)
            caps = observer.load_capabilities()
            state = observer.observe()
            print(json.dumps({
                "capabilities": caps.summary(),
                "summary": state.summary(),
                "blockingReason": state.blocking_reason(),
                "isWorldReady": state.is_world_ready,
                "isPlayable": state.is_playable,
            }, ensure_ascii=False, indent=2))
            return 0
        if args.command == "load-save":
            result = control.load_save(args.save, timeout=args.timeout, settle_ticks=args.settle_ticks)
            print(json.dumps(result, ensure_ascii=False, indent=2))
            return 0 if result.get("ok") else 3
        if args.command == "run":
            report_dir = args.report_dir
            if not report_dir:
                import datetime
                stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
                report_dir = os.path.join(".tmp", "agent-runs", stamp)
            os.makedirs(report_dir, exist_ok=True)
            if args.load_save:
                process_before = control.process_status()
                if process_before.get("alive") is not True:
                    launch_result = control.launch_game()
                    with open(os.path.join(report_dir, "launch-before-load.json"), "w", encoding="utf-8") as fh:
                        json.dump({"processBefore": process_before, "launch": launch_result}, fh,
                                  ensure_ascii=False, indent=2)
                load_result = control.load_save(
                    args.load_save, timeout=args.load_timeout, settle_ticks=args.load_settle_ticks
                )
                with open(os.path.join(report_dir, "load-save.json"), "w", encoding="utf-8") as fh:
                    json.dump(load_result, fh, ensure_ascii=False, indent=2)
                if not load_result.get("ok"):
                    sys.stderr.write("load_save failed at stage %s\n" % load_result.get("stage"))
                    return 3
            spec = TaskSpec(
                task=args.task,
                clear_litter=args.clear_litter,
                till_soil=args.till_soil,
                water_soil=args.water_soil,
                harvest_ready=not args.no_harvest,
                scan_radius=args.scan_radius,
                max_steps=args.max_steps,
                timeout_seconds=args.timeout,
                max_replans=args.max_replans,
                command_retries=args.command_retries,
                work_x=args.work_x,
                work_y=args.work_y,
                resource_actions=args.resource_actions,
                map_probe_budget=args.map_probe_budget,
                max_exploration_transitions=args.max_exploration_transitions,
                explore_map=args.explore_map,
                explore_beyond_farm=args.explore_beyond_farm,
                min_stamina_reserve=args.min_stamina_reserve,
                work_end_minutes=args.work_end,
                max_npc_greetings=args.max_npc_greetings,
            )
            spec.validate()
            try:
                registry = VerificationRegistry.load(args.verification_registry)
            except (OSError, ValueError) as exc:
                raise ValueError("could not load verification registry: %s" % exc) from exc
            controller = AgentController(
                control, spec=spec, report_dir=report_dir,
                allow_process_recovery=args.allow_process_recovery,
                verification_registry=registry, memory_path=args.memory,
            )
            report = controller.run(resume_from=args.resume).to_dict()
            if args.json:
                print(json.dumps({
                    "status": report["status"], "result": report["result"],
                    "goalProgress": report["goalProgress"], "durationSeconds": report["durationSeconds"],
                    "reportDir": os.path.abspath(report_dir),
                    "steps": len(report["steps"]),
                    "final": report["final"],
                    "notRun": report.get("notRun", []),
                    "taskBoard": (report.get("taskBoard") or {}).get("counts") if report.get("taskBoard") else None,
                }, ensure_ascii=False))
            else:
                print("%s %s" % (report["status"], report["result"]["summary"]))
                print("steps=%d duration=%.2fs report=%s" % (
                    len(report["steps"]), report["durationSeconds"], os.path.abspath(report_dir)))
                for step in report["steps"]:
                    print("  %02d %-8s %-11s %-6s verify=%s %s" % (
                        step["index"], step["goal"], step["action"], step["execution"]["code"],
                        "OK" if step["verification"]["ok"] else "FAIL",
                        step["decision"]["reason"]))
            status = report["status"]
            return {TaskStatus.COMPLETED: 0, TaskStatus.PARTIAL: 3, TaskStatus.TIMEOUT: 4}.get(status, 1)
    except TickStallError as exc:
        sys.stderr.write("TICK_STALL: %s\n" % exc)
        return 4
    except ProcessLostError as exc:
        sys.stderr.write("PROCESS_LOST: %s\n" % exc)
        return 5
    except ControlTimeout as exc:
        sys.stderr.write("TIMEOUT: %s\n" % exc)
        return 4
    except (ControlError, ObservationError, ValueError) as exc:
        sys.stderr.write("ERROR: %s\n" % exc)
        return 2


if __name__ == "__main__":
    sys.exit(main())
