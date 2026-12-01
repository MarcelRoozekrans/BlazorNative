#!/usr/bin/env python3
"""Phase 19.3 verdicts and the H1 test.

Usage:
    python3 -I scripts/perf/analyse-19.3.py <data-root> [--out <file>]
    python3 -I scripts/perf/analyse-19.3.py --self-test

<data-root> is docs/plans/perf-data/2026-11-30-phase-19.3. Under it the script looks for:

    ci-1/{android,ios}/  samples.csv summary.md load.txt meta-head.json meta-v015.json
    ci-2/{android,ios}/  the same, once the second CI run lands
    phone/pass-<n>/      samples.csv summary.md meta-head.json meta-v015.json, one directory per
                         phone pass; load.txt there is never read (the phone cannot test H1)

A missing ci-2 or phone is allowed and is named in the output. A present directory with a
missing file is an error. The output defaults to <data-root>/analysis.md.

Rules, from docs/superpowers/specs/2026-11-30-phase-19.3-design.md, section 5:
- Per CI run, HEAD is worse when its median exceeds v015's by more than the larger of the two
  IQRs, better under the mirror rule, and otherwise inside the noise.
- A row is a regression when both CI runs say worse and, on Android, HEAD's median is above
  v015's in every phone pass. Improvement is the mirror. Both runs inside the noise is no measurable change.
  One run only, or runs that disagree, is not confirmed. An iOS row that would be a regression
  or an improvement is provisional until 19.7.
- H1 holds when HEAD's pooled Spearman rho of per-process dispatch/dotnet median against the
  1-minute load is at least 0.5 and v015's is not; untested when HEAD's pooled load range is
  under 2x.

Medians and IQRs are computed exactly as tools/BlazorNative.PerfReport/Summary.cs computes
them: run 0 excluded, decimal arithmetic, type-7 linear interpolation, printed to 3 decimals
rounding half away from zero. Every row is checked against each run's summary.md before
anything is written, and a mismatch stops the script.

Every input's head and v015 commit and sdk must agree across ci-1, ci-2 and the phone passes;
any difference stops the script, because no verdict holds across different builds. A phone
commit may be an unambiguous prefix of the CI commit, or of a commit in COMMIT_EQUIVALENCE;
sdks must match exactly.

Standard library only. Exit codes:
  0  analysis.md written, every row and H1 cell has a verdict or a waiting state.
  1  a hard failure: bad input layout or file, a summary.md mismatch, or the inputs measured
     different builds. Nothing is written. --self-test also exits 1 when a check fails.
  2  bad usage. Nothing is written.
  3  analysis.md written, but at least one verdict row or H1 cell reads `setup check failed`
     (n under 30 in a CI run or under 20 in a phone pass, a row missing from a run or a pass, an H1 join that dropped a process, an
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
# Phone minimum: the owner's accepted deviation of 2026-11-30 (phone/README.md). The phone passes
# ran -Runs 20, giving 20 boots and 25 clicks per side after run 0, and PerfReport ran with
# --min-runs 20 there. CI stays at MIN_N.
PHONE_MIN_N = 20
SHORT_COMMIT_MIN = 7            # a short commit must have at least this many hex digits
# The phone directories the plan and the owner's deviation provide: exactly these two passes.
# Fewer would let a single pass confirm an Android regression; more, or an alias such as
# pass-01, would be data no one reviewed.
PHONE_PASSES = ("pass-1", "pass-2")
# Accepted build equivalences, per side: a phone commit and the CI commit it stands for.
# 3872b662 is the merge-base of perf/19.3-head with main. phone/README.md records that
# `git diff --stat 3872b662 8e015ffd -- src/ samples/` shows only src/BlazorNative.Jni/build.gradle.kts,
# the CI-only ciAbi property, so the product code is identical. Accepted by the owner on 2026-11-30.
COMMIT_EQUIVALENCE = {
    "head": {"3872b662626b937ef6ec655a6aa20d260f5a1a92": "8e015ffd468e6cb7c022625ae7109e107d430765"},
    "v015": {},
}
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

    def short_n(self, min_n=MIN_N):
        return self.n_head < min_n or self.n_v015 < min_n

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
    phone: ABSENT, or a list of (pass label, Cmp or MISSING), one per phone pass. Ignored on iOS.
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
    if len(phone) != len(PHONE_PASSES):
        return "setup check failed", f"{candidate} in both CI runs; the phone needs {len(PHONE_PASSES)} passes, has {len(phone)}"
    for label, p in phone:
        if p is MISSING:
            return "setup check failed", f"{candidate} in both CI runs; {label} has no samples on one side for this row"
        if p.short_n(PHONE_MIN_N):
            return "setup check failed", f"{candidate} in both CI runs; {label} n under {PHONE_MIN_N}: head {p.n_head}, v015 {p.n_v015}"
    # Direction only: HEAD's median above v015's for a regression, below for an improvement, in every pass.
    ways = [(label, p.med_head > p.med_v015 if kind == "worse" else p.med_head < p.med_v015) for label, p in phone]
    if all(w for _, w in ways):
        return candidate, f"{candidate} in both CI runs and every phone pass points the same way"
    if any(w for _, w in ways):
        agree = ", ".join(label for label, w in ways if w)
        return "not confirmed", f"{candidate} in both CI runs, but the phone passes disagree: only {agree} points the same way"
    return "not confirmed", f"{candidate} in both CI runs, but no phone pass points the same way"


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
    for key in ("sdk", "commit"):
        if not isinstance(m[key], str):
            raise SetupError(f"{path}: {key} must be a string, not {type(m[key]).__name__}")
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
    """One RunData per phone pass, exactly PHONE_PASSES. The pass's load.txt is deliberately not read."""
    d = os.path.join(root, "phone")
    dirs = sorted(name for name in os.listdir(d) if os.path.isdir(os.path.join(d, name)))
    if tuple(dirs) != PHONE_PASSES:
        raise SetupError(f"{d}: needs exactly the directories {', '.join(PHONE_PASSES)}; found {', '.join(dirs) or 'none'}")
    out = []
    for name in PHONE_PASSES:
        pd = os.path.join(d, name)
        metas = {s: read_meta(os.path.join(pd, f"meta-{s}.json")) for s in SIDES}
        files = [os.path.join(pd, n) for n in ("samples.csv", "summary.md", "meta-head.json", "meta-v015.json")]
        out.append(RunData(f"phone/{name}", pd, files[0], files[1], metas, None,
                           "samples.csv, summary.md, meta-head.json, meta-v015.json; load.txt not read", files))
    return out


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


def cell(c, side, min_n=MIN_N):
    if c is ABSENT:
        return "not yet"
    if c is MISSING:
        return "**no samples**"
    n, med, iqr = (c.n_head, c.med_head, c.iqr_head) if side == "head" else (c.n_v015, c.med_v015, c.iqr_v015)
    flag = f" **n<{min_n}**" if n < min_n else ""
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
        body = lf(f.read())
    blob = hashlib.sha1(b"blob %d\0" % len(body) + body).hexdigest()
    here = os.path.dirname(path)
    commit = git("-C", here, "log", "-1", "--format=%H", "--", path)
    head_blob = git("-C", here, "rev-parse", f"HEAD:./{os.path.basename(path)}")
    state = "matches HEAD" if head_blob == blob else "differs from HEAD, uncommitted"
    return f"`scripts/perf/analyse-19.3.py` blob `{blob}`, last committed in `{commit or 'none'}`, working copy {state}"


def resolve_commit(commit, known):
    """The full commit in known that commit names: itself, or its one and only prefix match."""
    if commit in known:
        return commit
    if len(commit) < SHORT_COMMIT_MIN or not re.fullmatch(r"[0-9a-f]+", commit):
        raise SetupError(f"commit {commit} is not a full commit and not a short one of at least {SHORT_COMMIT_MIN} hex digits")
    hits = sorted(k for k in known if k.startswith(commit))
    if not hits:
        raise SetupError(f"commit {commit} is not a prefix of any accepted commit: {', '.join(sorted(known))}")
    if len(hits) > 1:
        raise SetupError(f"commit {commit} is ambiguous: a prefix of {', '.join(hits)}")
    return hits[0]


def check_same_builds(inputs, phone_inputs=None):
    """inputs: {label: {side: meta}} for the CI runs; phone_inputs: the same for the phone passes.

    Each side must have one commit and one sdk across the CI inputs, compared exactly. Each phone
    pass must carry that sdk exactly, and a commit that resolves, through resolve_commit and then
    COMMIT_EQUIVALENCE, to the CI commit. Raise SetupError on any difference; return notes on
    every short commit or equivalence that was used.
    """
    problems, notes = [], []
    for side in SIDES:
        ids = {}
        for label, metas in inputs.items():
            ids.setdefault((metas[side]["commit"], metas[side]["sdk"]), []).append(label)
        if len(ids) > 1:
            seen = "; ".join(f"commit {c} sdk {s} in {', '.join(labels)}" for (c, s), labels in sorted(ids.items()))
            problems.append(f"{side} differs across inputs: {seen}")
            continue
        (ref_commit, ref_sdk), = ids
        equiv = COMMIT_EQUIVALENCE.get(side, {})
        for label, metas in sorted((phone_inputs or {}).items()):
            commit, sdk = metas[side]["commit"], metas[side]["sdk"]
            if sdk != ref_sdk:
                problems.append(f"{side} {label}: sdk {sdk} is not CI's {ref_sdk}")
            try:
                full = resolve_commit(commit, {ref_commit} | set(equiv))
            except SetupError as e:
                problems.append(f"{side} {label}: {e}")
                continue
            # An exact match with CI's commit wins before any equivalence is applied.
            canon = full if full == ref_commit else equiv.get(full, full)
            if canon != ref_commit:
                problems.append(f"{side} {label}: commit {commit} resolves to {canon}, not CI's {ref_commit}")
                continue
            if full != commit:
                notes.append(f"{side} {label}: short commit `{commit}` is the unambiguous prefix of `{full}`")
            if canon != full:
                notes.append(f"{side} {label}: `{full}` accepted as `{canon}` through COMMIT_EQUIVALENCE "
                             "(product code identical; owner's deviation of 2026-11-30, phone/README.md)")
    if problems:
        raise SetupError("the inputs measured different builds, so no verdict can be drawn:\n  " + "\n  ".join(problems))
    return notes


def lf(body):
    """body with every CRLF turned into LF, as git stores a text=auto file, so a hash does not depend on the checkout."""
    return body.replace(b"\r\n", b"\n")


def sha256(path):
    """SHA-256 of the file's content with CRLF normalised to LF: a Windows copy and a clean checkout hash the same."""
    with open(path, "rb") as f:
        return hashlib.sha256(lf(f.read())).hexdigest()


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
    phones = load_phone(root) if os.path.isdir(os.path.join(root, "phone")) else []
    present_runs = [r for r in CI_RUNS if (r, "android") in runs]

    # Setup: every CI run and the phone must measure the same build per side, or no verdict holds.
    inputs = {f"{run}/{lane}": rd.metas for (run, lane), rd in sorted(runs.items())}
    build_notes = check_same_builds(inputs, {pd.label: pd.metas for pd in phones})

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
    if not phones:
        w("- `phone/`: **not yet present**. No Android row can be `regression` or `improvement`; such rows wait on the phone.")
    else:
        for pd in phones:
            w(f"- `{pd.label}/`: present; {pd.layout}.")
        w(f"- Phone minimum n is {PHONE_MIN_N} per side, not {MIN_N}: the owner's accepted deviation of 2026-11-30 "
          "(`phone/README.md`). The passes ran 20 runs, giving 20 boots and 25 clicks per side after run 0, and PerfReport "
          f"ran with --min-runs {PHONE_MIN_N}. CI stays at {MIN_N}.")
        w("- The phone's `load.txt` is not read: H1 uses only CI load, and every phone load line is `unavailable`.")
    for n in build_notes:
        w(f"- Build match: {n}.")
    w("")
    w("| input | side | sdk | commit |")
    w("|---|---|---|---|")
    for (run, lane), rd in sorted(runs.items()):
        for s in SIDES:
            w(f"| {run}/{lane} | {s} | {rd.metas[s]['sdk']} | {rd.metas[s]['commit']} |")
    for pd in phones:
        for s in SIDES:
            w(f"| {pd.label} | {s} | {pd.metas[s]['sdk']} | {pd.metas[s]['commit']} |")
    w("")
    w("| input file | SHA-256, CRLF read as LF |")
    w("|---|---|")
    files = []
    for (run, lane), rd in sorted(runs.items()):
        files += [(f"{run}/{lane}/{n}", os.path.join(rd.directory, n)) for n in ("samples.csv", "summary.md", "load.txt", "meta-head.json", "meta-v015.json")]
    for pd in phones:
        files += [(os.path.relpath(f, root), f) for f in pd.files]
    for label, path in files:
        w(f"| {label} | `{sha256(path)}` |")
    w("")
    checked = sum(rd.checked for rd in runs.values()) + sum(pd.checked for pd in phones)
    w("The hashes read CRLF as LF, as git stores these files, so they are independent of the checkout: an LF and a CRLF copy hash the same. "
      f"Self-check: {checked} figures (every pooled row's n, median, Q1, Q3 and IQR, and every per-process click median) "
      "were recomputed from `samples.csv` and match each input's `summary.md` to its printed precision.")
    w("")

    # Verdict table.
    w("## Verdicts")
    w("")
    w(f"Each cell is `median [IQR] n` in ms, run 0 excluded. A call per run is `worse` when HEAD's median exceeds v015's by more "
      f"than the larger IQR, `better` under the mirror rule, else `noise`. n under {MIN_N} on any side of a CI run gives no call and "
      f"the verdict `setup check failed`. The phone counts only on Android, and only for a `regression` or `improvement` candidate, "
      f"and only for direction: every pass must point the way both CI runs do. A phone pass with n under {PHONE_MIN_N}, a missing "
      "pass or a row missing from a pass voids that candidate with `setup check failed`; a phone not yet present leaves it "
      "`not confirmed`. A row that is `noise` in both CI runs takes no verdict from the phone. Calls use the unrounded values; the table prints 3 decimals.")
    w("")
    w(f"n counts samples, as PerfReport's --min-runs does. Click rows have n 35 from {CLICK_PROCESSES_PER_RUN} processes of 5 clicks "
      "each; the independent processes are listed in the H1 table below.")
    w("")
    phone_cols = [pd.label.split("/")[-1] for pd in phones] or ["phone"]
    w("| lane | metric | part | ci-1 head | ci-1 v015 | ci-1 call | ci-2 head | ci-2 v015 | ci-2 call | "
      + " | ".join(f"{c} head | {c} v015" for c in phone_cols) + " | verdict | basis |")
    w("|" + "---|" * (11 + 2 * len(phone_cols)))
    verdict_rows = []
    for lane in LANES:
        keys = set()
        for (run, ln), rd in runs.items():
            if ln == lane:
                keys |= {(m, p) for (_, m, p) in rd.data}
        if lane == "android":
            for pd in phones:
                keys |= {(m, p) for (_, m, p) in pd.data}
        for metric, part in sorted(keys, key=row_key):
            cmps = [cmp_for(runs.get((run, lane)), metric, part) for run in CI_RUNS]
            ph = [(pd.label, cmp_for(pd, metric, part)) for pd in phones] if (lane == "android" and phones) else ABSENT
            state, basis = verdict(lane, cmps, ph)
            verdict_rows.append((lane, metric, part, state))
            if lane != "android":
                ph_cells = ["n/a", "n/a"] * len(phone_cols)
            elif ph is ABSENT:
                ph_cells = ["not yet", "not yet"]
            else:
                ph_cells = [cell(pc, s, PHONE_MIN_N) for _, pc in ph for s in SIDES]
            w(f"| {lane} | {metric} | {part} | {cell(cmps[0], 'head')} | {cell(cmps[0], 'v015')} | {call_cell(cmps[0])} | "
              f"{cell(cmps[1], 'head')} | {cell(cmps[1], 'v015')} | {call_cell(cmps[1])} | {' | '.join(ph_cells)} | **{state}** | {basis} |")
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


def write_fixture(d, metas, with_load, unavailable=None, extra_proc_row=False, phone_load=False):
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
    if phone_load:
        # The phone's load.txt as the Windows host wrote it: a reason that spills onto a second line.
        with open(os.path.join(d, "load.txt"), "w", encoding="utf-8") as f:
            f.write("t head boot run 0 load=unavailable: The term 'sysctl' is not recognized.\nCheck the spelling.\n")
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
    up1, down1 = c(11, 1, 10, 1), c(9, 1, 10, 1)
    ph_up = [("phone/pass-1", up1), ("phone/pass-2", up1)]
    ph_down = [("phone/pass-1", down1), ("phone/pass-2", down1)]
    ph_split = [("phone/pass-1", up1), ("phone/pass-2", down1)]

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
    eq("phone equal is not the same way", st("android", worse, worse, [("phone/pass-1", up1), ("phone/pass-2", c(10, 1, 10, 1))]), "not confirmed")
    eq("phone passes disagree on regression", st("android", worse, worse, ph_split), "not confirmed")
    eq("phone passes disagree on improvement", st("android", better, better, ph_split), "not confirmed")
    eq("phone passes disagree basis", "phone passes disagree" in verdict("android", [worse, worse], ph_split)[1], True)
    eq("phone one pass is not enough", st("android", worse, worse, [("phone/pass-1", up1)]), "setup check failed")
    eq("phone three passes", st("android", worse, worse, ph_up + [("phone/pass-3", up1)]), "setup check failed")
    eq("phone no pass", st("android", worse, worse, []), "setup check failed")
    eq("phone n exactly 20 counts", st("android", worse, worse, [("phone/pass-1", c(11, 1, 10, 1, nh=20, nv=20)), ("phone/pass-2", up1)]), "regression")
    eq("phone absent", st("android", worse, worse, ABSENT), "not confirmed")
    eq("phone absent basis", "waits on the phone" in verdict("android", [worse, worse], ABSENT)[1], True)
    eq("phone n 19 short", st("android", worse, worse, [("phone/pass-1", up1), ("phone/pass-2", c(11, 1, 10, 1, nh=19))]), "setup check failed")
    eq("phone missing row", st("android", worse, worse, [("phone/pass-1", up1), ("phone/pass-2", MISSING)]), "setup check failed")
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

    # Commit resolution: full, unambiguous prefix, not a prefix, ambiguous, too short.
    def rc(commit, known):
        try:
            return resolve_commit(commit, known)
        except SetupError:
            return "rejected"
    k = {"8e015ffd468e6cb7c022625ae7109e107d430765", "3872b662626b937ef6ec655a6aa20d260f5a1a92"}
    eq("resolve full", rc("8e015ffd468e6cb7c022625ae7109e107d430765", k), "8e015ffd468e6cb7c022625ae7109e107d430765")
    eq("resolve prefix", rc("3872b662", k), "3872b662626b937ef6ec655a6aa20d260f5a1a92")
    eq("resolve short not on the list", rc("deadbeef", k).startswith("rejected"), True)
    eq("resolve non-prefix substring", rc("872b6626", k).startswith("rejected"), True)
    eq("resolve too short", rc("3872b6", k).startswith("rejected"), True)
    eq("resolve ambiguous", rc("abcdef1", {"abcdef1" + "1" * 33, "abcdef1" + "2" * 33}).startswith("rejected"), True)

    # The analyse() path on fixture trees.
    tmp = tempfile.mkdtemp(prefix="analyse-19.3-selftest-")
    try:
        def tree(name, metas_by_input, unavailable=None, extra_proc_row=False):
            root = os.path.join(tmp, name)
            for label, metas in metas_by_input.items():
                d = os.path.join(root, *label.split("/"))
                phone_pass = label.startswith("phone/")
                write_fixture(d, metas, with_load=not phone_pass, phone_load=phone_pass,
                              unavailable=unavailable if label == "ci-1/android" else None,
                              extra_proc_row=extra_proc_row and label == "ci-1/android")
            return root

        H, V = "8e015ffd468e6cb7c022625ae7109e107d430765", "c34a5dfcd4fee18f34577cab35371c2173d5f03c"
        def metas(hc=H, hs="11.0.100", vc=V, vs="10.0.404"):
            return {"head": {"sdk": hs, "commit": hc}, "v015": {"sdk": vs, "commit": vc}}
        same, other, other_sdk = metas(), metas(hc="1" * 40), metas(vs="10.0.401")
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
        def phone(name, m1, m2=None):
            return run(tree(name, dict(ci(same, same), **{"phone/pass-1": m1, "phone/pass-2": m2 or m1})))
        mixed = "SetupError: the inputs measured different builds"
        eq("analyse phone full commits", phone("pfull", same)[0], "ok")
        eq("analyse phone accepted equivalence", phone("pequiv", metas(hc="3872b662", vc="c34a5dfc"))[0], "ok")
        eq("analyse phone equivalence, full form", phone("pequivfull", metas(hc="3872b662626b937ef6ec655a6aa20d260f5a1a92"))[0], "ok")
        eq("analyse phone short commit not on the list", phone("pshort", metas(hc="deadbeef"))[0].startswith(mixed), True)
        eq("analyse phone non-prefix short commit", phone("pnonpre", metas(hc="872b6626"))[0].startswith(mixed), True)
        eq("analyse phone v015 short commit not a prefix", phone("pv015", metas(vc="c34a5dfd"))[0].startswith(mixed), True)
        eq("analyse phone head sdk differs", phone("psdk", metas(hc="3872b662", hs="11.0.101"))[0].startswith(mixed), True)
        eq("analyse phone v015 sdk differs", phone("psdkv", metas(vs="10.0.401"))[0].startswith(mixed), True)
        eq("analyse phone pass-2 differs only", phone("pp2", same, other)[0].startswith(mixed), True)
        eq("analyse phone commit differs", phone("pdiff", other)[0].startswith(mixed), True)
        eq("analyse equivalence not for v015", phone("pv015eq", metas(vc="3872b662"))[0].startswith(mixed), True)
        E = "3872b662626b937ef6ec655a6aa20d260f5a1a92"
        eq("analyse equivalence not between CI runs", run(tree("cieq", ci(same, metas(hc=E))))[0].startswith(mixed), True)
        eq("analyse CI on the equivalence commit, phone exact",
           run(tree("ciexact", dict(ci(metas(hc=E), metas(hc=E)), **{"phone/pass-1": metas(hc="3872b662"), "phone/pass-2": metas(hc=E)})))[0], "ok")
        passes = "SetupError: " + os.path.join(tmp, "{}", "phone") + ": needs exactly the directories"
        eq("analyse one phone pass", run(tree("p1", dict(ci(same, same), **{"phone/pass-1": same})))[0].startswith(passes.format("p1")), True)
        eq("analyse three phone passes", run(tree("p3", dict(ci(same, same), **{"phone/pass-1": same, "phone/pass-2": same, "phone/pass-3": same})))[0].startswith(passes.format("p3")), True)
        eq("analyse phone pass alias", run(tree("palias", dict(ci(same, same), **{"phone/pass-1": same, "phone/pass-01": same, "phone/pass-2": same})))[0].startswith(passes.format("palias")), True)
        eq("analyse phone alias instead of pass-1", run(tree("palias2", dict(ci(same, same), **{"phone/pass-01": same, "phone/pass-2": same})))[0].startswith(passes.format("palias2")), True)
        bad_meta = {"head": {"sdk": "11.0.100", "commit": 3872}, "v015": same["v015"]}
        eq("analyse non-string commit", run(tree("pint", dict(ci(same, same), **{"phone/pass-1": bad_meta, "phone/pass-2": same})))[0].endswith("commit must be a string, not int"), True)
        bad_sdk = {"head": {"sdk": 11.0, "commit": H}, "v015": same["v015"]}
        eq("analyse non-string sdk", run(tree("pflt", ci(bad_sdk, same)))[0].endswith("sdk must be a string, not float"), True)
        unav = run(tree("unav", ci(same, same), unavailable=("head", 3)))
        eq("analyse unavailable load needed by H1", unav[2], [("android", "setup check failed"), ("ios", "holds")])
        unav_q1 = run(tree("unavq1", ci(same, same), unavailable=("head", None)))
        eq("analyse unavailable q1 load is ignored", unav_q1[2], [("android", "holds"), ("ios", "holds")])
        extra = run(tree("extra", ci(same, same), extra_proc_row=True))
        eq("analyse extra per-process summary row", extra[0].startswith("SetupError: summary.md self-check failed"), True)
        # A Windows copy of a file and a clean LF checkout of it hash the same; a real content change does not.
        crlf, lfile, other = (os.path.join(tmp, n) for n in ("crlf.json", "lf.json", "other.json"))
        for path, body in ((crlf, b'{\r\n  "sdk": "11.0.100"\r\n}\r\n'), (lfile, b'{\n  "sdk": "11.0.100"\n}\n'), (other, b'{\n  "sdk": "11.0.101"\n}\n')):
            with open(path, "wb") as f:
                f.write(body)
        eq("hash CRLF equals LF", sha256(crlf), sha256(lfile))
        eq("hash LF is the plain SHA-256", sha256(lfile), hashlib.sha256(b'{\n  "sdk": "11.0.100"\n}\n').hexdigest())
        eq("hash content change differs", sha256(lfile) != sha256(other), True)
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
