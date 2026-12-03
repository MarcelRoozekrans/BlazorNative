# Session State

**Last session:** 2026-12-02
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.5, Android and batch correctness (#621, #600, #593), is `[status: complete]`. Its code is in PR #757 against `main`. **The owner asked, on 2026-12-02: merge #757 once CI is green and CodeRabbit approves.**
**Branch:** `feat/19.5-android-batch-correctness`. PR #757 is open and ready for review. Another worktree holds the branch, so work detached or on a local alias, and push with `git push origin HEAD:feat/19.5-android-batch-correctness`.

## Current Position

- **19.5 executed 2026-12-02**, subagent-driven, 7 tasks:
  - every task passed its review;
  - the final whole-branch review had no Critical findings, and its single fix wave passed its re-review.
- **Record:** `docs/plans/2026-12-02-phase-19.5-record.md`. It holds the fixes, the owner rulings, the reds table, the uncovered patch lines and the known gaps.
- **Counts at the head:** .NET 3130, JVM 217, Android instrumented 280.
- **Owner rulings taken during execution (2026-12-02):**
  1. #593: `Renderer._batchBuilder` is read through a cached `FieldInfo`. On .NET 10 `[UnsafeAccessorType]` cannot type that field, so the rest of the chain stays `[UnsafeAccessor]`. A NativeAOT pin backs it: the JVM `DroppedBatchProbeTest`, which runs on win-x64 only.
  2. #593: a released strict fault keeps skipping `OnAfterRender` for its frame. Pinned by `AReleasedFault_SkipsOnAfterRenderForItsFrame`.
- **Filed:** #759. A strict `OnAfterRender` fault surfaces as `AggregateException`. This predates 19.5, and the fix needs an owner call.

## Open Decisions

- None.

## Blockers

- None. The owner merges #757.

## Recommended Next Step

1. **Merge loop for #757, in progress.** Use `coderabbit-merge`, then the Merge stage of `ci-watch`.
   - **CodeRabbit:** two finding rounds are fixed and their threads resolved. The last `@coderabbitai review`, at 20:07 UTC on 2026-12-02, was rate-limited without a wait time. Request one review once that hour has passed, unless CodeRabbit has already reviewed the head.
   - **New findings:** verify each one first. Fix the genuine ones with pins and mutation reds, then reply and resolve the thread. If a fix changes `NativeRenderer.cs` or `AndroidShellBridge.kt`, the affected reds in `docs/plans/2026-12-02-phase-19.5-record.md` go stale under pin-standard rule 4. Re-run the .NET reds locally. Re-run the JVM row 4 and the Android rows 26 to 39 on scratch refs: a draft PR with `continue-on-error` on the .NET step for JVM, and `gh workflow run android-instrumented.yml --ref scratch/...` for Android. Then update the record.
   - **Before merging:** compare each lane's `headSha`, and check `reviewDecision` and that no CodeRabbit thread is unresolved. `codecov/patch` is not required, and the record lists its uncovered lines.
   - **Merge** with a squash and an explicit body, through the ci-watch sanitizer.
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
