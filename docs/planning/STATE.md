# Session State

**Last session:** 2026-12-02
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.5, Android and batch correctness (#621, #600, #593), is `[status: pending]`. It has an approved design and an approved plan. Execution has not started.
**Branch:** `feat/19.5-android-batch-correctness`. Its tip carries the spec, the plan and this handoff. No PR is open yet.

## Current Position

- **Design approved 2026-12-02:** `docs/superpowers/specs/2026-12-02-phase-19.5-design.md`.
- **Plan approved 2026-12-02:** `docs/superpowers/plans/2026-12-02-phase-19.5-android-batch-correctness.md`. It has 7 tasks, all unticked, and ROADMAP.md links both files.
- **Owner rulings (brainstorm, 2026-12-02):**
  1. #593, strict mode: deliver the faulted batch's frame, then rethrow the fault.
  2. #593, #164 path: the parameter-binding abort keeps aborting with no frame, in strict mode too, and the drop is documented at rc 2.
  3. #593, call sites: they are pruned exactly, by reading the dropped batch's `DisposedEventHandlerIds` from Blazor's internal batch builder. If that accessor cannot bind under NativeAOT, stop and return to the owner. No narrower fallback.
  4. #621: the exact predecessor chain, with the bridge handed over through a `ViewModel` in `MainActivity`.
  5. #600: a per-bridge set of pending `authenticate` requests with an atomic claim, cancelled by the chain's final destroy with `CANCELLED`.
  6. Execution runs subagent-driven in a fresh session.
- **Recon facts the spec relies on**, from Blazor 10 source at `dotnet/aspnetcore` v10.0.0:
  - a strict or #164 rethrow out of `HandleException` abandons the batch in `ProcessRenderQueue`;
  - `_isBatchInProgress` stays true through `InvokeRenderCompletedCalls` and event dispatch, so it is not the parking window by itself;
  - `RenderBatchBuilder` and `ArrayBuilder<T>` are internal.

## Open Decisions

- None. The builder's choices are named in the spec's Open questions section.

## Blockers

- None.

## Recommended Next Step

1. `resume-work`, then `start-next-phase`. It sees 19.5 `pending` with a spec and a plan, so it sets the phase `[status: active]` and commits that, then runs `list-phase-assumptions`. The owner already approved the approach, so present it briefly and go on. Then `superpowers:subagent-driven-development` runs from Task 1.
2. Task 1 first proves the batch-builder accessor builds and publishes, with no new IL warnings. Stop if it does not.
3. Open the draft PR against `main` before dispatching Task 4, the first Kotlin task. Kotlin cannot compile on Linux, so the Kotlin tasks rely on the PR's Android lanes, and the controller produces their reds on scratch commits.
4. Standing rules:
   - no Claude signature, `Co-Authored-By` trailer or session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, with one option marked (Recommended);
   - execution is subagent-driven, and every dispatch names its model;
   - subagents never dispatch CI, never push, and never run test suites in parallel;
   - never `pkill -f`, and never `&` in Bash;
   - run one `dotnet test` at a time;
   - iOS regressions (#753) are worked only after 19.7 confirms them;
   - another worktree holds the branch, so work detached or on a local alias, and push with `git push origin HEAD:feat/19.5-android-batch-correctness`.
