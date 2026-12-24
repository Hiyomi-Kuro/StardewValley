#!/usr/bin/env python3
"""Verify the Phase 2.2-A diagnostic APK and the three control artifacts.

The claim under test is narrow and explicit:

* the diagnostic candidate is a real APK whose extracted ``StardewValley.dll`` carries the
  lifecycle ring and the exact five hooked methods / ten bridge methods;
* the baseline, loader-only and event APKs do **not** carry the diagnostic bridge;
* the candidate is signed with the same key as the loader-only/event artifacts and declares
  package ``com.chucklefish.stardewvalley`` / versionCode 239 / versionName 1.6.15.0.

It does not install anything, contact a device or claim runtime behaviour. The bridge check runs
the same static verifier that patched the assembly, against the assembly extracted from the APK.
"""

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
STORE_DIR = os.path.join(HERE, "AssemblyStore")
sys.path.insert(0, STORE_DIR)
import store as store_mod  # noqa: E402

TARGET = "StardewValley"
EXPECTED_PACKAGE = "com.chucklefish.stardewvalley"
EXPECTED_VERSION_CODE = "239"
EXPECTED_VERSION_NAME = "1.6.15.0"


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def run(cmd, cwd=None):
    proc = subprocess.run(cmd, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          universal_newlines=True, encoding="utf-8", errors="replace")
    return proc.returncode, proc.stdout


def find_sdk_tools():
    candidates = []
    for key in ("ANDROID_HOME", "ANDROID_SDK_ROOT"):
        value = os.environ.get(key)
        if value:
            candidates.append(value)
    local = os.environ.get("LOCALAPPDATA")
    if local:
        candidates.append(os.path.join(local, "Android", "Sdk"))
    for sdk in candidates:
        build_tools = os.path.join(sdk, "build-tools")
        if not os.path.isdir(build_tools):
            continue
        versions = sorted(os.listdir(build_tools), reverse=True)
        for version in versions:
            directory = os.path.join(build_tools, version)
            aapt2 = os.path.join(directory, "aapt2.exe")
            apksigner = os.path.join(directory, "apksigner.bat")
            if os.path.isfile(aapt2) and os.path.isfile(apksigner):
                return aapt2, apksigner, version
    return None, None, None


def parse_badging(aapt2, apk):
    if not aapt2:
        return {"package": "UNKNOWN", "versionCode": "UNKNOWN", "versionName": "UNKNOWN"}
    rc, out = run([aapt2, "dump", "badging", apk])
    if rc != 0:
        return {"package": "UNKNOWN", "versionCode": "UNKNOWN", "versionName": "UNKNOWN",
                "error": out.strip()[:300]}
    package = re.search(r"package: name='([^']+)' versionCode='([^']+)' versionName='([^']+)'", out)
    if not package:
        return {"package": "UNKNOWN", "versionCode": "UNKNOWN", "versionName": "UNKNOWN"}
    return {"package": package.group(1), "versionCode": package.group(2),
            "versionName": package.group(3)}


def parse_signer(apksigner, apk):
    if not apksigner:
        return "UNKNOWN"
    rc, out = run([apksigner, "verify", "--print-certs", apk])
    if rc != 0:
        return "UNKNOWN"
    match = re.search(r"Signer #1 certificate SHA-256 digest: ([0-9a-fA-F]+)", out)
    return match.group(1).lower() if match else "UNKNOWN"


def extract_target(apk, destination):
    os.makedirs(destination, exist_ok=True)
    with zipfile.ZipFile(apk) as zf:
        names = zf.namelist()
        blob_name = next((n for n in names if n == "assemblies/assemblies.blob"), None)
        arch_name = next((n for n in names if n == "assemblies/assemblies.arm64_v8a.blob"), None)
        manifest_name = next((n for n in names if n == "assemblies/assemblies.manifest"), None)
        if blob_name is None or manifest_name is None:
            return None, None, "APK has no assemblies/assemblies.blob + manifest"
        blob_path = os.path.join(destination, "assemblies.blob")
        manifest_path = os.path.join(destination, "assemblies.manifest")
        with open(blob_path, "wb") as f:
            f.write(zf.read(blob_name))
        with open(manifest_path, "wb") as f:
            f.write(zf.read(manifest_name))
        arch_path = None
        if arch_name is not None:
            arch_path = os.path.join(destination, "assemblies.arm64_v8a.blob")
            with open(arch_path, "wb") as f:
                f.write(zf.read(arch_name))

    store = store_mod.Store(blob_path, manifest_path, "000")
    names = store.names()
    refs_dir = os.path.join(destination, "refs")
    os.makedirs(refs_dir, exist_ok=True)
    target_entry = None
    target_raw = b""
    for entry in store.entries:
        name = names[entry["index"]]
        raw, _descriptor = store.decode(entry)
        with open(os.path.join(refs_dir, name + ".dll"), "wb") as f:
            f.write(raw)
        if name == TARGET:
            target_entry = entry
            target_raw = raw
    if arch_path is not None:
        arch = store_mod.Store(arch_path, manifest_path, "001")
        arch_names = arch.names()
        for entry in arch.entries:
            raw, _descriptor = arch.decode(entry)
            with open(os.path.join(refs_dir, arch_names[entry["index"]] + ".dll"), "wb") as f:
                f.write(raw)
    if target_entry is None:
        return None, None, "target assembly missing from assemblies.blob"
    target_path = os.path.join(destination, TARGET + ".dll")
    with open(target_path, "wb") as f:
        f.write(target_raw)
    return target_path, refs_dir, ""


def inspect_artifact(label, apk, dotnet, tool, aapt2, apksigner, work):
    result = {
        "label": label,
        "path": apk,
        "sha256": sha256_file(apk),
        "bytes": os.path.getsize(apk),
    }
    result.update(parse_badging(aapt2, apk))
    result["signer"] = parse_signer(apksigner, apk)
    target_dir = os.path.join(work, label)
    target, refs_dir, error = extract_target(apk, target_dir)
    if target is None:
        result["target_error"] = error
        return result

    result["target_sha256"] = sha256_file(target)
    rc, out = run([dotnet, tool, "--inspect-target", target, refs_dir])
    result["inspect_rc"] = rc
    result["inspect_output"] = out
    result["mvid"] = parse_kv(out, "EVIDENCE mvid")
    result["bridge"] = parse_kv(out, "EVIDENCE bridge")
    result["target_path"] = target

    rc, out = run([dotnet, tool, "--verify-target", target, refs_dir])
    result["verify_rc"] = rc
    result["verify_output"] = out
    result["verify_result"] = "PASS" if rc == 0 and "RESULT: PASS" in out else "FAIL"
    result["creation_calls"] = parse_kv(out, "EVIDENCE verify_creation_calls")
    result["advance_calls"] = parse_kv(out, "EVIDENCE verify_advance_calls")
    result["completion_calls"] = parse_kv(out, "EVIDENCE verify_completion_calls")
    return result


def parse_kv(text, key):
    for line in text.splitlines():
        cut = line.find("=")
        if cut >= 0 and line[:cut].strip() == key:
            return line[cut + 1:].strip()
    return ""


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--candidate", required=True)
    ap.add_argument("--baseline", required=True)
    ap.add_argument("--loader-only", required=True)
    ap.add_argument("--event", required=True)
    ap.add_argument("--dotnet", required=True)
    ap.add_argument("--report", required=True)
    ap.add_argument("--work", default="")
    args = ap.parse_args(argv)

    work = os.path.abspath(args.work) if args.work else tempfile.mkdtemp(
        prefix="phase22-verify-")
    os.makedirs(work, exist_ok=True)
    tool_dir = os.path.join(work, "diagnostic-tool")
    rc, out = run([args.dotnet, "build",
                   os.path.join(HERE, "tests", "PrototypeTests",
                                "Phase21.PrototypeTests.csproj"),
                   "-c", "Release", "-v", "m", "-o", tool_dir])
    if rc != 0:
        print(out)
        return 2
    tool = os.path.join(tool_dir, "Phase21.PrototypeTests.dll")
    aapt2, apksigner, build_tools = find_sdk_tools()
    print("aapt2      : " + str(aapt2))
    print("apksigner  : " + str(apksigner))
    print("build-tools: " + str(build_tools))

    artifacts = {}
    for label, path in (("candidate", args.candidate), ("baseline", args.baseline),
                        ("loader-only", args.loader_only), ("event", args.event)):
        print("\n== " + label + " ==")
        artifacts[label] = inspect_artifact(label, os.path.abspath(path), args.dotnet, tool,
                                            aapt2, apksigner, work)
        item = artifacts[label]
        print("  sha256=" + item["sha256"] + " bytes=" + str(item["bytes"]))
        print("  package=" + item.get("package", "?") + " versionCode=" +
              item.get("versionCode", "?") + " versionName=" + item.get("versionName", "?"))
        print("  signer=" + item.get("signer", "?"))
        print("  mvid=" + item.get("mvid", "?") + " bridge=" + item.get("bridge", "?"))
        print("  verify=" + item.get("verify_result", "?"))

    checks = []

    def check(name, ok, detail=""):
        checks.append({"name": name, "ok": bool(ok), "detail": str(detail)})
        print(("ok   " if ok else "FAIL ") + name + "  " + str(detail))

    candidate = artifacts["candidate"]
    check("candidate_package", candidate.get("package") == EXPECTED_PACKAGE,
          candidate.get("package"))
    check("candidate_version_code", candidate.get("versionCode") == EXPECTED_VERSION_CODE,
          candidate.get("versionCode"))
    check("candidate_version_name", candidate.get("versionName") == EXPECTED_VERSION_NAME,
          candidate.get("versionName"))
    check("candidate_bridge_present", candidate.get("bridge") == "present",
          candidate.get("bridge"))
    check("candidate_structural_verify", candidate.get("verify_result") == "PASS",
          candidate.get("verify_result"))
    check("candidate_creation_calls", candidate.get("creation_calls") == "1",
          candidate.get("creation_calls"))
    check("candidate_advance_calls", candidate.get("advance_calls") == "1",
          candidate.get("advance_calls"))
    check("candidate_completion_calls", candidate.get("completion_calls") == "1",
          candidate.get("completion_calls"))

    for label in ("baseline", "loader-only", "event"):
        item = artifacts[label]
        check(label + "_bridge_absent", item.get("bridge") == "absent", item.get("bridge"))
        check(label + "_verify_rejects_absence", item.get("verify_result") == "FAIL",
              item.get("verify_result"))

    event_signer = artifacts["event"].get("signer")
    check("candidate_signer_matches_event",
          candidate.get("signer") != "UNKNOWN" and candidate.get("signer") == event_signer,
          candidate.get("signer") + " vs " + str(event_signer))
    check("loader_only_signer_matches_event",
          artifacts["loader-only"].get("signer") == event_signer,
          artifacts["loader-only"].get("signer") + " vs " + str(event_signer))

    report = {
        "schema": "phase2.2-a/apk-verification/1",
        "artifacts": artifacts,
        "checks": checks,
        "passed": sum(1 for c in checks if c["ok"]),
        "failed": sum(1 for c in checks if not c["ok"]),
        "work": work,
    }
    with open(args.report, "w", encoding="utf-8") as f:
        json.dump(report, f, indent=2, ensure_ascii=False)
    print("\n" + str(report["passed"]) + " passed, " + str(report["failed"]) + " failed")
    print("report: " + os.path.abspath(args.report))
    return 0 if report["failed"] == 0 else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
