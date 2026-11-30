# Session State

**Last session:** 2026-11-30
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.3, Baseline run and report, `[status: pending]`. It has no design spec yet.
**Branch:** `docs/19.3-baseline-run`, cut from origin/main at 3872b662. It holds only this handoff.
**Backport branch:** `perf/v0.15.0-marks` at 4532a353. It is never merged and has no PR.
**Next step:** brainstorm 19.3's design. Run `resume-work`, then `start-next-phase`, which routes a
pending phase with no spec to brainstorming.

## Current Position

- **19.2 is merged.** PR #740 squash-merged on 2026-11-24 as 7a7ff8aa, and ROADMAP.md on main reads
  19.2 `[status: complete]`, 19.3 `[status: pending]`.
- **Final 19.2 lanes, at 1dd05f01:**
  - ci: .NET 3038.
  - android-instrumented: 273.
  - ios: 315.
  - JVM: 216.
- **CodeRabbit on #740** took three rounds, 36 findings. 33 are fixed and 3 are rejected, with the
  reasons on their threads. One of the rejected findings is filed as #744: iOS q1 has no
  default-level readiness check, and adding one is a product decision.
- **Backport `perf/v0.15.0-marks`** is at 4532a353, which ports the `BnPerfMarks` monotonic-clock fix.
  Its android-instrumented lane is green with 226 (run 45239122674), and its ios lane is green with
  270 (run 45239128173).
- **perf.yml** runs on `workflow_dispatch` only, and the `runs` input must be between 20 and 50. The
  last full run, 45211320588 at 03379cff, predates the collector changes from the CodeRabbit rounds
  and was never re-checked against them, so 19.3 needs a fresh run.
- **Inputs for 19.3:**
  - The record, `docs/plans/2026-11-22-phase-19.2-record.md`. Its "For 19.3" section, the I1 run
    table, and the "CodeRabbit fix wave" section with "Second review" under it.
  - `scripts/perf/README.md`, the collector and report contract.
  - The phase goal in ROADMAP.md: run HEAD and v0.15.0 on the emulator lane, the simulator lane and
    an Android phone, then publish the report and name each real regression and the verdict data for
    #12, #13 and #575. iOS verdicts stay provisional until 19.7.

## Facts for 19.3, from the record

- iOS HEAD dispatch was slow in all 5 click processes of run 45211320588, and v015 was slow in none.
  The macOS runner's load average was 45-318 during that run.
- Android shows no such split.
- Both shells are Debug builds, and .NET is Release NativeAOT.
- The first click of every process is a cold outlier, and it is included in the samples.

## Open Decisions

- The Android phone run needs the owner's device. The brainstorm should settle how and when it
  runs, and with which collector invocation.
- #744, the iOS q1 readiness signal: either add a default-level shell record, or close the issue.

## Blockers

- None.

## Recommended Next Step

1. Run `resume-work`, then `start-next-phase` for 19.3, which goes to brainstorming. The design
   goes in `docs/superpowers/specs/2026-11-30-phase-19.3-design.md`.
2. Standing rules:
   - no Claude signature, `Co-Authored-By` trailer or session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, giving options with one marked (Recommended);
   - execution is subagent-driven, naming a model on every dispatch;
   - never `pkill -f`, and never `&` in Bash;
   - one `dotnet test` at a time, because the test-guard enforces it.
