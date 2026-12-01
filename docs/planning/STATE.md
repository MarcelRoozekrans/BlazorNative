# Session State

**Last session:** 2026-12-01
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.4, Performance fixes, `[status: active]`. The design is approved, the plan is approved, and execution has not started.
**Branch:** `feat/19.4-performance-fixes`. Another worktree holds that branch name, so work detached at the branch tip and push with `git push origin HEAD:feat/19.4-performance-fixes`.
**Spec:** `docs/superpowers/specs/2026-12-01-phase-19.4-design.md` (approved 2026-12-01).
**Plan:** `docs/superpowers/plans/2026-12-01-phase-19.4-performance-fixes.md` (owner confirmed 2026-12-01). No task is started and every box is unticked.
**Frozen measurement head:** `perf/19.3-head` at `8e015ffd`. Never move it.
**Next step:** subagent-driven execution of the plan, from Task 1.

## Current Position

- **Owner's choices, 2026-12-01:**
  - fix all three issues, none accepted as debt:
    - #12: index the slot buckets by component;
    - #13: early exit in `HasHostViewsAfter`, with no memoization;
    - #575: option A, drop `ConfigureAwait(false)` along the host-call chain;
  - #752 stays out of 19.4;
  - the #575 behaviour change, that blocking the render thread on a capability call now deadlocks, is documented in XML remarks and a commit-body note, and ships as a `fix:` with no breaking marker.
- **The #575 re-measure with the interleaved bench is done,** at `2693e0ee`:
  - idle minus control by medians is 150.5 µs, 0.90% of a frame;
  - the paired median is 141.5 µs: 146.7 µs with control first, 140.8 µs with idle first;
  - held pool: 0 of 200 continuations ran before the release;
  - the data is committed at `docs/plans/perf-data/2026-12-01-phase-19.4/before/`.
- **The pass criteria** for the after-measure, and the merge gate, are in the spec's "Pass criteria" and "Merge gate" paragraphs.

## Open Decisions

- None. A shutdown test that has to change in Task 3 goes to the owner (see the plan's Global Constraints).

## Blockers

- None.

## Recommended Next Step

1. `resume-work`, then `start-next-phase`. The phase is active with a plan, so `list-phase-assumptions` comes next. The owner already confirmed the plan on 2026-12-01, so go straight to `superpowers:subagent-driven-development` from Task 1.
2. Every dispatch names its model: Tasks 1 and 2 on sonnet, Task 3 on opus. Tasks 4 and 5 are the controller's.
3. Standing rules:
   - no Claude signature, `Co-Authored-By` trailer or session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, giving options with one marked (Recommended);
   - subagents never dispatch CI and never run test suites in parallel;
   - never `pkill -f`, and never `&` in Bash;
   - run one `dotnet test` at a time;
   - iOS regressions (#753) are worked only after 19.7 confirms them.
