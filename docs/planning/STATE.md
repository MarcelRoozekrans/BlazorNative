# Session State

**Last session:** 2026-12-04
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.6, CI and pin hygiene, `[status: complete]` on 2026-12-04. The next phase is 19.7, the real-iPhone session, which is `[status: pending]` and has no design yet.

## Current Position

- **19.6 is merged and closed.** PR #768 was squash-merged as `f2884d0d` on 2026-12-04. The PR carried 66 commits; every lane passed at attempt 1 on the final head `34e6b2ef`.
  - The issues #711, #582, #716, #562, #765 and #717 each got a comment with the record link at the merge commit, then were closed as completed. #717's six structural cells are the owner-accepted remainder written on the issue.
  - The M19 DoD line for #711, #582, #716, #717 and #562 is ticked in `docs/planning/MILESTONE.md`.
  - Record: `docs/plans/2026-12-03-phase-19.6-record.md`.
- **How #768 landed.** Two CodeRabbit full reviews found real doc contradictions: four in the first, one in the second. All five were fixed and their threads resolved. CodeRabbit skips incremental pushes and was rate-limited, so its CHANGES_REQUESTED could not clear itself.
  - The owner chose to dismiss the stale reviews and merge with `--admin`. The `Main` ruleset requires 1 approving review, and CodeRabbit's approval used to be what met that rule.
  - One fix commit's body said "closes" followed by #562. The force-push to reword it was denied, so the merge passed an explicit squash body with that phrase reworded. That body was checked by `scripts/commit-parse-check/check.js`.
- **Open items that follow from 19.6:**
  - #769: the iOS notifications schedule flake, split from #765.
  - #770: the iOS `BnImagePolishMapperTests` flake.
  - Release PR #745 (0.23.0) is still open. It is the owner's call.

## Open Decisions

- **19.7 timing:** 19.7 needs the owner with a signed device build and a real iPhone. It cannot start without the owner's session.
- **19.8 vs 19.7 order:** 19.8, the A5 drain, does not depend on 19.7. It must land early enough that a release cycle passes before 19.9.

## Blockers

- None for 19.8. 19.7 waits on the owner's device session.

## Recommended Next Step

1. Run `start-next-phase`. 19.7 is the first pending phase and has no design spec, so it routes to brainstorming. Ask the owner first whether a device session is available now; if not, propose starting 19.8 instead.
2. **Standing rules:**
   - No Claude signature, no `Co-Authored-By` trailer and no session link.
   - No closing keywords in PR bodies or commit messages; grep both before merging. The repo's squash body is `COMMIT_MESSAGES`, so one commit's keyword reaches `main`.
   - Ask with AskUserQuestion, with one option marked (Recommended).
   - Execution is subagent-driven, and every dispatch names its model.
   - Subagents never push, never dispatch CI and never run a full suite.
   - Never `pkill -f`, and never `&` in Bash.
   - A change to `ci.yml`'s .NET count also changes the README row.
   - iOS regressions (#753) wait for 19.7.
   - Release PR #745 is the owner's call.
