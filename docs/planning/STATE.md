# Session State

**Last session:** 2026-12-03
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.6, CI and pin hygiene (#711, #582, #716, #717, #562, plus #765), `[status: pending]`. Its design is **approved 2026-12-03**: `docs/superpowers/specs/2026-12-03-phase-19.6-design.md`. There is no plan yet.
**Branch:** `feat/19.6-ci-and-pin-hygiene`, cut from `main` at `fd71fd5f`. It carries the 19.5 handoff, the M19 DoD tick for 19.5 and the approved 19.6 design. No PR yet. Another worktree may hold the branch: work on a local alias and push with `git push origin HEAD:feat/19.6-ci-and-pin-hygiene`.

## Current Position

- **19.6 brainstorm done.** The owner's decisions are in the design's "Owner decisions" section. In short:
  - #717 is tiered: 30 behavioural cells are re-run and 12 structural cells go in an owner-accepted remainder on #717. The tier list is provisional, and the plan's first red task checks it.
  - #562 closes fully. Floors are not graded.
  - #765 joins the phase, with a root cause and no retry-wrap.
  - #582 uses a checked-in allowlist plus a .NET drift test, and a hit fails the step.
  - #716 makes the trace true (option 1).
  - Everything goes in one PR. Stage 1 lands every edit, Stage 2 takes every red on the frozen code, and there is no split fallback whatever the red count. Fresh sessions take over at batch boundaries (.NET, JVM, Android, iOS).
- **Builder check done.** Its answers are in the design's "Calls made in the design" section.
- **Counts on `main`:** .NET 3136, JVM 217, Android instrumented 280.

## Open Decisions

- None now. Two come back to the owner during the phase: #765 if no cause is found, and the acceptance of #717's remainder list on the issue.

## Blockers

- None.

## Recommended Next Step

1. `resume-work`, then `start-next-phase`. Phase 19.6 is `pending` with an approved design and no plan, and its Surface is Infra, so no pre-plan hook runs.
   - Run `superpowers:writing-plans` to `docs/superpowers/plans/2026-12-03-phase-19.6-ci-and-pin-hygiene.md`, with the `## Checks` section taken from CONVENTIONS.md. Add the `**Plan:**` line and the `**Design:**` line to the 19.6 block in ROADMAP.md.
   - The execution method is already chosen: subagent-driven, per the owner's standing preference. Ask the owner only to review the plan.
   - Then run `list-phase-assumptions`, set the phase `[status: active]`, and execute.
2. The M19 DoD tick for 19.5 is only on this branch. It reaches `main` with 19.6's PR.
3. **Release PR #745** is the owner's call to merge.
4. **Standing rules:**
   - no Claude signature, no `Co-Authored-By` trailer and no session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, with one option marked (Recommended);
   - execution is subagent-driven, and every dispatch names its model;
   - subagents never dispatch CI, never push, and never run test suites;
   - run one `dotnet test` at a time, always as a direct command, never inside a script;
   - never `pkill -f`, and never `&` in Bash;
   - a change to `ci.yml`'s .NET count also changes the README row;
   - iOS regressions (#753) are worked only after 19.7 confirms them;
   - `android-instrumented.yml` is informational, not required, but the M19 DoD needs it green at attempt 1.
