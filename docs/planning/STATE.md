# Session State

**Last session:** 2026-12-02
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.4, Performance fixes, is `[status: complete]` (2026-12-02). Next is 19.5, Android and batch correctness, `[status: pending]`, with no design spec and no plan yet.
**Branch:** `feat/19.5-android-batch-correctness`, cut from `main` at `8f63d757`. It starts with the 19.4 close-out commits and this handoff. No PR is open for it yet.

## Current Position

- **PR #756 merged** on 2026-12-02 as `8f63d757`, after 23 green checks and a CodeRabbit approval at `f8121e69`.
- **#12, #13 and #575 are closed**, each with a comment giving the before and after figures and linking `docs/plans/2026-12-01-phase-19.4-record.md` at the merge commit.
- **19.4 close-out, on this branch:**
  - the record states the owner's rulings and the issue closures;
  - the plan's 30 boxes are ticked;
  - ROADMAP.md and MILESTONE.md show 19.4 complete;
  - the M19 DoD line for regressions carries a progress note but stays open, because the two iOS rows in #753 stay provisional until 19.7.
- **Owner decisions of 2026-12-02:**
  1. #12 is judged on the `bucket-scan` series. No follow-up issue for the `List.Remove` cost in `cleanup`.
  2. The owner adds the "### Behaviour changes" entry to the release PR's `CHANGELOG.md` by hand: a capability call's result now resumes on the caller's context, and blocking the render thread on one deadlocks.
- **Still open from 19.4:** #755. Fetch results still hop through the pool; it needs an owner decision.

## Open Decisions

- None pending. 19.5's design questions come up in its brainstorm, including the one the ROADMAP names: for #593, a pinned fix or documenting the drop where consumers read it.

## Blockers

- None.

## Recommended Next Step

1. `resume-work`, then `start-next-phase`. It routes 19.5, which is `pending` with no spec, to `superpowers:brainstorming` at phase scope. The spec goes to `docs/superpowers/specs/2026-12-02-phase-19.5-design.md` (date of writing), with `**Surface:** Backend`.
2. Scope from ROADMAP.md: fix #621, the orphaned secure-storage prompt denial, and pin #600, the biometrics completion on a stopped Activity, each with a pin that reds without the fix. For #593, a faulted batch's dropped remove patches, the owner chooses a pinned fix or documenting the drop.
3. Read the memories on Android Activity traps before designing, especially `phase-18.3-lessons.md` (BiometricPrompt on a saved-state Activity) and `phase-18.4-lessons.md`.
4. Standing rules:
   - no Claude signature, `Co-Authored-By` trailer or session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, with one option marked (Recommended);
   - execution is subagent-driven, and every dispatch names its model;
   - subagents never dispatch CI and never run test suites in parallel;
   - never `pkill -f`, and never `&` in Bash;
   - run one `dotnet test` at a time;
   - iOS regressions (#753) are worked only after 19.7 confirms them;
   - JVM and Swift cannot compile on Linux, so open a draft PR early for the device lanes.
