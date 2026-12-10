# Session State

**Last session:** 2026-12-07
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.7, real-iPhone session, `[status: active]` since 2026-12-06. Part 1 (Tasks 1 to 9) is implemented, fix rounds 1 to 9 are done and every lane is green on `826e5832`; Swift mutant reds, a round-9 re-review and the PR handover remain. Tasks 10 and 11 wait on the maintainer's sessions. 19.8 is complete (2026-12-04). 19.9, the 1.0 decision, is pending and waits on 19.7 and release *N+1*.

## Handoff 2026-12-07 (evening): 19.7 Part 1 waits on CI and the review

- **Branch:** `feat/19.7-device-kit`, PR #785, **ready for review** (no longer a draft). Local worktree branch `feat/19.7-device-kit-wt` in the `bridge-cse_01RwoARguk9MRsFq94qttLjs` worktree; push with `git push origin HEAD:feat/19.7-device-kit`.
- **SDD ledger:** `.superpowers/sdd/2026-12-05-phase-19.7-real-iphone-session/` in that worktree (git-ignored). `progress.md` is the log; `final-fix-report.md` has rounds 1 to 13; briefs `round-6-brief.md` to `round-13-brief.md`; CodeRabbit's findings in `coderabbit-a029c24c.md`.
- **Done in this session:**
  - All 8 round-9 Swift mutants red on ios.yml 47760956981, and all 5 round-10 mutants on 47763408212, each with an unmutated control. Rows in the record under "Swift mutants on ios.yml". Scratch branches deleted.
  - Opus re-review of `994ab6f6..826e5832` + backport `f935895c`: 1 Important (the device default-console floor passed on devicectl's own lines) + 4 Minor, fixed in round 10. Re-review of round 10: 3 Minor, fixed in round 11.
  - Every check green on `a029c24c`, including perf.yml 47766516934. PR body updated, PR marked ready.
  - CodeRabbit review 6217336489, CHANGES_REQUESTED, 13 findings: 12 fixed in round 12, CR-4822268908 (click quiet wait) declined with a ruling. Every thread has a reply naming the fix commit or the reason.
  - Round 13 fixed a Windows-only red in two round-12 facts: the regex wanted the script path bare, and Windows prints it single-quoted.
  - The .NET count is 3410 (ci.yml and README updated in round 12). The record holds 225 mutants over 41 facts. The XCTest baseline is 322.
  - perf.yml 47896167148 on `0785d883` with `ios_device_kit=true` and `head_sdk=11.0.100` passed: the new head_sdk path of the device build ran.
  - ios on `0785d883` failed only the baseline count, 321 of 322: #395, an interleaved log line. Commented there.
  - `/tmp/bn-backport9` removed; `perf/v0.15.0-marks` is at `f935895c` on origin.
- **Open, in order:**
  1. **CI has not run on the head.** From about 19:27 UTC on 2026-12-07, GitHub Actions created only one run for `02fd2abc`, and it ended `startup_failure`. A docs.yml dispatch, 47900781982, stayed queued with no job. GitHub's status page showed Actions operational, so look at the account's Actions minutes or spending limit. When runs start again, push or re-trigger, and confirm every check on the head. The Windows `build-test` must be green, which proves round 13.
  2. **CodeRabbit's review is still CHANGES_REQUESTED** on `a029c24c`. It does not re-review commits it has seen. Ask it for a review of the new commits, or leave the dismiss-and-admin-merge decision to the owner, as on #784 and #777. Check `reviewDecision` and unresolved threads, not only the checks.
  3. Phase 19.7 stays `active`. Tasks 10 and 11 wait on the external maintainer's sessions. Merging the kit PR is the owner's call.
- **Rulings:** reported to the owner on 2026-12-07; all of them are in the ledger.
- **Lessons:**
  - A container restart killed an implementer mid-round. Its commits survived, and its uncommitted work was saved as a WIP commit, then squashed by the next agent. Check `git status` after any restart.
  - The CI log truncates `Assert.Matches` values at 50 characters, which hid the Windows cause. Round 13's helper prints the whole line.

## Current Position

- **19.7 design approved, 2026-12-05.** Spec: `docs/superpowers/specs/2026-12-05-phase-19.7-design.md`, merged to `main` with the plan in PR #784 as `e518e2c3` on 2026-12-06. CodeRabbit's nine findings on the plan were fixed in the PR; its stale review was dismissed and the PR admin-merged on the owner's decision. Rulings from the brainstorm, all recorded in the spec:
  - The owner has no Mac and no paid Apple Developer Program membership. Signing cannot be skipped.
  - **The external maintainer who ran the September 2026 device test runs 19.7** on their own Mac and iPhone, in two 90-minute sessions (P3, then perf).
  - **P3 bar (owner):** MET from that run if all five items have evidence on the named HEAD and the owner signs off the record. September's run alone still does not count.
  - Perf comes over the `devicectl --console` with `OS_ACTIVITY_DT_MODE`, with no product change; the v0.15.0 backport gets two commits (pump stand-aside, device entitlements); `perf.yml` gains a dispatch-only device-build leg.
  - The plan's first task corrects the M19 design (Decision 6, External Constraints), the ROADMAP/MILESTONE 19.7 goal lines and the criteria file's P3 row with a dated note of these rulings.

- **19.8 is merged.** PR #777 was squash-merged as `319331f3` on 2026-12-04. Every check passed on `9baba98b`. CodeRabbit's single finding, a half-drained pair on a failed write, was fixed and resolved. The stale review was then dismissed and the PR merged with `--admin`, on the owner's decision.
  - Spec: `docs/superpowers/specs/2026-12-04-phase-19.8-design.md`.
  - Plan: `docs/superpowers/plans/2026-12-04-phase-19.8-api-baseline-drain.md`.
  - Record: `docs/plans/2026-12-04-phase-19.8-record.md`. It holds the spike, 26 pin reds, the live CI guard red and the first live drain.
- **What 19.8 built:**
  - `tools/BlazorNative.ApiDrain`.
  - The `api-drain` job in `release-please.yml`. It adds a `chore(api): drain public API baselines` commit to every release PR.
  - A guard step in `build-test`. An ordinary PR may not change a `Shipped.txt`, except to add a header-only one for a new package, and a release PR must be drained.
  - The .NET count is now 3330.
- **The first live drain ran.** `cfa6bf36` is on release PR #745 (0.23.0): Components +128 −296, Core +58, Renderer +17, Runtime +2, Testing +25. On the owner's decision its runs were approved for CI only, and all seven passed. v0.23.0 shipped with it.
- **Filed:** #779. There is no legal path to rename or remove a baselined package. It needs the owner's decision.
- **Still open:** #769 and #770 (iOS flakes); #753 (iOS regressions, waiting for 19.7).

## Open Decisions

- **Release N for A5 is v0.23.0.** #745 was merged on 2026-12-05 as `5427a963`, with the drain commit `cfa6bf36` and green CI, and all seven packages are published (see the 19.8 record). Release *N+1* is the next release; it must ship with every `Shipped.txt` change coming only from its own drain commit.
- **#779:** how a package rename or removal gets through the guard.
- **19.7 timing:** the owner asks the external maintainer for two sessions; the design's "What the maintainer brings" table is the request.

## Blockers

- 19.7 execution waits on the external maintainer's sessions. The prep kit (Part 1) can be built before that.
- 19.9 waits on release *N+1*. Release *N* = v0.23.0 shipped on 2026-12-05.

## Recommended Next Step

1. **Next: execute 19.7 Part 1.** Plan: `docs/superpowers/plans/2026-12-05-phase-19.7-real-iphone-session.md` (on `main`). Run `start-next-phase`: 19.7 is pending with a design and a plan, so it is set active, then `list-phase-assumptions`, then subagent-driven execution of Tasks 1 to 9 on branch `feat/19.7-device-kit` (already cut from `main` at `e518e2c3`; this STATE commit is on it). Tasks 3, 4, 8 and the end of 9 have controller-run push/dispatch steps; Task 10 waits for the maintainer's sessions; Task 11 writes the record. Execution is subagent-driven. Note: PR #783 (`docs/19.8-release-n`) also edits STATE.md; whichever merges second resolves a trivial conflict.
2. 19.9 follows once 19.7 is done and release *N+1* has shipped.
3. **Standing rules:**
   - No Claude signature, `Co-Authored-By` trailer or session link.
   - No closing keywords in a PR body or any commit body. The squash body is `COMMIT_MESSAGES`.
   - Ask with AskUserQuestion, with one option marked (Recommended).
   - Execution is subagent-driven, and every dispatch names its model.
   - Subagents never push and never dispatch CI.
   - One test run at a time.
   - Never `pkill -f`, and never `&` in Bash.
   - A change to `ci.yml`'s .NET count also changes the README row.
   - Release PRs are the owner's call.
