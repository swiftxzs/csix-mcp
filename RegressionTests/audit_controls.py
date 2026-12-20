"""Replay retained CSiBridge rows independently of the C# comparison and export code."""
import argparse
import csv
import hashlib
import json
import os
import subprocess
from collections import Counter, defaultdict
from decimal import Decimal
from pathlib import Path

DATA = Path(__file__).resolve().parents[1] / "docs/verification-data"
LOCATION = "Table Request Station Side Girder Part Point Field".split()
NATIVE = "DesReqName Station Location Girder GirderPart Point".split()
CONCURRENT = {"DemandMin": ["ResistNeg"], "DemandMax": ["ResistPos"],
              "StressMin": [], "StressMax": [], "DCRatio": ["Vu", "Mu", "Nu", "Vr"]}


def require(condition, context):
    if not condition:
        raise ValueError(context)


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def number(text):
    value = Decimal(text.strip().replace(",", "."))
    require(value.is_finite(), text)
    return value


def native(data, checksum, identity, batch):
    require(digest(data) == checksum, f"Changed native results for batch {batch}")
    doc = json.loads(data)
    require(doc["schema_version"] == 2 and doc["evidence"]["source"]["identity"] == identity,
            "Unexpected source, units or schema")
    groups = defaultdict(list)
    for table, rows in doc["tables"].items():
        if table == "status":
            continue
        for index, row in enumerate(rows, 1):
            require(row["BridgeObj"] == identity["Bridge"], table)
            loc = (table, *((row.get(k) or "").strip() for k in NATIVE))
            if table.endswith("Shear-Result"):
                if row["CtrlDCRatio"] != "Yes":
                    continue
                fields = ["DCRatio"]
            elif table.endswith("Flexure"):
                fields = ["DemandMin", "DemandMax"]
            else:
                require(table.endswith("Stress"), table)
                fields = ["StressMin", "StressMax"]
            for field in fields:
                suffix = "" if field == "DCRatio" else field[-3:]
                control = (number(row[field]), row["DSet"+suffix].strip(), row["Combo"+suffix].strip(),
                           (row.get("Step") or "").strip(), tuple(sorted(
                               (k, number(row[k])) for k in CONCURRENT[field])))
                groups[loc + (field,)].append((control, batch, index))
    require(groups, "Empty result")
    return groups


def winners(key, rows):
    # Rank signed decimal values without converting the CSI display to binary floats.
    ranked = sorted(rows, key=lambda r: r[0][0], reverse=not key[-1].endswith("Min"))
    selected = {}
    for control, batch, index in ranked:
        if control[0] != ranked[0][0][0]:
            break
        selected.setdefault(control, (batch, index))
    return selected


def compare(reference, partitioned):
    require(reference.keys() == partitioned.keys(), "Location coverage differs")
    outcomes = {}
    for key in reference:
        left = winners(key, reference[key])
        right = winners(key, partitioned[key])
        a, b = next(iter(left))[0], next(iter(right))[0]
        if a != b:
            outcome = "value_difference"
        elif left.keys() == right.keys():
            outcome = "equal"
        elif left.keys() < right.keys():
            outcome = "additional_ties"
        else:
            outcome = "control_difference"
        require(key[1:] not in outcomes, "Ambiguous observation across tables")
        outcomes[key[1:]] = (a, b, "provisional_" + outcome)
    return outcomes


def check_pages(exe, job, identity, batch, expected):
    actual = Counter()
    cursor = 0
    while True:
        args = dict(job_id=job, batch=batch, cursor=cursor, limit=100)
        data = subprocess.check_output([exe, "--product", "csibridge", "--profile", "results",
                                        "cli", "get_bridge_envelope", json.dumps(args)], stderr=subprocess.PIPE)
        page = json.loads(data, parse_float=Decimal)
        require(page["identity"] == identity and page["job_id"] == job and page["batch"] == batch
                and page["combined_report"] is False and page["equivalence"] == "unverified"
                and page["job_coverage_verified"] is True, job)
        for item in page["controls"]:
            loc = tuple(item["Location"][k] for k in LOCATION)
            trace, = item["Sources"]
            require(item["Verification"] == "provisional" and trace["Batch"] == batch, loc)
            actual[loc, item["Value"], item["DemandSet"], item["Combination"], item["Step"],
                   tuple(sorted(item["Associated"].items())), item["Ties"], batch,
                   trace["Row"], trace["File"], trace["ResultsSha256"]] += 1
        cursor += len(page["controls"])
        if page.get("next_cursor") is None:
            require(cursor == page["total"], "Incomplete envelope page")
            break
        require(page["next_cursor"] == cursor and page["controls"], "Invalid cursor")
    require(actual == expected, f"Envelope trace mismatch {job}, batch {batch}")


def check_exports(exe, job, identity, expected):
    result = subprocess.check_output([exe, "--product", "csibridge", "--profile", "results",
                                      "cli", "export_bridge_design_diagnostics", json.dumps({"job_id": job})])
    summary = json.loads(result)
    report = json.loads(Path(summary["json"]).read_bytes(), parse_float=Decimal)
    for obj in [summary, report]:
        require(obj["combined_report"] is False and obj["coverage_verified"] is True
                and obj["job_id"] == job and obj["schema_version"] == 1, job)
    require(report["identity"] == identity and report["equivalence"] == "unverified", job)
    actual = Counter()
    for item in report["controls"]:
        loc = tuple(item["Location"][k] for k in LOCATION)
        require(item["Verification"] == "provisional" and item["Sources"], loc)
        for trace in item["Sources"]:
            actual[loc, item["Value"], item["DemandSet"], item["Combination"], item["Step"],
                   tuple(sorted(item["Associated"].items())), item["Ties"], trace["Batch"],
                   trace["Row"], trace["File"], trace["ResultsSha256"]] += 1
    require(actual == expected, f"JSON trace mismatch {job}: {next(iter(expected-actual), None)}")
    actual.clear()
    with open(summary["csv"], encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream):
            require(row["Verification"] == "provisional" and row["CombinedReport"] == "false"
                    and row["JobId"] == job and all(row[k] == v for k, v in identity.items()), job)
            loc = tuple(row[k] for k in LOCATION)
            associated = json.loads(row["Associated"], parse_float=Decimal)
            actual[loc, number(row["Value"]), row["Set"], row["Combo"], row["Step"],
                   tuple(sorted(associated.items())), int(row["Ties"]), int(row["Batch"]),
                   int(row["Row"]), row["File"], row["ResultsSHA256"]] += 1
    require(actual == expected and summary["traces"] == sum(expected.values()), f"CSV trace mismatch {job}")


def replay(path, refs, exe, pages=False):
    matrix = json.loads(path.with_suffix(".json").read_bytes())
    job = matrix["job_id"]
    identity = matrix["source"]
    sha = matrix["reference_sha256"]
    reference = native(refs[sha].read_bytes(), sha, identity, 0)
    combined = defaultdict(list)
    expected = Counter()
    for part in matrix["batches"]:
        batch = part["batch"]
        file = f"batch-{batch}/results.json"
        data = (Path(os.environ["LOCALAPPDATA"]) / "csix/bridge-jobs" / job / file).read_bytes()
        for key, rows in native(data, part["sha256"], identity, batch).items():
            combined[key].extend(rows)
            selected = winners(key, rows)
            for control, (source, index) in selected.items():
                expected[key, *control, len(selected), source, index, file, part["sha256"]] += 1
        if pages:
            check_pages(exe, job, identity, batch, Counter({k: n for k, n in expected.items() if k[-4] == batch}))
    check_exports(exe, job, identity, expected)
    outcomes = compare(reference, combined)
    require(digest(path.read_bytes()) == matrix["observations_sha256"], path)
    pending = outcomes.copy()
    with path.open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream):
            key = tuple(row[k] for k in LOCATION[1:])
            require(pending.pop(key) == (number(row["Reference"]), number(row["Partitioned"]),
                                         row["Diagnostic"]), key)
    require(not pending, path)
    return dict(matrix=path.stem, native_sha256=[sha, *(b["sha256"] for b in matrix["batches"])],
                traces=sum(expected.values()), counts=dict(sorted(Counter(v[2] for v in outcomes.values()).items())))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("--references", type=Path, default=Path(os.environ.get("TEMP", ".")))
    parser.add_argument("--pages", action="store_true", help="Also verify every single-batch envelope page")
    args = parser.parse_args()
    refs = {digest(p.read_bytes()): p for p in args.references.glob("csix-uninterrupted-*/results.json")}
    from concurrent.futures import ThreadPoolExecutor
    with ThreadPoolExecutor(max_workers=3 if args.pages else 1) as pool:
        runs = list(pool.map(lambda p: replay(p, refs, args.exe.resolve(), args.pages),
                             sorted(DATA.glob("bridge-*.csv"))))
    require(len(runs) == 10, "Incomplete reduced matrix")
    units = {}
    for family in ("box", "precast", "tee"):
        evidence = json.loads((DATA / f"units-{family}.json").read_bytes())
        units[family] = {key: sum(f[key] for f in evidence["fields"])
                         for key in ("rows", "display_differences")}
    print(json.dumps(dict(schema_version=1, basis="provisional_exact_displayed_decimal",
                          combined_report=False, unit_checks=units, runs=runs), indent=2))
