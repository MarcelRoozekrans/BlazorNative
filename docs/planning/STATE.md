# Session State

**Last session:** 2026-12-05
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.8, API baseline drain (A5), `[status: complete]` on 2026-12-04. Two phases are left: 19.7, the real-iPhone session, is pending and waits on the owner's device; 19.9, the 1.0 decision, is pending and waits on releases.

## Current Position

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
- **19.7 timing:** it needs the owner with a signed device build and a real iPhone.

## Blockers

- 19.7 waits on the owner's device session.
- 19.9 waits on release *N+1*. Release *N* = v0.23.0 shipped on 2026-12-05.

## Recommended Next Step

1. **Next: design 19.7 now, and execute it later.** The owner chose on 2026-12-05 to design the real-iPhone session ahead of time. Run `start-next-phase`: 19.7 is the first pending phase, it has no design spec, and it routes to brainstorming. The design must name everything the owner has to bring: a signed device build, the iPhone model and iOS version, and the time box. Execution waits until the owner has the device.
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
