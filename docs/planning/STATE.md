# Session State

**Last session:** 2026-12-02
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.5, Android and batch correctness (#621, #600, #593), is `[status: complete]`. Its code is in PR #757 against `main`, which waits for the owner's merge.
**Branch:** `feat/19.5-android-batch-correctness`. PR #757 is open; it was a draft until the close-out.

## Current Position

- **19.5 executed 2026-12-02**, subagent-driven, 7 tasks:
  - every task passed its review;
  - the final whole-branch review had no Critical findings, and its single fix wave passed its re-review.
- **Record:** `docs/plans/2026-12-02-phase-19.5-record.md`. It holds the fixes, the owner rulings, the reds table, the uncovered patch lines and the known gaps.
- **Counts at the head:** .NET 3126, JVM 217, Android instrumented 280.
- **Owner rulings taken during execution (2026-12-02):**
  1. #593: `Renderer._batchBuilder` is read through a cached `FieldInfo`. On .NET 10 `[UnsafeAccessorType]` cannot type that field, so the rest of the chain stays `[UnsafeAccessor]`. A NativeAOT pin backs it: the JVM `DroppedBatchProbeTest`, which runs on win-x64 only.
  2. #593: a released strict fault keeps skipping `OnAfterRender` for its frame. Pinned by `AReleasedFault_SkipsOnAfterRenderForItsFrame`.
- **Filed:** #759. A strict `OnAfterRender` fault surfaces as `AggregateException`. This predates 19.5, and the fix needs an owner call.

## Open Decisions

- None.

## Blockers

- None. The owner merges #757.

## Recommended Next Step

1. **Before the merge:** check #757's lanes on the final head. Compare each lane's `headSha`, and check `reviewDecision` and the CodeRabbit threads.
2. **After the owner merges #757:** this is plan Task 7 Step 3, ticked ahead in the plan because it runs after the merge.
   - Comment on #593, #621 and #600 with the fix and the record link at the merge commit, then close each one by hand. No closing keywords were used.
   - Update the M19 Definition of Done line for #621, #600 and #593 in `docs/planning/MILESTONE.md`.
   - Confirm that the `fix:` commit appears in the release-please PR.
3. **Then:** `resume-work`, then `start-next-phase`. That is Phase 19.6, CI and pin hygiene (#711, #582, #716, #717, #562), which is `pending`, so it starts with brainstorming.
4. **Standing rules:**
   - no Claude signature, no `Co-Authored-By` trailer and no session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, with one option marked (Recommended);
   - execution is subagent-driven, and every dispatch names its model;
   - subagents never dispatch CI, never push, and never run test suites in parallel;
   - never `pkill -f`, and never `&` in Bash;
   - run one `dotnet test` at a time;
   - iOS regressions (#753) are worked only after 19.7 confirms them.
