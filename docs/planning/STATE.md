# Session State

**Last session:** 2026-12-01
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.3, Baseline run and report, `[status: complete]`, merged to `main` as `00071128` (PR #749) on 2026-12-01. Next is 19.4, Performance fixes, `[status: pending]`, with no design spec and no plan yet.
**Branch:** `feat/19.4-performance-fixes`, cut from `main` at `00071128`. It holds only this handoff; 19.4's work goes on it. Another worktree may hold that branch name; if so, work under a local alias and push with `git push origin HEAD:feat/19.4-performance-fixes`.
**Frozen measurement head:** `perf/19.3-head` at `8e015ffd`. Never move it; the 19.3 report's data is tied to it.
**Backport branch:** `perf/v0.15.0-marks` at `c34a5dfc`, which adds the `-PciAbi` port. It is never merged and has no PR.
**Next step:** `resume-work`, then `start-next-phase`, which routes 19.4 to brainstorming because it has no design spec.

## Current Position

- **The 19.3 report** is `docs/plans/2026-11-30-phase-19.3-perf-report.md`, and **the record** is `docs/plans/2026-11-30-phase-19.3-record.md`. The data is under `docs/plans/perf-data/2026-11-30-phase-19.3/`: `ci-1/`, `ci-2/`, `phone/`, `bench/`, `net10/` and the generated `analysis.md`.
- **Verdicts:** no Android regression. iOS `dispatch` `total` and `click_to_content` `total` regress in both CI runs and are `provisional until 19.7`, tracked in #753. H1 is untested on Android, because the load range is under 2x, and does not hold on iOS.
- **Standing costs, with proposed readings for 19.4 to decide:**
  - #12, #13 and #575: accept as debt at realistic scale, each with caveats.
  - #13 has a new finding: a tail insert is O(depth²), 16.1 ms per patch at depth 1000.
  - #575's idle-pool hop, 145.634 microseconds or 0.87% of a frame, came from fixed-order blocks and is marked in the report as not order-controlled. The held-pool half of #575 is open.
- **The PerfBench #575 case changed in #749's review**, after the frozen head:
  - control and idle now run interleaved per repetition;
  - per-repetition timings and order go to `hop-samples.csv` next to `bench.csv`;
  - a late render-thread start can no longer leave a host call pending;
  - a late continuation post to a closed stand-in is dropped and counted;
  - the git call is bounded at 10 s;
  - the case total is still 79.
  - A smoke run on the final code gave idle minus control of about 147 microseconds. It is not committed data.
- **The issue comments** on #12, #13 and #575, and the #753 body, now link the report at `00071128`. The #575 comment carries the order caveat.
- **The .NET 10 run of HEAD could not build** (#752), so the iOS rows cannot yet be split into an SDK effect and a framework effect.
- **The .NET asserted count** is 3048.
- **Lanes at #749's merge head `92725b0a`:** every check green. CodeRabbit approved after six findings were fixed, all in the PR. The iOS simulator lane needed two reruns on earlier heads:
  - #453 recurred: the LAContext cold start took 41.6 s.
  - Once the runner lost its simulator destination ("Unable to find a device matching the provided destination specifier"). That was seen once; no issue is filed. File one if it recurs.

## Decisions (owner)

- 2026-11-30: freeze `perf/19.3-head` despite two pre-existing lane flakes. They are fixed in 19.6: #750, a GeneratorRunTests flake, and #395, the iOS split-line count.
- 2026-11-30 and 2026-12-01: the phone pass's deviations are all accepted and recorded.
- 2026-12-01: close #751 as superseded by #749.
- 2026-12-01: CodeRabbit's fixed-order finding: fix the bench, keep the frozen 19.3 data with a caveat, and re-measure in 19.4. The analysis text was corrected to say the phone voids only a candidate; the verdict logic was kept.

## Open Decisions

- 19.4 decides the #12, #13 and #575 verdicts, each fixed or kept as owner-accepted debt with its measured cost. iOS regressions (#753) are worked only after 19.7 confirms them.

## Blockers

- None.

## For 19.4

- Re-measure #575's idle-pool hop with the interleaved bench, `dotnet run --project tests/BlazorNative.PerfBench -c Release -- --out <dir outside the repo>`, before deciding it.
- #13's tail insert is O(depth²): weigh it in the #13 verdict.
- #752 blocks any SDK-versus-framework split.
- #754 should be done on the next phone pass.
- #453 should be fixed in 19.6: the LAContext warm-up can exceed 40 s on the simulator runner.

## Recommended Next Step

1. `resume-work`, then `start-next-phase` for 19.4. It routes to brainstorming because 19.4 has no design spec. Then writing-plans, list-phase-assumptions and subagent-driven execution.
2. Standing rules:
   - no Claude signature, `Co-Authored-By` trailer or session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, giving options with one marked (Recommended);
   - execution is subagent-driven, and every dispatch names a model;
   - subagents never dispatch CI or run test suites in parallel;
   - never `pkill -f`, and never `&` in Bash;
   - run one `dotnet test` at a time.
