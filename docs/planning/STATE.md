# Session State

**Last session:** 2026-12-07
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.7, real-iPhone session, `[status: active]` since 2026-12-06. Part 1 (Tasks 1 to 9) is implemented, fix rounds 1 to 9 are done and every lane is green on `826e5832`; Swift mutant reds, a round-9 re-review and the PR handover remain. Tasks 10 and 11 wait on the maintainer's sessions. 19.8 is complete (2026-12-04). 19.9, the 1.0 decision, is pending and waits on 19.7 and release *N+1*.

## Handoff 2026-12-07: finish 19.7 Part 1

- **Branch:** `feat/19.7-device-kit` at `826e5832`, draft PR #785. The local worktree branch is `feat/19.7-device-kit-wt` in the `bridge-cse_01RwoARguk9MRsFq94qttLjs` worktree; push with `git push origin HEAD:feat/19.7-device-kit`.
- **SDD ledger:** `.superpowers/sdd/2026-12-05-phase-19.7-real-iphone-session/` in that worktree, git-ignored, read by absolute path. `progress.md` is the log, `final-fix-report.md` has rounds 1 to 9, the briefs are `round-6-brief.md` to `round-9-brief.md`. Every `Ruling:` line in `progress.md` and `final-fix-report.md` must be reported to the owner at the end, with its cost-if-wrong.
- **Done since the 2026-12-06 handoff:**
  - Round 6: the Windows `build-test` red was the test's fake xcrun. `pwsh -File` splits `--stdout=C:\...` at the drive colon; the fake now reads its raw arguments. Finding 21 gave the simulator's simctl calls bounds from one table.
  - Finding 22: the DT-mode mirror drops `OSLogType.debug`, so BNPERF marks never reached the console. Owner rulings:
    - 2026-12-06: a logging profile. That rested on my false premise: Apple documents `com.apple.system.logging` as macOS only.
    - 2026-12-07, which replaces it: under `OS_ACTIVITY_DT_MODE`, BnPerfMark writes each mark straight to fd 2 instead of os_log. This is a product change, with a dated design amendment. The backport `perf/v0.15.0-marks` got a third commit with the same change, now at `f935895c`, and the profile route was removed (round 9).
  - Finding 23: simctl creates no file under the host's `/var/folders` temp folder, so every simulator capture was empty. The capture folder now sits under the run's `-Out` (round 8).
  - Round 9 also fixed review findings I2 (q1's default console must hold at least one line), I3 (`Stop-App` polls bounded by the grace left, a failed poll unknown) and M1 (no host path in the missing-file error).
  - The first green dry run is perf.yml 47708968365 on `cb1d2d8c`. Task 8 Step 4 is done: the screenshots are in `docs/assets/ios-device-kit/`, and the summary is in the record.
  - On `826e5832` everything is green: perf.yml 47758890876 with the fd-2 marks, ios.yml 47758899967 with the new XCTests (322 expected), and ci.yml 47758900177.
  - The .NET count is 3394. The record holds 185 mutants over 33 facts.
  - Cleanup: `scratch/19.7-sim-diag` and the worktrees `/tmp/bn-simdiag` and `/tmp/bn-backport` are deleted. `/tmp/bn-backport9`, branch `t9-backport` at `f935895c`, is pushed and can be removed.
- **Open, in order:**
  1. **Prove the 8 Swift mutants red on ios.yml.** They are listed under "Swift mutants for the controller" in `final-fix-report.md` Round 9: `sw-fd2-drop`, `sw-both`, `sw-always-fd2`, `sw-never-fd2`, `sw-gate-mark`, `sw-gate-bootstart`, `sw-gate-content` and `sw-newline`, all in `BnPerfMark.swift`. Use one ios.yml dispatch from a scratch branch, using the matrix loop recipe in memory `ios-matrix-mutant-loop`. Add each red line to the record's pin-red table, then delete the scratch branch.
  2. **Review round 9.** Run a scoped Opus re-review of `994ab6f6..826e5832` plus backport commit `f935895c`, and fix its findings in-change. When a round ends, the implementer runs the whole `tests/BlazorNative.Runtime.Tests` project once, not just the filter: round 8 missed a PinPopulationTests red.
  3. **Hand the PR over.** Mark PR #785 ready once every check is green on the final head, then let CodeRabbit review it. Phase 19.7 stays `active`: Tasks 10 and 11 wait on the maintainer.
  4. **Report the rulings.** Give the owner every `Ruling:` line from the ledger with its cost-if-wrong. Remove `/tmp/bn-backport9`.
- **Lessons:**
  - CI diagnostics found causes that local tests could not, because the fakes write their own files. Before assuming, check the simulator's behaviour on a scratch branch.
  - The first diag3 dispatch was wasted: it inserted the step after the last `simctl listapps`, which belongs to the skipped `simulator` job. Anchor on the target job's own step name.
  - Workflow job logs are served only once the job completes. Cancel the scratch run after its DIAG step to read them.
  - A premise I gave the owner was false (the iOS logging profile). Verify platform support before offering an option.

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
