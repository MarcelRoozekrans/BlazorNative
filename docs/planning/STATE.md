# Session State

**Last session:** 2026-12-01
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.4, Performance fixes, `[status: active]`. All five plan tasks are done. PR #756 is open against `main` and waits for the owner's merge.
**Branch:** `feat/19.4-performance-fixes`. Another worktree holds that branch name, so work detached at the branch tip and push with `git push origin HEAD:feat/19.4-performance-fixes`.
**PR:** https://github.com/MarcelRoozekrans/BlazorNative/pull/756, titled "fix(19.4): remove the #12, #13 and #575 performance costs".
**Record:** `docs/plans/2026-12-01-phase-19.4-record.md`. The after-data is in `docs/plans/perf-data/2026-12-01-phase-19.4/after/`.
**Spec:** `docs/superpowers/specs/2026-12-01-phase-19.4-design.md`, approved, then amended on 2026-12-01 with the owner's decisions.
**Plan:** `docs/superpowers/plans/2026-12-01-phase-19.4-performance-fixes.md`. Its boxes are still unticked. Tick them at complete-phase.

## Current Position

- **Verdicts:** #12, #13 and #575 are all fixed and re-measured.
  - #13: the depth-tail ratio fell from 79.9x to 9.3x.
  - #575: 200 of 200 held continuations now run before the release, against 0 of 200 before. The idle minus control paired median fell from 141.5 µs to 9.5 µs.
  - #12: the bucket-scan cost went from 30x to 1.2-1.7x across bucket counts, so it is now flat.
- **CI at `d683fddf`:** 22 checks pass, including Android emulator and iOS simulator. 2 were skipped: deploy and CodeRabbit.
  - `reviewDecision` was still CHANGES_REQUESTED, from CodeRabbit's first review. Both of its threads are fixed in `8539be7b` and `f12f9458`, replied to and resolved.
  - A re-review was requested with "@coderabbitai review".
  - **This STATE commit is a new head**, so the lanes run again on it.
- **The .NET count is 3080:** 3048 before, plus 16 new facts on each of the two target frameworks.
- **Owner decisions of 2026-12-01 (recorded in the spec amendment):**
  1. Keep option A for #575. `BackHoldProbe` now blocks on a capture started inside `Task.Run`.
  2. `ShutdownQuiescenceTests` may change only in comments and message strings.
  3. The "blocking the render thread on this deadlocks" remark goes on `IMobileBridge` and the Device interfaces.
- **Found and fixed during the phase:**
  - Notices keep their pool resume (`resumeOnCaller: false`).
  - The tail check classifies `SlotKind.None` as a view, as the old code did.
  - A host call's token registration is released on completion. Before the fix, it kept a secret's plaintext alive after shutdown.
- **Filed:** #755. Fetch results still hop through the pool; this needs an owner decision.

## Open Decisions

- **The #12 criterion (owner to confirm).** The spec's criterion, "cleanup 1000 within 2x of cleanup 10", misses: it measures 2.3x to 6.1x. The cause is that `cleanup` also times `RemoveComponentSlot`'s `List.Remove`. That call is unchanged and was never part of #12. The controller's ruling is to judge #12 on the `bucket-scan` series, which is flat. The PR body and the record both state this. If the owner rejects the ruling, the next step is a follow-up issue for the list removal.
- **The CHANGELOG for the release containing #756.** release-please renders only commit headers and BREAKING CHANGE notes, so the "Behaviour change" paragraph will not reach the changelog. The owner adds a "### Behaviour changes" entry to the release PR's `CHANGELOG.md` by hand, as for 0.17.0. The entry says: a capability call's result now resumes on the caller's context, and blocking the render thread on one deadlocks.

## Blockers

- None. The PR waits for the owner's merge.

## Recommended Next Step

1. `resume-work`. Do not run `start-next-phase`'s routing for 19.4 until PR #756 is merged.
2. Watch PR #756 on its latest head with ci-watch, Wait stage only: all lanes must be green, and `reviewDecision` must have cleared with no unresolved threads. Fix any new CodeRabbit finding in the PR. When the owner asks "Merged ?", follow the standing approval in memory: update-branch if behind, parse-check, squash-merge, verify.
3. After the merge, finish Task 5 Step 3:
   - comment on #12, #13 and #575 with the before and after figures, linking the record at the merge commit, and close each one;
   - update the M19 DoD line in `docs/planning/MILESTONE.md`.
4. Tick the plan's boxes, run complete-phase for 19.4, then run `start-next-phase`. Next is 19.5, Android and batch correctness: #621, #600 and #593.
5. Standing rules:
   - no Claude signature, `Co-Authored-By` trailer or session link;
   - no closing keywords unless intended;
   - ask with AskUserQuestion, with one option marked (Recommended);
   - subagents never dispatch CI and never run test suites in parallel;
   - never `pkill -f`, and never `&` in Bash;
   - run one `dotnet test` at a time;
   - iOS regressions (#753) are worked only after 19.7 confirms them;
   - execution is subagent-driven, and every dispatch names its model.
