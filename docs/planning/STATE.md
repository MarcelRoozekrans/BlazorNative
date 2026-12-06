# Session State

**Last session:** 2026-12-06
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.7, real-iPhone session, `[status: active]` since 2026-12-06. Part 1 (Tasks 1 to 9) is implemented and in its final fix loop. Tasks 10 and 11 wait on the maintainer's sessions. 19.8 is complete (2026-12-04). 19.9, the 1.0 decision, is pending and waits on 19.7 and release *N+1*.

## Handoff 2026-12-06: finish 19.7 Part 1

- **Branch:** `feat/19.7-device-kit` at `c0bcf415`, draft PR #785. The local worktree branch is named `feat/19.7-device-kit-wt` because another idle worktree holds the name, so push with `git push origin HEAD:feat/19.7-device-kit`.
- **SDD ledger:** `.superpowers/sdd/2026-12-05-phase-19.7-real-iphone-session/progress.md`, in the `bridge-cse_01RwoARguk9MRsFq94qttLjs` worktree. It is git-ignored, so read it by absolute path. Fix rounds are in `final-fix-report.md` and the findings in `final-findings.md`. Every `Ruling:` line in the ledger must be reported to the owner at the end.
- **Done:**
  - Tasks 1 to 9, each task-reviewed.
  - The final whole-branch review, then fix rounds 1 to 5 covering findings 1 to 20 and the residuals.
  - The backport `perf/v0.15.0-marks` is at `2f95489e`.
  - `build-ios-device` is green for both sides. First proven in run 47640338434.
  - The .NET count is 3384, with the README twin.
  - The record `docs/plans/2026-12-06-phase-19.7-record.md` holds the pin-red table: 121 mutants.
  - Filed #786: `AGENTS.md` states a stale count.
- **Open, in order:**
  1. **Windows `build-test`.** ci.yml run 47674904786 on `c0bcf415`: `SimulatorStart_PassesTheEnvironment_KeepsThePid_AndCleansUp` fails on Windows only, with "Collections differ at pos 0", on both TFMs. Read the full message with `gh run view 47674904786 --log-failed`, fix the root cause and keep the test unskipped. The other two Windows failures are fixed.
  2. **Finding 21, the simulator dry run.** perf.yml `device-kit-dryrun` has failed on every dispatch, most recently run 47668707340, each time with a simctl call timing out after a launch. The scratch diagnostic, run 47674339222 on branch `scratch/19.7-sim-diag`, settled the cause:
     - With `OS_ACTIVITY_DT_MODE=YES` and `BN_LOG_LEVEL=Verbose`, `simctl spawn launchctl list` takes 14 s and `simctl terminate` takes 26 s.
     - Plain and DT-mode-only launches take about 1 s.
     - The `--stdout/--stderr` files do fill: 25 KB of stderr.
     - The fix is generous simulator bounds, such as 90 s for terminate and launchctl and a matching capture budget, with pins.
  3. **Re-dispatch and record.** Re-dispatch `perf.yml` with `ios_device_kit=true` until all four jobs pass. Then do Task 8 Step 4: commit `layout.png`, `scroll.png` and `image.png` from artifact `device-kit-dryrun` under `docs/assets/ios-device-kit/`, and add the dry run's `summary.md` to the record.
  4. **Review the fixes.** Run a scoped re-review of rounds 5 and 21, on Opus.
  5. **Clean up the scratch work.** Delete branch `scratch/19.7-sim-diag` and the worktrees `/tmp/bn-simdiag` and `/tmp/bn-backport`.
  6. **Hand the PR over.** Mark PR #785 ready when every check is green, then let CodeRabbit review it. Phase 19.7 stays `active`: Tasks 10 and 11 remain.
- **Lessons:**
  - Watch the PR's own ci.yml, not only the dispatched perf.yml. Windows `build-test` was red from `7655560e` to `c0bcf415` unnoticed.
  - PowerShell variable names are case-insensitive, so dot-sourcing the collector inside a function rebinds same-named locals.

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
