# Session State

**Last session:** 2026-11-30
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.3, Baseline run and report, `[status: active]`. The design is approved, the plan is written and confirmed, and no task has started.
**Branch:** `docs/19.3-baseline-run`, cut from origin/main at 3872b662. It holds the handoff, the design, the plan and this state. There is no PR yet; Task 5 opens it as a draft.
**Backport branch:** `perf/v0.15.0-marks` at 4532a353. It is never merged and has no PR. Task 2 adds a commit to it.
**Next step:** execute the plan, subagent-driven, starting at Task 1.

## Current Position

- **The design** is `docs/superpowers/specs/2026-11-30-phase-19.3-design.md`, `**Status:** approved 2026-11-30`.
- **The plan** is `docs/superpowers/plans/2026-11-30-phase-19.3-baseline-run.md`, with 14 tasks. The owner confirmed it on 2026-11-30, after one question about the phone, which is settled below.
- ROADMAP.md has the plan line, and 19.3 is `[status: active]` there and `[active]` in MILESTONE.md.

## Decisions (owner, 2026-11-30)

The design spec records all of these.

1. **Two CI runs plus the phone.** `perf.yml` runs twice at `runs` 30, at least 6 hours apart.
2. **The phone pass is run by the owner on their own PC or laptop,** with the phone on USB, using `scripts/perf/phone-run.ps1`, which Task 4 writes. No Claude session connects to the phone. The owner commits or sends back the output folder.
3. **#744 is closed** with two reasons:
   - q1's default-level click phase already proves the runtime starts at the default level;
   - a readiness record would contradict the "silent below Warn" rule in the DoD.

   The issue is closed in Task 13, not earlier.
4. **#12, #13 and #575 get a .NET cost harness**, `tests/BlazorNative.PerfBench` (Task 6, opus). It measures HEAD only.
5. **The phone's APKs come from new arm64 jobs in `perf.yml`** (Task 3), via a `-PciAbi` Gradle property on main (Task 1) and on the backport (Task 2). The CI APKs are x86_64-only.

## Facts the executor needs

- **Hypothesis H1:** HEAD's dispatch `dotnet` part is the render-thread hop. At v0.15.0, `DispatchEventCore` ran the handler on an `InlineDispatcher`. HEAD calls `Dispatcher.InvokeAsync(DispatchSyncPart)` and blocks until it returns (`Exports.cs:580`). The report tests H1 against `load.txt`.
- **The SDKs differ:** HEAD builds on .NET 11.0.100 and the backport on 10.0.401. A .NET 10 run of HEAD (`head_sdk`) is required for any regression the report calls real (Task 11).
- **The worktree:** `docs/19.3-baseline-run` is also checked out in another, idle worktree, `bridge-cse_01RwoARgoRsvyPAPAFUtrZU6`. This session worked detached and pushed with `git push origin HEAD:docs/19.3-baseline-run`. A new session in its own worktree should do the same, or check out the branch if it is free.
- **The CI asserted counts at the start:** .NET 3038, android-instrumented 273, ios 315. The backport lanes are android-instrumented 226 and ios 270.

## Open Decisions

- None.

## Blockers

- None. Task 8 waits on the owner's phone pass, but Tasks 9 to 11 do not wait for it.

## Recommended Next Step

1. Run `resume-work`, then `start-next-phase`. 19.3 is active with a plan, so execute it with `superpowers:subagent-driven-development`, from Task 1.
2. Standing rules:
   - no Claude signature, `Co-Authored-By` trailer or session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, giving options with one marked (Recommended);
   - name a model on every dispatch: sonnet by default, opus where the plan says so;
   - never `pkill -f`, and never `&` in Bash;
   - one `dotnet test` at a time;
   - subagents never dispatch CI or run suites in parallel: the controller does.
