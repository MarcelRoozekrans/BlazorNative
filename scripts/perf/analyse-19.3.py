#!/usr/bin/env python3
"""Phase 19.3 verdicts and the H1 test.

Usage:
    python3 -I scripts/perf/analyse-19.3.py <data-root> [--out <file>]
    python3 -I scripts/perf/analyse-19.3.py --self-test

<data-root> is docs/plans/perf-data/2026-11-30-phase-19.3. Under it the script looks for:

    ci-1/{android,ios}/  samples.csv summary.md load.txt meta-head.json meta-v015.json
    ci-2/{android,ios}/  the same, once the second CI run lands
    phone/               samples.csv and summary.md, either at phone/ or at phone/report/,
                         meta at phone/meta-{head,v015}.json or phone/apk/{head,v015}/meta.json

A missing ci-2 or phone is allowed and is named in the output. A present directory with a
missing file is an error. The output defaults to <data-root>/analysis.md.

Rules, from docs/superpowers/specs/2026-11-30-phase-19.3-design.md, section 5:
- Per CI run, HEAD is worse when its median exceeds v015's by more than the larger of the two
  IQRs, better under the mirror rule, and otherwise inside the noise.
- A row is a regression when both CI runs say worse and, on Android, the phone's HEAD median is
  above v015's. Improvement is the mirror. Both runs inside the noise is no measurable change.
  One run only, or runs that disagree, is not confirmed. An iOS row that would be a regression
  or an improvement is provisional until 19.7.
- H1 holds when HEAD's pooled Spearman rho of per-process dispatch/dotnet median against the
  1-minute load is at least 0.5 and v015's is not; untested when HEAD's pooled load range is
  under 2x.

Medians and IQRs are computed exactly as tools/BlazorNative.PerfReport/Summary.cs computes
them: run 0 excluded, decimal arithmetic, type-7 linear interpolation, printed to 3 decimals
rounding half away from zero. Every row is checked against each run's summary.md before
anything is written, and a mismatch stops the script.

Every input's head and v015 commit and sdk must agree across ci-1, ci-2 and the phone; any
difference stops the script, because no verdict holds across different builds.

Standard library only. Exit codes:
  0  analysis.md written, every row and H1 cell has a verdict or a waiting state.
  1  a hard failure: bad input layout or file, a summary.md mismatch, or the inputs measured
     different builds. Nothing is written. --self-test also exits 1 when a check fails.
  2  bad usage. Nothing is written.
  3  analysis.md written, but at least one verdict row or H1 cell reads `setup check failed`
     (n under 30, a row missing from a run or the phone, an H1 join that dropped a process, an
     undefined correlation or load range). The file is written so the failure is visible.
"""

import csv
import hashlib
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile
from decimal import ROUND_HALF_UP, Decimal, getcontext

getcontext().prec = 28  # System.Decimal carries 28 to 29 significant digits.

LANES = ("android", "ios")
SIDES = ("head", "v015")
CI_RUNS = ("ci-1", "ci-2")
MIN_N = 30                      # PerfReport --min-runs, and the plan's runs=30.
CLICK_PROCESSES_PER_RUN = 7     # runs=30 gives 7 click processes per side per run (spec, section 7).
H1_RHO = Decimal("0.5")
H1_RANGE = Decimal("2")
METRIC_ORDER = ("boot", "boot_fully_drawn", "boot_total_time", "dispatch", "frame_apply", "click_to_content")
PART_ORDER = ("total", "lane", "dotnet")
BOOT_METRICS = ("boot", "boot_fully_drawn", "boot_total_time")
CSV_HEADER = ["side", "sdk", "commit", "metric", "part", "run", "value_ms"]
THREE = Decimal("0.001")


class SetupError(Exception):
    """A self-check or setup check failed; nothing is written."""


# ---------------------------------------------------------------- statistics


def percentile(sorted_vals, p):
    """Summary.cs Stats.Percentile: type 7, decimal arithmetic."""
    pos = p * (len(sorted_vals) - 1)
    lo = int(pos.to_integral_value(rounding="ROUND_FLOOR"))
    hi = int(pos.to_integral_value(rounding="ROUND_CEILING"))
    return sorted_vals[lo] + (sorted_vals[hi] - sorted_vals[lo]) * (pos - lo)


def quartiles(values):
    """Return (median, q1, q3, iqr) as Summary.cs Stats.Compute does."""
    if not values:
        raise ValueError("no values")
    s = sorted(values)
    med = percentile(s, Decimal("0.5"))
    q1 = percentile(s, Decimal("0.25"))
    q3 = percentile(s, Decimal("0.75"))
    return med, q1, q3, q3 - q1


def fixed(v):
    """Summary.cs Writers.Fixed: ToString("0.000"), which rounds half away from zero."""
    return str(v.quantize(THREE, rounding=ROUND_HALF_UP))


def average_ranks(xs):
    """1-based ranks, ties get the mean of the ranks they span."""
    order = sorted(range(len(xs)), key=lambda i: xs[i])
    ranks = [0.0] * len(xs)
    i = 0
    while i < len(order):
        j = i
        while j + 1 < len(order) and xs[order[j + 1]] == xs[order[i]]:
            j += 1
        r = (i + j) / 2 + 1
        for k in range(i, j + 1):
            ranks[order[k]] = r
        i = j + 1
    return ranks


def spearman(xs, ys):
    """Pearson correlation of average ranks. None when either side has no rank variance."""
    if len(xs) != len(ys):
        raise ValueError("length mismatch")
    if len(xs) < 2:
        return None
    rx, ry = average_ranks(xs), average_ranks(ys)
    mx, my = sum(rx) / len(rx), sum(ry) / len(ry)
    sxy = sum((a - mx) * (b - my) for a, b in zip(rx, ry))
    sxx = sum((a - mx) ** 2 for a in rx)
    syy = sum((b - my) ** 2 for b in ry)
    if sxx == 0 or syy == 0:
        return None
    # Rounded to 12 places so a rho of exactly 0.5 is not lost to float noise at the threshold.
    return Decimal(repr(round(sxy / math.sqrt(sxx * syy), 12)))


# ---------------------------------------------------------------- verdict logic (pure)


class Cmp:
    """One run's HEAD-against-v015 figures for one lane, metric and part."""

    def __init__(self, n_head, med_head, iqr_head, n_v015, med_v015, iqr_v015):
        self.n_head, self.med_head, self.iqr_head = n_head, med_head, iqr_head
        self.n_v015, self.med_v015, self.iqr_v015 = n_v015, med_v015, iqr_v015

    def short_n(self):
        return self.n_head < MIN_N or self.n_v015 < MIN_N

    def call(self):
        """worse, better or noise: the milestone rule for one run."""
        delta = self.med_head - self.med_v015
        bound = max(self.iqr_head, self.iqr_v015)
        if delta > bound:
            return "worse"
        if -delta > bound:
            return "better"
        return "noise"


MISSING = "missing"   # the run or phone directory exists but this row has no samples on a side
ABSENT = "absent"     # the run or phone directory does not exist yet


def verdict(lane, runs, phone):
    """Return (state, basis).

    runs: one entry per CI run slot, in order: a Cmp, MISSING or ABSENT.
    phone: a Cmp, MISSING or ABSENT. Ignored on iOS.
    """
    present = [(name, r) for name, r in zip(CI_RUNS, runs) if r is not ABSENT]
    for name, r in present:
        if r is MISSING:
            return "setup check failed", f"{name} has no samples on one side for this row"
        if r.short_n():
            return "setup check failed", f"{name} n under {MIN_N}: head {r.n_head}, v015 {r.n_v015}"
    calls = [(name, r.call()) for name, r in present]
    if not calls:
        return "setup check failed", "no CI run present"
    if len(calls) < len(CI_RUNS):
        missing = ", ".join(n for n, r in zip(CI_RUNS, runs) if r is ABSENT)
        seen = "; ".join(f"{n} {c}" for n, c in calls)
        return "not confirmed", f"one run only: {seen}; {missing} not yet present"
    kinds = {c for _, c in calls}
    seen = "; ".join(f"{n} {c}" for n, c in calls)
    if len(kinds) > 1:
        return "not confirmed", f"runs disagree: {seen}"
    kind = kinds.pop()
    if kind == "noise":
        # Spec section 5: runs that "disagree in sign or in verdict" are not confirmed, so two
        # runs inside the noise with HEAD's median on opposite sides of v015's do not agree.
        signs = {(r.med_head > r.med_v015) - (r.med_head < r.med_v015) for _, r in present}
        if len(signs) > 1:
            return "not confirmed", "runs disagree in sign: inside the larger IQR in both, HEAD's median on different sides of v015's"
        return "no measurable change", "inside the larger IQR in both runs, same sign"
    candidate = "regression" if kind == "worse" else "improvement"
    if lane == "ios":
        return "provisional until 19.7", f"{candidate} in both CI runs; iOS waits on the iPhone"
    if phone is ABSENT:
        return "not confirmed", f"{candidate} in both CI runs; waits on the phone"
    if phone is MISSING:
        return "setup check failed", f"{candidate} in both CI runs; the phone has no samples on one side for this row"
    if phone.short_n():
        return "setup check failed", f"{candidate} in both CI runs; phone n under {MIN_N}: head {phone.n_head}, v015 {phone.n_v015}"
    same_way = phone.med_head > phone.med_v015 if kind == "worse" else phone.med_head < phone.med_v015
    if same_way:
        return candidate, f"{candidate} in both CI runs and the phone points the same way"
    return "not confirmed", f"{candidate} in both CI runs, but the phone does not point the same way"


def h1_result(head_pairs, v015_pairs, expected_n, runs_pooled, total_runs):
    """head_pairs, v015_pairs: lists of (load, dotnet_median). Return a dict for the table."""
    out = {
        "n_head": len(head_pairs), "n_v015": len(v015_pairs), "expected": expected_n,
        "rho_head": None, "rho_v015": None, "range": None,
    }
    if head_pairs:
        out["rho_head"] = spearman([p[0] for p in head_pairs], [p[1] for p in head_pairs])
        lo = min(p[0] for p in head_pairs)
        hi = max(p[0] for p in head_pairs)
        out["range"] = (hi / lo) if lo > 0 else None
    if v015_pairs:
        out["rho_v015"] = spearman([p[0] for p in v015_pairs], [p[1] for p in v015_pairs])
    if len(head_pairs) < expected_n or len(v015_pairs) < expected_n:
        out["result"] = "setup check failed"
        out["why"] = f"pooled n under the expected {expected_n}: head {len(head_pairs)}, v015 {len(v015_pairs)}"
        return out
    if out["range"] is None:
        out["result"] = "setup check failed"
        out["why"] = "a HEAD load of zero or less leaves the load range undefined"
    elif out["rho_head"] is None or out["rho_v015"] is None:
        out["result"] = "setup check failed"
        out["why"] = "a correlation is undefined, no rank variance: " + ", ".join(
            s for s, r in (("HEAD", out["rho_head"]), ("v015", out["rho_v015"])) if r is None)
    elif out["range"] < H1_RANGE:
        out["result"] = "untested"
        out["why"] = f"HEAD's pooled load range is under {H1_RANGE}x"
    else:
        head_ok = out["rho_head"] >= H1_RHO
        v015_ok = out["rho_v015"] >= H1_RHO
        if head_ok and not v015_ok:
            out["result"], out["why"] = "holds", f"HEAD rho at least {H1_RHO} and v015's is not"
        elif not head_ok:
            out["result"], out["why"] = "does not hold", f"HEAD rho under {H1_RHO}"
        else:
            out["result"], out["why"] = "does not hold", f"v015 rho also at least {H1_RHO}"
    if runs_pooled < total_runs:
        out["why"] += f"; pooled over {runs_pooled} of {total_runs} runs, not final"
    return out


# ---------------------------------------------------------------- input


def need(path):
    if not os.path.isfile(path):
        raise SetupError(f"missing file: {path}")
    return path


def read_meta(path):
    with open(need(path), encoding="utf-8") as f:
        m = json.load(f)
    if not isinstance(m, dict) or "sdk" not in m or "commit" not in m:
        raise SetupError(f"{path}: needs sdk and commit")
    return m


def read_samples(path, metas):
    """Return {(side, metric, part): {run: [Decimal]}}; checks each row's sdk and commit against meta."""
    data = {}
    with open(need(path), newline="", encoding="utf-8") as f:
        rows = list(csv.reader(f))
    if not rows or rows[0] != CSV_HEADER:
        raise SetupError(f"{path}: header is not {','.join(CSV_HEADER)}")
    for i, row in enumerate(rows[1:], start=2):
        if len(row) != len(CSV_HEADER):
            raise SetupError(f"{path}:{i}: {len(row)} fields")
        side, sdk, commit, metric, part, run, value = row
        if side not in metas:
            raise SetupError(f"{path}:{i}: unknown side {side}")
        if (sdk, commit) != (metas[side]["sdk"], metas[side]["commit"]):
            raise SetupError(f"{path}:{i}: sdk/commit {sdk} {commit} differ from {side}'s meta")
        data.setdefault((side, metric, part), {}).setdefault(int(run), []).append(Decimal(value))
    return data


# interleave.ps1 writes `load=unavailable: <reason>` on purpose when it cannot sample; that is
# stored as None and only fails the H1 cell whose join needs it.
LOAD_RE = re.compile(r"^\S+ (head|v015) (q1|boot|click)(?: run (\d+))? load=(?:unavailable: .*|\{?\s*([0-9.]+))")


def read_load(path):
    """Return {(side, kind, run): Decimal 1-minute load, or None when unavailable}; q1 lines carry run None."""
    out = {}
    with open(need(path), encoding="utf-8") as f:
        for i, line in enumerate(f, start=1):
            if not line.strip():
                continue
            m = LOAD_RE.match(line)
            if not m:
                raise SetupError(f"{path}:{i}: unrecognised load line: {line.rstrip()}")
            side, kind, run = m.group(1), m.group(2), m.group(3)
            load = Decimal(m.group(4)) if m.group(4) is not None else None
            key = (side, kind, int(run) if run is not None else None)
            if key in out:
                raise SetupError(f"{path}:{i}: duplicate load line for {key}")
            out[key] = load
    return out


SUMMARY_ROW = re.compile(r"^\| (head|v015) \| (\w+) \| (\w+) \| (\d+) \| ([0-9.]+) \| ([0-9.]+) \| ([0-9.]+) \| ([0-9.]+) \|$")
PROCESS_ROW = re.compile(r"^\| (head|v015) \| (\w+) \| (\w+) \| (\d+) \| (\d+) \| ([0-9.]+) \|$")


def check_against_summary(path, data, label):
    """Every row of summary.md must equal the recomputed figures, and every computed row must be in it."""
    pooled, per_proc = {}, {}
    with open(need(path), encoding="utf-8") as f:
        for line in f:
            line = line.rstrip("\n")
            m = SUMMARY_ROW.match(line)
            if m:
                pooled[(m.group(1), m.group(2), m.group(3))] = m.groups()[3:]
                continue
            m = PROCESS_ROW.match(line)
            if m:
                per_proc[(m.group(1), m.group(2), m.group(3), int(m.group(4)))] = m.groups()[4:]
    mismatches, checked = [], 0
    computed, computed_proc = set(), set()
    for (side, metric, part), by_run in data.items():
        vals = [v for r, vs in by_run.items() if r > 0 for v in vs]
        if not vals:
            continue
        computed.add((side, metric, part))
        med, q1, q3, iqr = quartiles(vals)
        mine = (str(len(vals)), fixed(med), fixed(q1), fixed(q3), fixed(iqr))
        theirs = pooled.get((side, metric, part))
        checked += 1
        if theirs != mine:
            mismatches.append(f"{label} {side} {metric} {part}: summary.md {theirs}, recomputed {mine}")
        if metric not in BOOT_METRICS:
            for r, vs in by_run.items():
                if r <= 0:
                    continue
                computed_proc.add((side, metric, part, r))
                mine_p = (str(len(vs)), fixed(quartiles(vs)[0]))
                theirs_p = per_proc.get((side, metric, part, r))
                checked += 1
                if theirs_p != mine_p:
                    mismatches.append(f"{label} {side} {metric} {part} run {r}: summary.md {theirs_p}, recomputed {mine_p}")
    for key in sorted(set(pooled) - computed):
        mismatches.append(f"{label} {' '.join(key)}: in summary.md but not in samples.csv")
    for side, metric, part, r in sorted(set(per_proc) - computed_proc):
        mismatches.append(f"{label} {side} {metric} {part} run {r}: per-process row in summary.md but not in samples.csv")
    if mismatches:
        raise SetupError("summary.md self-check failed:\n  " + "\n  ".join(mismatches))
    return checked


class RunData:
    def __init__(self, label, directory, samples, summary, metas, load, layout, files=()):
        self.label, self.directory, self.layout = label, directory, layout
        self.files = list(files)
        self.metas = metas
        self.data = read_samples(samples, metas)
        self.checked = check_against_summary(summary, self.data, label)
        self.load = read_load(load) if load else None


def load_ci(root, run, lane):
    d = os.path.join(root, run, lane)
    metas = {s: read_meta(os.path.join(d, f"meta-{s}.json")) for s in SIDES}
    return RunData(f"{run}/{lane}", d, os.path.join(d, "samples.csv"), os.path.join(d, "summary.md"),
                   metas, os.path.join(d, "load.txt"), "flat")


def load_phone(root):
    d = os.path.join(root, "phone")
    flat = os.path.isfile(os.path.join(d, "samples.csv"))
    nested = os.path.isfile(os.path.join(d, "report", "samples.csv"))
    if flat and nested:
        raise SetupError(f"{d}: samples.csv at both phone/ and phone/report/; keep one")
    if not (flat or nested):
        raise SetupError(f"{d}: no samples.csv at phone/ or phone/report/")
    rep = d if flat else os.path.join(d, "report")
    meta_flat = all(os.path.isfile(os.path.join(d, f"meta-{s}.json")) for s in SIDES)
    meta_apk = all(os.path.isfile(os.path.join(d, "apk", s, "meta.json")) for s in SIDES)
    if meta_flat and meta_apk:
        raise SetupError(f"{d}: meta at both phone/meta-<side>.json and phone/apk/<side>/meta.json; keep one")
    if meta_flat:
        metas, meta_where = {s: read_meta(os.path.join(d, f"meta-{s}.json")) for s in SIDES}, "phone/meta-<side>.json"
    elif meta_apk:
        metas, meta_where = {s: read_meta(os.path.join(d, "apk", s, "meta.json")) for s in SIDES}, "phone/apk/<side>/meta.json"
    else:
        raise SetupError(f"{d}: no meta for both sides at phone/meta-<side>.json or phone/apk/<side>/meta.json")
    layout = f"samples.csv and summary.md at {'phone/' if flat else 'phone/report/'}, meta at {meta_where}"
    device = os.path.join(d, "device.txt")
    layout += ", device.txt present" if os.path.isfile(device) else ", no device.txt"
    meta_files = [os.path.join(d, f"meta-{s}.json") if meta_flat else os.path.join(d, "apk", s, "meta.json") for s in SIDES]
    files = [os.path.join(rep, "samples.csv"), os.path.join(rep, "summary.md")] + meta_files
    if os.path.isfile(device):
        files.append(device)
    return RunData("phone", d, os.path.join(rep, "samples.csv"), os.path.join(rep, "summary.md"), metas, None, layout, files)


# ---------------------------------------------------------------- analysis


def cmp_for(rd, metric, part):
    """A Cmp for this row from one run, or MISSING."""
    if rd is None:
        return ABSENT
    figs = []
    for s in SIDES:
        vals = [v for r, vs in rd.data.get((s, metric, part), {}).items() if r > 0 for v in vs]
        if not vals:
            return MISSING
        med, _, _, iqr = quartiles(vals)
        figs += [len(vals), med, iqr]
    return Cmp(*figs)


def row_key(k):
    metric, part = k
    mi = METRIC_ORDER.index(metric) if metric in METRIC_ORDER else len(METRIC_ORDER)
    pi = PART_ORDER.index(part) if part in PART_ORDER else len(PART_ORDER)
    return (mi, metric, pi, part)


def cell(c, side):
    if c is ABSENT:
        return "not yet"
    if c is MISSING:
        return "**no samples**"
    n, med, iqr = (c.n_head, c.med_head, c.iqr_head) if side == "head" else (c.n_v015, c.med_v015, c.iqr_v015)
    flag = " **n<30**" if n < MIN_N else ""
    return f"{fixed(med)} [{fixed(iqr)}] {n}{flag}"


def call_cell(c):
    if c is ABSENT:
        return "not yet"
    if c is MISSING or c.short_n():
        return "no call"
    return c.call()


def h1_pairs(rd, side):
    """[(load, dotnet median)] for one side of one CI run, plus the join's drops."""
    by_run = rd.data.get((side, "dispatch", "dotnet"), {})
    procs = {r: quartiles(vs)[0] for r, vs in by_run.items() if r > 0}
    loads = {k[2]: v for k, v in rd.load.items() if k[0] == side and k[1] == "click" and k[2] is not None and k[2] > 0}
    pairs = [(loads[r], procs[r]) for r in sorted(procs) if loads.get(r) is not None]
    drops = [f"process {r} has no load line" for r in sorted(set(procs) - set(loads))]
    drops += [f"process {r}'s load line is unavailable" for r in sorted(procs) if r in loads and loads[r] is None]
    drops += [f"load line for run {r} has no process" for r in sorted(set(loads) - set(procs))]
    return pairs, drops


def fmt_rho(r):
    return "undefined" if r is None else f"{r:.3f}"


def fmt_range(x):
    if x is None:
        return "n/a"
    return f"{x.quantize(Decimal('0.01'), rounding=ROUND_HALF_UP)}x"


def git(*args):
    try:
        p = subprocess.run(["git", *args], capture_output=True, text=True, timeout=30)
    except (OSError, subprocess.TimeoutExpired):
        return None
    return p.stdout.strip() if p.returncode == 0 else None


def script_identity():
    path = os.path.abspath(__file__)
    with open(path, "rb") as f:
        body = f.read()
    blob = hashlib.sha1(b"blob %d\0" % len(body) + body).hexdigest()
    here = os.path.dirname(path)
    commit = git("-C", here, "log", "-1", "--format=%H", "--", path)
    head_blob = git("-C", here, "rev-parse", f"HEAD:./{os.path.basename(path)}")
    state = "matches HEAD" if head_blob == blob else "differs from HEAD, uncommitted"
    return f"`scripts/perf/analyse-19.3.py` blob `{blob}`, last committed in `{commit or 'none'}`, working copy {state}"


def check_same_builds(inputs):
    """inputs: {label: {side: meta}}. Raise SetupError unless each side has one commit and one sdk across all inputs."""
    problems = []
    for side in SIDES:
        ids = {}
        for label, metas in inputs.items():
            ids.setdefault((metas[side]["commit"], metas[side]["sdk"]), []).append(label)
        if len(ids) > 1:
            seen = "; ".join(f"commit {c} sdk {s} in {', '.join(labels)}" for (c, s), labels in sorted(ids.items()))
            problems.append(f"{side} differs across inputs: {seen}")
    if problems:
        raise SetupError("the inputs measured different builds, so no verdict can be drawn:\n  " + "\n  ".join(problems))


def sha256(path):
    with open(path, "rb") as f:
        return hashlib.sha256(f.read()).hexdigest()


def analyse(root, shown_root=None):
    shown_root = shown_root or root
    root = os.path.abspath(root)
    runs = {}
    for run in CI_RUNS:
        if os.path.isdir(os.path.join(root, run)):
            for lane in LANES:
                runs[(run, lane)] = load_ci(root, run, lane)
    if not any(r == "ci-1" for r, _ in runs):
        raise SetupError(f"{root}: no ci-1 directory")
    phone = load_phone(root) if os.path.isdir(os.path.join(root, "phone")) else None
    present_runs = [r for r in CI_RUNS if (r, "android") in runs]

    # Setup: every CI run and the phone must measure the same build per side, or no verdict holds.
    inputs = {f"{run}/{lane}": rd.metas for (run, lane), rd in sorted(runs.items())}
    if phone is not None:
        inputs["phone"] = phone.metas
    check_same_builds(inputs)

    out = []
    w = out.append
    w("# Phase 19.3 analysis: verdicts and the H1 test")
    w("")
    w(f"Generated by `python3 -I scripts/perf/analyse-19.3.py {shown_root}`. Do not edit by hand.")
    w("")
    w("## Inputs")
    w("")
    w(f"- Script: {script_identity()}.")
    for run in CI_RUNS:
        if run in present_runs:
            w(f"- `{run}/`: present, lanes {', '.join(LANES)}.")
        else:
            w(f"- `{run}/`: **not yet present**. Every row that needs it reads `not confirmed`.")
    if phone is None:
        w("- `phone/`: **not yet present**. No Android row can be `regression` or `improvement`; such rows wait on the phone.")
    else:
        w(f"- `phone/`: present; {phone.layout}.")
    w("")
    w("| input | side | sdk | commit |")
    w("|---|---|---|---|")
    for (run, lane), rd in sorted(runs.items()):
        for s in SIDES:
            w(f"| {run}/{lane} | {s} | {rd.metas[s]['sdk']} | {rd.metas[s]['commit']} |")
    if phone is not None:
        for s in SIDES:
            w(f"| phone | {s} | {phone.metas[s]['sdk']} | {phone.metas[s]['commit']} |")
    w("")
    w("| input file | SHA-256 |")
    w("|---|---|")
    files = []
    for (run, lane), rd in sorted(runs.items()):
        files += [(f"{run}/{lane}/{n}", os.path.join(rd.directory, n)) for n in ("samples.csv", "summary.md", "load.txt", "meta-head.json", "meta-v015.json")]
    if phone is not None:
        files += [(os.path.relpath(f, root), f) for f in phone.files]
    for label, path in files:
        w(f"| {label} | `{sha256(path)}` |")
    w("")
    checked = sum(rd.checked for rd in runs.values()) + (phone.checked if phone else 0)
    w(f"Self-check: {checked} figures (every pooled row's n, median, Q1, Q3 and IQR, and every per-process click median) "
      "were recomputed from `samples.csv` and match each input's `summary.md` to its printed precision.")
    w("")

    # Verdict table.
    w("## Verdicts")
    w("")
    w(f"Each cell is `median [IQR] n` in ms, run 0 excluded. A call per run is `worse` when HEAD's median exceeds v015's by more "
      f"than the larger IQR, `better` under the mirror rule, else `noise`. n under {MIN_N} on any side gives no call and no verdict. "
      "The phone counts only on Android, and only for direction. Calls use the unrounded values; the table prints 3 decimals.")
    w("")
    w(f"n counts samples, as PerfReport's --min-runs does. Click rows have n 35 from {CLICK_PROCESSES_PER_RUN} processes of 5 clicks "
      "each; the independent processes are listed in the H1 table below.")
    w("")
    w("| lane | metric | part | ci-1 head | ci-1 v015 | ci-1 call | ci-2 head | ci-2 v015 | ci-2 call | phone head | phone v015 | verdict | basis |")
    w("|---|---|---|---|---|---|---|---|---|---|---|---|---|")
    verdict_rows = []
    for lane in LANES:
        keys = set()
        for (run, ln), rd in runs.items():
            if ln == lane:
                keys |= {(m, p) for (_, m, p) in rd.data}
        if lane == "android" and phone is not None:
            keys |= {(m, p) for (_, m, p) in phone.data}
        for metric, part in sorted(keys, key=row_key):
            cmps = [cmp_for(runs.get((run, lane)), metric, part) for run in CI_RUNS]
            if lane == "android":
                ph = cmp_for(phone, metric, part)
            else:
                ph = ABSENT
            state, basis = verdict(lane, cmps, ph)
            verdict_rows.append((lane, metric, part, state))
            ph_h = cell(ph, "head") if lane == "android" else "n/a"
            ph_v = cell(ph, "v015") if lane == "android" else "n/a"
            w(f"| {lane} | {metric} | {part} | {cell(cmps[0], 'head')} | {cell(cmps[0], 'v015')} | {call_cell(cmps[0])} | "
              f"{cell(cmps[1], 'head')} | {cell(cmps[1], 'v015')} | {call_cell(cmps[1])} | {ph_h} | {ph_v} | **{state}** | {basis} |")
    w("")
    counts = {}
    for *_, s in verdict_rows:
        counts[s] = counts.get(s, 0) + 1
    w("Verdict counts: " + ", ".join(f"{k} {counts[k]}" for k in sorted(counts)) + ".")
    w("")

    # H1 table.
    w("## H1")
    w("")
    w("Each CI click process's `dispatch` `dotnet` median, run 0 excluded, against the 1-minute load average on the `load.txt` "
      "line matched on side, kind `click` and run number. That load is a snapshot taken as the process starts, not a mean over it. "
      f"Spearman rho uses average ranks for ties, per side, pooled over the CI runs present. H1 holds when HEAD's rho is at least "
      f"{H1_RHO} and v015's is not; it is untested when HEAD's pooled load range, max over min, is under {H1_RANGE}x. "
      "The phone cannot test H1: its `load.txt` is the PC's load.")
    w("")
    w("| lane | pooled over | n head | n v015 | HEAD rho | v015 rho | HEAD load range | v015 load range | H1 | why |")
    w("|---|---|---|---|---|---|---|---|---|---|")
    h1_detail = []
    h1_states = []
    for lane in LANES:
        pooled = {s: [] for s in SIDES}
        drops = []
        lane_runs = [r for r in CI_RUNS if (r, lane) in runs]
        for run in lane_runs:
            for s in SIDES:
                pairs, d = h1_pairs(runs[(run, lane)], s)
                pooled[s] += pairs
                drops += [f"{run} {s}: {x}" for x in d]
                h1_detail.append((lane, run, s, pairs))
        res = h1_result(pooled["head"], pooled["v015"], CLICK_PROCESSES_PER_RUN * len(lane_runs), len(lane_runs), len(CI_RUNS))
        if drops:
            res["result"] = "setup check failed"
            res["why"] = "the join dropped processes: " + "; ".join(drops)
        v_lo = min((p[0] for p in pooled["v015"]), default=None)
        v_hi = max((p[0] for p in pooled["v015"]), default=None)
        v_range = v_hi / v_lo if v_lo is not None and v_lo > 0 else None
        h1_states.append((lane, res["result"]))
        label = f"{len(lane_runs)} run" + ("" if len(lane_runs) == 1 else "s") + ": " + ", ".join(lane_runs)
        w(f"| {lane} | {label} | {res['n_head']} | {res['n_v015']} | {fmt_rho(res['rho_head'])} | {fmt_rho(res['rho_v015'])} | "
          f"{fmt_range(res['range'])} | {fmt_range(v_range)} | **{res['result']}** | {res['why']} |")
    w("")
    w("### H1 inputs, per process")
    w("")
    w("| lane | run | side | process | 1-min load | dotnet median |")
    w("|---|---|---|---|---|---|")
    for lane, run, s, pairs in h1_detail:
        procs = {r: quartiles(vs)[0] for r, vs in runs[(run, lane)].data.get((s, "dispatch", "dotnet"), {}).items() if r > 0}
        loads = {k[2]: v for k, v in runs[(run, lane)].load.items() if k[0] == s and k[1] == "click" and k[2]}
        for r in sorted(set(procs) | set(loads)):
            ld = ("**unavailable**" if loads[r] is None else str(loads[r])) if r in loads else "**none**"
            md = fixed(procs[r]) if r in procs else "**none**"
            w(f"| {lane} | {run} | {s} | {r} | {ld} | {md} |")
    w("")
    return "\n".join(out), verdict_rows, h1_states


# ---------------------------------------------------------------- self-test


def write_fixture(d, metas, with_load, unavailable=None, extra_proc_row=False):
    """A small input directory in PerfReport's layout: boot runs 0..30, dispatch dotnet runs 0..7 of 5 clicks."""
    os.makedirs(d)
    samples = {}
    for si, s in enumerate(SIDES):
        samples[(s, "boot", "total")] = {r: [Decimal(1000 + r)] for r in range(31)}
        # HEAD's dotnet median rises with run, so with loads rising with run H1 holds; v015's zigzags.
        level = (lambda r: r) if s == "head" else (lambda r: (3, 5, 1, 7, 2, 6, 4, 0)[r])
        samples[(s, "dispatch", "dotnet")] = {r: [Decimal(level(r)) + Decimal(k) / 100 for k in range(5)] for r in range(8)}
    with open(os.path.join(d, "samples.csv"), "w", encoding="utf-8", newline="\n") as f:
        f.write(",".join(CSV_HEADER) + "\n")
        for (s, metric, part), by_run in samples.items():
            for r, vs in by_run.items():
                for v in vs:
                    f.write(f"{s},{metas[s]['sdk']},{metas[s]['commit']},{metric},{part},{r},{v}\n")
    lines = ["# Perf summary", ""]
    for (s, metric, part), by_run in samples.items():
        vals = [v for r, vs in by_run.items() if r > 0 for v in vs]
        med, q1, q3, iqr = quartiles(vals)
        lines.append(f"| {s} | {metric} | {part} | {len(vals)} | {fixed(med)} | {fixed(q1)} | {fixed(q3)} | {fixed(iqr)} |")
    for (s, metric, part), by_run in samples.items():
        if metric in BOOT_METRICS:
            continue
        for r, vs in by_run.items():
            if r > 0:
                lines.append(f"| {s} | {metric} | {part} | {r} | {len(vs)} | {fixed(quartiles(vs)[0])} |")
    if extra_proc_row:
        lines.append("| head | dispatch | dotnet | 9 | 5 | 1.000 |")
    with open(os.path.join(d, "summary.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    for s in SIDES:
        with open(os.path.join(d, f"meta-{s}.json"), "w", encoding="utf-8") as f:
            json.dump(metas[s], f)
    if with_load:
        with open(os.path.join(d, "load.txt"), "w", encoding="utf-8") as f:
            for s in SIDES:
                q1 = "unavailable: test" if unavailable == (s, None) else "1.00 1.00 1.00"
                f.write(f"t {s} q1 load={q1}\n")
                for r in range(8):
                    load = "unavailable: test" if unavailable == (s, r) else f"{r + 1}.00 1.00 1.00"
                    f.write(f"t {s} click run {r} load={load}\n")


def self_test():
    failures = []

    def eq(name, got, want):
        if got != want:
            failures.append(f"{name}: got {got!r}, want {want!r}")

    D = Decimal
    # Quartiles: type 7.
    eq("quartiles 1..4", quartiles([D(1), D(2), D(3), D(4)]), (D("2.5"), D("1.75"), D("3.25"), D("1.50")))
    eq("fixed rounds half away from zero", fixed(D("0.0005")), "0.001")
    # Spearman: ties take average ranks; sqrt(0.9) for this case.
    eq("average ranks", average_ranks([1, 2, 2, 3]), [1.0, 2.5, 2.5, 4.0])
    eq("spearman with ties", spearman([1, 2, 2, 3], [1, 2, 3, 4]), D("0.948683298051"))
    eq("spearman perfect", spearman([1, 2, 3], [3, 4, 9]), D("1.0"))
    eq("spearman flat", spearman([1, 1, 1], [1, 2, 3]), None)

    def c(mh, ih, mv, iv, nh=30, nv=30):
        return Cmp(nh, D(mh), D(ih), nv, D(mv), D(iv))

    worse, better, noise = c(20, 4, 10, 5), c(10, 4, 20, 5), c(12, 4, 10, 5)
    ph_up, ph_down = c(11, 1, 10, 1), c(9, 1, 10, 1)

    # The per-run rule and its boundaries: the larger IQR counts, equal is not more.
    eq("call worse", worse.call(), "worse")
    eq("call better", better.call(), "better")
    eq("call noise", noise.call(), "noise")
    eq("delta equal to larger IQR is noise", c(15, 4, 10, 5).call(), "noise")
    eq("delta just above larger IQR is worse", c("15.001", 4, 10, 5).call(), "worse")
    eq("delta above the smaller IQR only is noise", c("14.5", 4, 10, 5).call(), "noise")
    eq("mirror: delta equal to larger IQR is noise", c(5, 4, 10, 5).call(), "noise")
    eq("mirror: just above is better", c("4.999", 4, 10, 5).call(), "better")
    eq("head IQR the larger", c("15.5", 6, 10, 5).call(), "noise")

    def st(lane, r1, r2, ph):
        return verdict(lane, [r1, r2], ph)[0]

    eq("android regression", st("android", worse, worse, ph_up), "regression")
    eq("android improvement", st("android", better, better, ph_down), "improvement")
    eq("android no change", st("android", noise, noise, ph_up), "no measurable change")
    eq("noise, opposite signs", st("android", c(12, 4, 10, 5), c(8, 4, 10, 5), ABSENT), "not confirmed")
    eq("noise, one run equal", st("android", c(12, 4, 10, 5), c(10, 4, 10, 5), ABSENT), "not confirmed")
    eq("ios noise, opposite signs", st("ios", c(12, 4, 10, 5), c(8, 4, 10, 5), ABSENT), "not confirmed")
    eq("phone disagrees on regression", st("android", worse, worse, ph_down), "not confirmed")
    eq("phone disagrees on improvement", st("android", better, better, ph_up), "not confirmed")
    eq("phone equal is not the same way", st("android", worse, worse, c(10, 1, 10, 1)), "not confirmed")
    eq("phone absent", st("android", worse, worse, ABSENT), "not confirmed")
    eq("phone absent basis", "waits on the phone" in verdict("android", [worse, worse], ABSENT)[1], True)
    eq("phone n short", st("android", worse, worse, c(11, 1, 10, 1, nh=29)), "setup check failed")
    eq("phone missing row", st("android", worse, worse, MISSING), "setup check failed")
    eq("one run only", st("android", worse, ABSENT, ph_up), "not confirmed")
    eq("one run only, noise", st("android", noise, ABSENT, ph_up), "not confirmed")
    eq("runs disagree", st("android", worse, noise, ph_up), "not confirmed")
    eq("runs opposite", st("android", worse, better, ph_up), "not confirmed")
    eq("ios regression", st("ios", worse, worse, ABSENT), "provisional until 19.7")
    eq("ios improvement", st("ios", better, better, ABSENT), "provisional until 19.7")
    eq("ios no change", st("ios", noise, noise, ABSENT), "no measurable change")
    eq("ios one run", st("ios", worse, ABSENT, ABSENT), "not confirmed")
    eq("n short in a run", st("android", c(20, 4, 10, 5, nv=29), worse, ph_up), "setup check failed")
    eq("row missing in ci-2", st("android", worse, MISSING, ph_up), "setup check failed")
    eq("n exactly 30 counts", st("android", c(20, 4, 10, 5, nh=30, nv=30), worse, ph_up), "regression")

    # H1. Loads span 1..14 (14x); HEAD rises with load (rho 1), v015 does not (rho -0.108).
    loads = [D(x) for x in range(1, 15)]
    up = list(zip(loads, [D(x) for x in range(14)]))
    flat_ = list(zip(loads, [D(x) for x in (5, 3, 7, 1, 6, 2, 8, 4, 5, 3, 7, 1, 6, 2)]))
    down = list(zip(loads, [D(-x) for x in range(14)]))

    def h(hp, vp, expected=14, pooled=2):
        return h1_result(hp, vp, expected, pooled, 2)["result"]

    eq("h1 holds", h(up, flat_), "holds")
    eq("h1 head negative", h(down, flat_), "does not hold")
    eq("h1 v015 too", h(up, up), "does not hold")
    narrow = [(D("10") + D(i) / 10, D(i)) for i in range(14)]  # 10.0 .. 11.3, 1.13x
    eq("h1 untested", h(narrow, flat_), "untested")
    exactly2 = [(D(1) if i < 7 else D(2), D(i)) for i in range(14)]
    eq("h1 range exactly 2x is tested", h(exactly2, flat_), "holds")
    just_under = [(D(1) if i < 7 else D("1.99"), D(i)) for i in range(14)]
    eq("h1 range 1.99x is untested", h(just_under, flat_), "untested")
    eq("h1 short n", h(up[:13], flat_), "setup check failed")
    eq("h1 one run is labelled not final",
       "not final" in h1_result(up[:7], flat_[:7], 7, 1, 2)["why"], True)
    # rho exactly 0.5 sits on the threshold: no ties, sum of d^2 = 10, rho = 1 - 6*10/120.
    half = list(zip([D(1), D(2), D(3), D(4), D(5)], [D(1), D(4), D(2), D(5), D(3)]))
    eq("rho exactly 0.5", spearman([p[0] for p in half], [p[1] for p in half]), D("0.5"))
    eq("h1 rho exactly 0.5 holds", h1_result(half, flat_[:5], 5, 2, 2)["result"], "holds")
    just_below = list(zip([D(1), D(2), D(3), D(4), D(5)], [D(2), D(4), D(1), D(5), D(3)]))  # 0.3
    eq("h1 rho under 0.5 does not hold", h1_result(just_below, flat_[:5], 5, 2, 2)["result"], "does not hold")

    # H1 setup failures: a zero load, an undefined v015 correlation.
    zero = [(D(0) if i == 0 else D(i), D(i)) for i in range(14)]
    eq("h1 zero load", h(zero, flat_), "setup check failed")
    v_flat = [(l, D(1)) for l, _ in flat_]
    eq("h1 v015 rho undefined", h(up, v_flat), "setup check failed")
    eq("h1 head rho undefined", h([(l, D(1)) for l, _ in up], flat_), "setup check failed")

    # Load lines: both formats, and the deliberate `unavailable` line.
    eq("load linux", LOAD_RE.match("t head click run 3 load=2.00 1.15 0.55 7/439 4774").group(4), "2.00")
    eq("load macos", LOAD_RE.match("t v015 click run 3 load={ 139.33 247.60 230.46 }").group(4), "139.33")
    m = LOAD_RE.match("t head click run 3 load=unavailable: sysctl exit 1")
    eq("load unavailable parses", (m is not None, m and m.group(4)), (True, None))

    # The analyse() path on fixture trees.
    tmp = tempfile.mkdtemp(prefix="analyse-19.3-selftest-")
    try:
        def tree(name, metas_by_input, unavailable=None, extra_proc_row=False):
            root = os.path.join(tmp, name)
            for label, metas in metas_by_input.items():
                d = os.path.join(root, label) if label == "phone" else os.path.join(root, *label.split("/"))
                write_fixture(d, metas, with_load=label != "phone",
                              unavailable=unavailable if label == "ci-1/android" else None,
                              extra_proc_row=extra_proc_row and label == "ci-1/android")
            return root

        same = {"head": {"sdk": "11.0.100", "commit": "aaa"}, "v015": {"sdk": "10.0.404", "commit": "bbb"}}
        other = {"head": {"sdk": "11.0.100", "commit": "ccc"}, "v015": {"sdk": "10.0.404", "commit": "bbb"}}
        other_sdk = {"head": {"sdk": "11.0.100", "commit": "aaa"}, "v015": {"sdk": "10.0.401", "commit": "bbb"}}
        ci = lambda m1, m2: {"ci-1/android": m1, "ci-1/ios": m1, "ci-2/android": m2, "ci-2/ios": m2}

        def run(root):
            try:
                text, rows, h1 = analyse(root)
                return "ok", rows, h1
            except SetupError as e:
                return "SetupError: " + str(e).splitlines()[0], None, None

        ok = run(tree("same", ci(same, same)))
        eq("analyse matching builds runs", ok[0], "ok")
        eq("analyse matching builds gives verdicts", sorted({r[3] for r in ok[1]}), ["no measurable change"])
        eq("analyse matching builds H1", ok[2], [("android", "holds"), ("ios", "holds")])
        eq("analyse ci-2 head commit differs", run(tree("ci2", ci(same, other)))[0].startswith("SetupError: the inputs measured different builds"), True)
        eq("analyse ci-2 v015 sdk differs", run(tree("ci2sdk", ci(same, other_sdk)))[0].startswith("SetupError: the inputs measured different builds"), True)
        with_phone = dict(ci(same, same), phone=other)
        eq("analyse phone commit differs", run(tree("phone", with_phone))[0].startswith("SetupError: the inputs measured different builds"), True)
        eq("analyse phone matching", run(tree("phoneok", dict(ci(same, same), phone=same)))[0], "ok")
        unav = run(tree("unav", ci(same, same), unavailable=("head", 3)))
        eq("analyse unavailable load needed by H1", unav[2], [("android", "setup check failed"), ("ios", "holds")])
        unav_q1 = run(tree("unavq1", ci(same, same), unavailable=("head", None)))
        eq("analyse unavailable q1 load is ignored", unav_q1[2], [("android", "holds"), ("ios", "holds")])
        extra = run(tree("extra", ci(same, same), extra_proc_row=True))
        eq("analyse extra per-process summary row", extra[0].startswith("SetupError: summary.md self-check failed"), True)
    finally:
        shutil.rmtree(tmp)

    if failures:
        print(f"SELF-TEST FAILED: {len(failures)} check(s)")
        for f in failures:
            print("  " + f)
        return 1
    print("SELF-TEST PASSED")
    return 0


# ---------------------------------------------------------------- main


def main(argv):
    if argv == ["--self-test"]:
        return self_test()
    args = list(argv)
    out = None
    if "--out" in args:
        i = args.index("--out")
        if i + 1 >= len(args):
            print("--out needs a path", file=sys.stderr)
            return 2
        out = args[i + 1]
        del args[i:i + 2]
    if len(args) != 1:
        print(__doc__.strip().splitlines()[2], file=sys.stderr)
        print("usage: analyse-19.3.py <data-root> [--out <file>] | --self-test", file=sys.stderr)
        return 2
    root = args[0]
    try:
        text, rows, h1_states = analyse(root)
    except SetupError as e:
        print(f"ANALYSIS FAILED: {e}", file=sys.stderr)
        return 1
    out = out or os.path.join(root, "analysis.md")
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    counts = {}
    for *_, s in rows:
        counts[s] = counts.get(s, 0) + 1
    print(f"wrote {out}: " + ", ".join(f"{k} {counts[k]}" for k in sorted(counts))
          + "; H1 " + ", ".join(f"{lane} {s}" for lane, s in h1_states))
    failed = [f"{r[0]} {r[1]} {r[2]}" for r in rows if r[3] == "setup check failed"]
    failed += [f"H1 {lane}" for lane, s in h1_states if s == "setup check failed"]
    if failed:
        print("SETUP CHECK FAILED in the written file: " + "; ".join(failed), file=sys.stderr)
        return 3
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
