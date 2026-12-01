# Session State

**Last session:** 2026-12-01
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.3, Baseline run and report, `[status: complete]` on this branch, 2026-12-01. All 14 plan tasks are done and reviewed, and the final whole-branch review's fix wave is in.
**Branch:** `docs/19.3-baseline-run`, PR #749. Another worktree may hold that branch name; if so, work under a local alias and push with `git push origin HEAD:docs/19.3-baseline-run`.
**Frozen measurement head:** `perf/19.3-head` at `8e015ffd`. Never move it; the report's data is tied to it.
**Backport branch:** `perf/v0.15.0-marks` at `c34a5dfc`, which adds the `-PciAbi` port. It is never merged and has no PR.
**Next step:** get PR #749's lanes green on its final head, mark it ready, and merge it (the owner's call). Then start 19.4.

## Current Position

- **The report** is `docs/plans/2026-11-30-phase-19.3-perf-report.md`, and **the record** is `docs/plans/2026-11-30-phase-19.3-record.md`. The data is under `docs/plans/perf-data/2026-11-30-phase-19.3/`: `ci-1/`, `ci-2/`, `phone/`, `bench/`, `net10/` and the generated `analysis.md`.
- **Verdicts:** no Android regression. iOS `dispatch` `total` and `click_to_content` `total` regress in both CI runs and are `provisional until 19.7`, tracked in #753. H1 is untested on Android, because the load range is under 2x, and does not hold on iOS.
- **Standing costs, with proposed readings for 19.4 to decide:**
  - #12, #13 and #575: accept as debt at realistic scale, each with caveats.
  - #13 has a new finding: a tail insert is O(depth²), 16.1 ms per patch at depth 1000.
  - The held-pool half of #575 is open.
- **The .NET 10 run of HEAD could not build:** the libraries' `net11.0` inner builds fail on the .NET 10 SDK. This is filed as #752, so the iOS rows cannot yet be split into an SDK effect and a framework effect.
- **The phone pass** was owner-run, two passes outside `phone-run.ps1`. Every deviation is owner-accepted and listed identically in `phone/README.md`, the report and the record. #751 is closed as superseded. #754 tracks proving `phone-run.ps1` end to end on the next phone pass.
- **The .NET asserted count** is 3048, up from 3038: phone-wrapper facts plus load-sampler facts.
- **Lanes:** at `d26ccf9d`, every PR check was green: ci, android-instrumented 273 and ios 315. The final head after the fix wave still needs its lanes.

## Decisions (owner)

- 2026-11-30: freeze `perf/19.3-head` despite two pre-existing lane flakes. They are fixed in 19.6: #750, a GeneratorRunTests flake, and #395, the iOS split-line count.
- 2026-11-30 and 2026-12-01: the phone pass's deviations are all accepted and recorded.
- 2026-12-01: close #751 as superseded by #749.

## Open Decisions

- None for 19.3. 19.4 decides the #12, #13 and #575 verdicts and works iOS regressions only after 19.7 confirms them.

## Blockers

- None.

## For 19.4

- After #749 merges, re-point the report links in the comments on #12, #13, #575 and #753 from `blob/d26ccf9d…` to the merged commit on main.
- #752 blocks any SDK-versus-framework split.
- #754 should be done on the next phone pass.
- Re-measure #575's idle-pool hop with the interleaved bench before deciding it. The 19.3 figure, 145.634 microseconds, came from fixed-order blocks.

## Recommended Next Step

1. Push, wait for PR #749's lanes, mark it ready, and let the owner merge it. A squash-merge must keep the PR title `docs(19.3): baseline run and report`.
2. Then `resume-work` and `start-next-phase` for 19.4. Standing rules:
   - no Claude signature, `Co-Authored-By` trailer or session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, giving options with one marked (Recommended);
   - execution is subagent-driven, and every dispatch names a model;
   - never `pkill -f`, and never `&` in Bash;
   - run one `dotnet test` at a time.
