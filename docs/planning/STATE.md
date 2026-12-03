# Session State

**Last session:** 2026-12-03
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.5, Android and batch correctness, is `[status: complete]` and **merged**: PR #757, squash `fd71fd5f` on `main`, 2026-12-03. The next phase is 19.6, CI and pin hygiene (#711, #582, #716, #717, #562), `[status: pending]`, with no design yet.
**Branch:** `feat/19.6-ci-and-pin-hygiene`, cut from `main` at `fd71fd5f`. It carries this handoff and the M19 DoD tick for 19.5. No PR yet; the 19.6 work goes on this branch.

## Current Position

- **#757 merged** after three CodeRabbit finding rounds and a fourth, one-line round, all fixed in the loop:
  - Round 3 found that a failed mount whose re-render a #164 abort dropped left a disposed top-level child on the host. **Owner ruling, 2026-12-03:** fix it in the prune, not by narrowing the claim. `PruneDisposedComponents` now sends a RemoveNode for each root-level view of every component it cleans up, at the head of the frame. Pinned by `DroppedBatchDisposedViewsTests`.
  - Every .NET red was re-run on `b2d80ee3`, and the JVM probe red on scratch PR #766, run 47041586985. `docs/pin-standard.md` and the record cite those runs.
  - Round 4: the README's .NET count had not followed `ci.yml`'s 3136; `ReadmeCounts_MatchTheGatesThatAssertThem` caught it. **Owner OK'd a fifth loop round** for it.
- **Counts on `main`:** .NET 3136, JVM 217, Android instrumented 280.
- **Post-merge steps done:** #593, #621 and #600 commented with the fix and the record link at `fd71fd5f`, then closed by hand. No closing keywords were used. The fix is in release PR #745, 0.23.0. The M19 DoD line for them is ticked on this branch.
- **Filed this session:** #765, two iOS simulator XCTest cases that fail intermittently, a notifications schedule and a geolocation denial rc. #757's iOS simulator job was re-run once, on the owner's OK, and passed.

## Open Decisions

- None.

## Blockers

- None.

## Recommended Next Step

1. `resume-work`, then `start-next-phase`: Phase 19.6 is `pending` with no design, so it starts with brainstorming. Its issues are #711, #582, #716, #717 and #562. Consider #765, the flaky iOS lane, as an input to its CI-hygiene scope; it is not on the phase yet.
2. The M19 DoD tick for 19.5 is only on this branch. It reaches `main` with 19.6's PR; read milestone state with that in mind.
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
   - iOS regressions (#753) are worked only after 19.7 confirms them.
