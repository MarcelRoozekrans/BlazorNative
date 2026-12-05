# Session State

**Last session:** 2026-12-05
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.7, real-iPhone session, `[status: pending]`. Its design is approved (2026-12-05); its plan is not written yet. 19.8 is complete (2026-12-04). 19.9, the 1.0 decision, is pending and waits on 19.7 and release *N+1*.

## Current Position

- **19.7 design approved, 2026-12-05.** Spec: `docs/superpowers/specs/2026-12-05-phase-19.7-design.md`, on branch `docs/19.7-design` (cut from `main`, no PR yet). Rulings from the brainstorm, all recorded in the spec:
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

1. **Next: write the 19.7 plan.** Run `start-next-phase`: 19.7 is pending with an approved design and no plan, so it routes to `superpowers:writing-plans` (Surface Infra, no pre-plan hook). Work on branch `docs/19.7-design`. The plan covers Part 1 (prep kit), a wait step for the sessions, and Part 3 (record, verdicts). Do NOT execute it. Then open a docs PR for the spec and plan if the owner wants one. Note: PR #783 (`docs/19.8-release-n`) also edits STATE.md; this branch's STATE.md was started from #783's copy, so whichever merges second resolves a trivial conflict.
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
