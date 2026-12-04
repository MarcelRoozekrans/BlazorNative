# BlazorNative — GitHub Project Setup Guide

This document explains how the GitHub project structure (labels, milestones,
issues, branch protection) is created and maintained — ready for community
contributions. Refreshed for the post-3.0e NativeAOT architecture at Phase 4.0.

---

## Prerequisites

**GitHub CLI** — install and authenticate:
```powershell
# Windows
winget install GitHub.cli
gh auth login
```

```bash
# macOS / Linux
brew install gh
gh auth login
```

---

## One-command setup

From the repo root, after pushing to GitHub:

```bash
bash scripts/create-github-issues.sh
```

This creates:
- **37 labels** (phase, type, contributor difficulty)
- **7 milestones** — M1–M3 created **closed** (their descriptions link the
  final-audit docs in `docs/plans/`), M4–M7 open with the ROADMAP one-liners
- **25 open-work issues** (see issue scope below)

---

## Flags

```bash
# Preview what would be created without actually creating anything
# (needs no remote, no auth — prints the full inventory and exits 0)
bash scripts/create-github-issues.sh --dry-run

# Only create labels and milestones, skip issues
bash scripts/create-github-issues.sh --labels-only

# Override the target repo (default: MarcelRoozekrans/BlazorNative)
bash scripts/create-github-issues.sh --repo=OWNER/REPO
```

---

## Label system

### Phase labels

Phase labels map to milestones (see `docs/planning/ROADMAP.md`):

| Label | Colour | Milestone |
|---|---|---|
| `phase/p0` | 🔴 Red | M1 — Runtime boots end-to-end *(complete)* |
| `phase/p1` | 🟠 Orange | M2 — First end-to-end demo on Android *(complete)* |
| `phase/p2` | 🟡 Amber | M3 — Real apps can be built *(complete)* |
| `phase/p3` | 🩷 Pink | M4 — Production-shippable *(complete)* |
| `phase/p4` | 🟨 Cream | M5 — Full platform coverage *(complete)* |
| `phase/p5` | 🟢 Light green | M6 — Real-UI foundation: layout + scroll + image *(in progress)* |
| `phase/p6` | 🔵 Light blue | M7 — Components + Razor |
| `phase/p7` | 🟣 Lavender | M8 — Developer ecosystem |
| `phase/future` | ⚪ Grey | Long-term vision |

The milestones after M5 were **renumbered when M6 opened**: real-UI capability
(layout/scroll/image) was promoted ahead of the developer ecosystem, which moved
from M6 to M8. The table above reflects the renumbering;
`docs/planning/ROADMAP.md` is the source of truth.

Two consequences, recorded rather than silently left to be discovered:

- **M9 (Platform breadth + real device) and M10 (Framework hardening) have no
  phase label yet** — the scheme stops at `phase/p7`. They get one when they
  approach.
- `scripts/create-github-issues.sh` still *creates* `phase/p5`–`phase/p7` with
  their **pre-renumber descriptions** ("M6 — Developer ecosystem", "M7 —
  Framework hardening", "M8 — Enterprise readiness"). The labels themselves are
  already created on the repo, so this only bites on a fresh bootstrap; the
  descriptions want a pass the next time that script is touched.

### Type labels
`type/core` · `type/android` · `type/ios` · `type/renderer` · `type/components` · `type/styling` · `type/navigation` · `type/state` · `type/http` · `type/analyzer` · `type/tooling` · `type/testing` · `type/ci` · `type/docs` · `type/security` · `type/a11y` · `type/i18n` · `type/perf` · `type/memory` · `type/ota` · `type/compliance` · `type/nativeaot` · `type/nuget`

(`type/wit` was retired with the 3.0e architecture collapse; `type/nativeaot`
covers the NativeAOT publish pipeline and C-ABI export surface.)

### Contributor labels
| Label | Meaning |
|---|---|
| `good-first-issue` | Well-scoped, good for newcomers |
| `help-wanted` | Extra attention needed from community |
| `expert-needed` | Requires deep expertise (NativeAOT, Kotlin/JNA, Blazor internals) |
| `spike` | Research / investigation required before implementation |
| `blocked` | Blocked on another issue |

---

## Issue scope: open work only

The script creates issues for **open work only** — no retro-issues for
completed M1–M3 work (those milestones are created closed, and their
descriptions link the audit record):

- **Remaining M4 phases** (4.1–4.5) — one issue each, `phase/p3`, milestone M4,
  body carries the ROADMAP phase line and links the MILESTONE.md DoD.
- **M4 DoD #4 runtime-hardening ledger** — one issue per ledger item
  (`type/core` / `type/perf`): async-handler capture window, dispatch-lane
  starvation, focus/blur wiring, stale-watcher re-attach, RemoveComponent
  bucket scan, TranslateToViewIndex memoization, RouteChanged subscriber
  isolation, allocation-budget test. Phase 4.2 triages each into
  fixed-with-tests or re-ledgered-with-rationale.
- **M5/M6 headline items** — one issue per headline item from the ROADMAP
  one-liners (`phase/p4` / `phase/p5` respectively).

M7/M8 work stays in `docs/BACKLOG.md` until those milestones approach —
this keeps the tracker focused rather than showing 170 open issues on day one.
Community members can request issues be opened for specific backlog items they
want to work on.

---

## GitHub Projects board (manual setup)

After running the script:

1. Go to the repo owner's profile → **Projects** → **New project**
2. Choose **Board** view
3. Name it `BlazorNative Roadmap`
4. Add columns: `Backlog` · `Up Next` · `In Progress` · `Done`
5. Filter by milestone to see each phase separately
6. Pin the board to the repo

---

## Recommended repo settings

### Branch protection (main)

Applied at Phase 4.0 Gate 5, **immediately after the public flip**, via `gh api`.
(Gate 4 deviation, discovered live: branch protection on a *private* repo
requires GitHub Pro on personal accounts — on the free plan it is available
only for public repos. Protection therefore lands right after the repo goes
public, before the phase closes.)

- Require PR before merging (no direct pushes to `main`, admins included)
- Required status checks — named exactly as their job ids. This page names them for
  readability, but the live set is the source of truth; verify it with
  `gh api repos/{owner}/{repo}/branches/main/protection --jq '.required_status_checks.contexts'`
  rather than trusting a count written here.

  From `.github/workflows/ci.yml`:
  - **`build-test`** (windows-latest) — build + analyzers, the .NET test suite,
    the three NativeAOT publishes with ten-export verification, JVM
    `testDebugUnitTest`, consumer smoke, and the `.so` artifact uploads (kept so
    a **human** can download and inspect a build's binaries — **no job consumes
    them**; see the note under `ci.yml`'s three bullets).

    > **Local IL2072 counts: publish from clean.** The publish gates assert
    > **exactly 4** IL2072 trim warnings — but an *incremental* local
    > re-publish can show **0**, because ILC skips trim analysis when its
    > inputs are unchanged since the last publish. That 0 is not drift and
    > not a fix; delete the publish `obj/bin` (or `git clean`) and re-publish
    > to see the real count. CI is unaffected — every run is a clean
    > checkout. (Phase 8.0 review M-2, recorded here.)
  - **`android-build`** (windows-latest, **no `needs:`**) — the **Android
    shell's compile**. It **self-publishes** `linux-bionic-x64` the proven way
    (windows-latest with the pinned NDK) and points the verify/copy chain at its
    own publish tree via `-PciSoDir` — it downloads nothing. Then `gradlew
    compileDebugAndroidTestKotlin`, type-checking `src/androidMain/kotlin`
    (MainActivity, WidgetMapper, YogaLayout) **and** the instrumented
    `androidTest` source set. No emulator is booted; no test is run.
  - **`ios-build`** (ubuntu-latest, **`needs: [ios-build-slice]`**) — since
    Phase 14.4 an **aggregator**, not a compiler. The compiling lives in
    **`ios-build-slice`** (macos-latest), a two-leg matrix over
    `iossimulator-arm64` and `ios-arm64`: each leg publishes its RID, builds the
    pinned Yoga from source **against that leg's SDK**, then runs `xcodebuild
    build-for-testing` (Swift + Objective-C++ compiled, app **and** XCTest bundle
    linked) and asserts the linked binary's `LC_BUILD_VERSION` really names the
    expected platform. No simulator is booted; no test is run. `ios-build` then
    reads the matrix's aggregate result and fails on anything that is not
    `success`, **including a skip**. The check name therefore means what it always
    meant, only stronger: it used to say "the simulator slice compiled" and now
    says "**both** slices compiled". *Which* slices those are is not claimed by the
    aggregator — it is pinned by `IosSliceMatrixDriftTests` inside `build-test`.
  - **`coverage`** (ubuntu-latest, **`needs: [build-test]`**) — ci-baseline's
    coverage gate. It downloads `build-test`'s Cobertura reports, fails below the
    line-coverage floor or when `codecov.yml` would let a coverage drop pass
    quietly, and uploads the reports to Codecov. It runs on Linux because the gate
    supports Linux runners only in v1. Like `ios-build` it carries
    `if: ${{ always() }}` and fails on any `build-test` result that is not
    `success`, including a skip.

  From `.github/workflows/baseline-checks.yml`, which calls ci-baseline's
  `baseline.yml@v1`:
  - **`baseline / gitleaks`**, **`baseline / codeql (csharp)`** and
    **`baseline / nuget-audit`**. Not `baseline / prepare` or `baseline / trivy`.

  From Codecov: **`codecov/project`**, which fails a pull request that lowers
  project coverage by more than 1 percentage point.

  From `.github/workflows/commitlint.yml`:
  - **`pr-title`** (ubuntu-latest) — lints the PR **title** as a conventional-commit
    subject. This repo squash-merges, so that title becomes the commit subject
    release-please reads; the branch's own commit subjects are discarded. Designed
    advisory at Phase 8.6, promoted to required afterward — `commitlint.yml`'s own
    header records the promotion.
  - **`footer-check`** (ubuntu-latest) — `scripts/footer-check.ps1` asserts the PR
    **body**'s own claims agree with what its commits actually say, closing the class
    of bug where a title and body disagree with the diff; since Phase 15.4 it also
    runs the release-notes parse guard (#302). Same promotion history as `pr-title`.
- Require conversation resolution before merging
- No force pushes

> **`ci.yml`'s three compiling contexts run in parallel, and each does its own
> checkout and its own publish** — `pr-title` and `footer-check`, from
> `commitlint.yml`, run in parallel with them too, but read the PR's title and
> commit list rather than checking out and publishing anything. `ci.yml` has
> **two** `needs:` edges. The first, added in Phase
> 14.4: the `ios-build` aggregator on the `ios-build-slice` matrix. It is not an
> artifact hand-off — the aggregator reads a *result*, not a file — and it is safe
> as a required check only because it carries `if: ${{ always() }}` plus an explicit
> result assertion, so it always runs and always reports. (A `needs:`-gated required
> check **without** both of those is a trap: if its dependency fails or is skipped it
> never reports, and the PR wedges forever on "Expected". The `android-build` header
> in `ci.yml` states both halves of that rule.) The second is `coverage` on
> `build-test`, with the same two halves. It is `ci.yml`'s one artifact hand-off:
> it downloads the `coverage-reports` artifact, the Cobertura files `build-test`'s
> .NET tests write. Nothing else in `ci.yml` downloads an artifact: `build-test`'s `.so`
> uploads are there to be downloaded by a *person*, not by a job. The repo's one
> long-standing cross-job artifact hand-off is in `android-instrumented.yml`
> (`publish-so` → `emulator`, the **advisory nightly** lane); `release-please.yml`'s
> `validate` → `push` is the second. *(Phase 8.2 Gate 1 review M-7: this section
> previously described `android-build` as "ubuntu-latest, `needs: build-test`",
> compiling against a `.so` `build-test` uploads. It has never been any of those
> things, and the same false belief is what produced review finding I-3.)*

> **`build-test`, `android-build` and `ios-build`'s REQUIRED check names are
> exactly their job ids**, because none of the three declares a `name:` and none
> of them is a matrix. `ios-build-slice` is **both**: it declares
> `name: ios-build-slice ${{ matrix.leg }} ${{ matrix.rid }}` and reports one check
> per leg, which is exactly why it could not be called `ios-build` — a required
> context that nothing ever reports under that exact name blocks every pull request,
> including the one that renamed it. Its two leg contexts are **not** required.
> `pr-title` and `footer-check`, the other two required contexts, are likewise
> named exactly as their job ids, in `commitlint.yml`.

> **`release.yml` adds no new required check, by design (Phase 8.2).** Its
> `validate` job runs on PRs that touch the release machinery or bump
> `src/Directory.Build.props`, and one of the things it does is ask nuget.org
> whether the version is still free. Making that **required** would put
> nuget.org's availability on the critical path of every such PR — an outage
> would red a required gate on a change that has nothing to do with nuget.org.
> Same posture as the device lanes: `ci.yml`'s three required job ids stay
> unchanged, and their names and contexts are a standing constraint. `pr-title`
> and `footer-check`, from `commitlint.yml`, are a separate pair already
> promoted to required — see above — not a precedent for promoting
> `release.yml`'s `validate`.

Each native shell now has a distinctly-named required compile gate: a red
`android-build` names the Android shell, a red `ios-build` names the iOS shell.
The Android compile used to ride inside `build-test` (PR #81), where an Android
shell that stopped compiling reddened the same check as a .NET build error, a
.NET test failure or a JVM unit-test failure — you could not tell which shell
broke. It was split into `android-build` for that legibility (symmetric with
`ios-build`), and the gate is otherwise identical: *a device is needed to RUN the
instrumented tests, not to COMPILE them*.

#### Why `ios-build` is required and `ios` is not

The AGP 9 migration proved that **an assertion can be green and structurally
unreachable**: `android-instrumented` asserted 111 passing tests while
`src/androidMain/kotlin` — the entire Android shell — was not being compiled at
all, because that lane does not gate PRs. It landed on `main` green. PR #81 closed
it by compiling the instrumented sources inside `build-test`; the M6 audit then
split that gate into its own required job, **`android-build`**, so a red check
names the Android shell directly (see the required-checks list above).

The M6 final audit (finding F1) found the iOS shell in the same hole and deeper:
`build-test` runs on Windows and contains no Apple toolchain, so **no required
check compiled a single line of Swift or Objective-C++**, and `ios.yml` is
advisory. `ios-build` is the mirror of #81's fix — *a device is needed to RUN the
tests, not to COMPILE them* — and it is deliberately the **honest intersection**:
the part with no simulator flake modes, made required. **Execution** stays in
`ios.yml` and stays advisory.

Phase 14.4 widened that intersection rather than changing its shape. The same
argument that made the simulator compile required applies verbatim to the slice
that actually ships: for its whole life until then, `ios-arm64` had **never been
compiled by CI at all** — the first machine to build it was an external
developer's laptop during the September 2026 device run. The compile gate is now
a two-leg matrix, `ios-build-slice`, and `ios-build` aggregates it. Still no
simulator booted, still no test run, still no flake imported.

#### The two advisory lanes, and what promotes them

The instrumented-emulator workflow (`android-instrumented.yml`, nightly
03:00 UTC + manual dispatch) is **informational, not a required check** —
emulator-on-CI has known flake modes; it stays advisory until a stability
baseline exists (several consecutive green nightly runs), at which point it
can be promoted to a required check. Only the device **execution** is advisory:
the Android shell's **compile** is required, in `android-build` (above), exactly
as the iOS shell's compile is required in `ios-build` — which since Phase 14.4
aggregates the `ios-build-slice` matrix — while its simulator **execution** stays
advisory in `ios.yml`. Shape: a `publish-so` job on
windows-latest publishes the linux-bionic-x64 `.so` (same pinned-NDK,
IL2072 and ten-export assertions as `ci.yml`) and hands it as an artifact
to an `emulator` job on ubuntu-latest (KVM), which runs
`connectedAndroidTest -PciSoDir=<artifact dir>` on an API 34 google_apis
x86_64 Pixel 6 image — mirroring the local AVD `blazornative-pixel6-x86_64`
— and asserts the count pinned in the workflow itself (see the provenance
block in `android-instrumented.yml` for the current bar and its history).

The iOS execution workflow (`ios.yml`, `macos-latest`, on `push` to `main` +
manual dispatch — **the `pull_request` trigger was removed in Phase 7.6** on an
owner cost request; PRs keep the REQUIRED `ios-build` compile gate, the phase
process dispatches this lane at every iOS gate, and every merge runs it on
`main`; the workflow header records the condition for restoring the PR trigger)
is likewise **informational, not a required check** — simulator-on-CI has flake
modes (sim boot, test-host launch), so it stays advisory.

Shape, since Phase 14.4: a **two-leg matrix** over the same axes `ci.yml` uses,
with the same field names. Each leg publishes its RID's NativeAOT **static**
archive (the runtime-pack bypass + `NativeLib=Static`; 4 IL2072 + ten-export
`nm -gU` assertions) and assembles the static-embed link inputs
(`bootstrapperdll.o` direct-link + the merged support archive). The
**`iossimulator-arm64`** leg then runs the hosted XCTest suite via
`xcodebuild test` on a runner-selected simulator, asserting the count pinned in
`ios.yml`'s own provenance block. That suite covers the render pin and the
wire-drift guard; the interactive demo (bind/echo, Clear, Theme, Settings⇄Back,
clipboard); the Yoga layer (style parsing, node lifecycle, dirty-on-change,
resize); and — the point of M6 — the **computed-frame assertions** for
`BnLayoutDemo`, `BnScrollDemo` and `BnImageDemo`, which pin *the same numbers* the
Android instrumented lane asserts. (That "same numbers" is itself pinned, in the
required lane, by `ShellFrameTableDriftTests` — see below.)

The **`ios-arm64`** leg stops at `xcodebuild build -sdk iphoneos`: it compiles and links the slice that actually
ships, and runs **nothing** — a device is needed to run, and CI has none.

> **Promotion criteria — and they are now PER LEG, because the two legs have
> different flake profiles.** The stated reason this lane is advisory is
> *simulator* flake: sim boot and test-host launch. **The device leg has none of
> it** — it boots nothing, attaches nothing and runs no test, so the baseline that
> would justify promoting it is a different, and much shorter, bar than the
> simulator leg's.
>
> - **`ios.yml`'s device leg** — it duplicates what `ci.yml`'s
>   `ios-build-slice device ios-arm64` leg proves on every PR, gated through the
>   required `ios-build` aggregator even though the leg's own context is not
>   itself required. Promoting it would
>   add a required check that says nothing new, so the answer is **do not promote
>   it**; keep it as the merge-time re-run.
> - **`ios.yml`'s simulator leg** — this is the one the ≈10-consecutive-green-runs
>   baseline was always about: ~10 consecutive green runs **of that leg** on `main`
>   with no sim-flake reds. Count the leg, not the workflow — a workflow-level
>   count would be satisfied by a device leg that cannot flake, which is exactly
>   the bar this criterion is trying not to be.
>
> Mechanically, promoting a leg means adding its **leg check name** — `${{ matrix.leg }} ${{ matrix.rid }}`
> as `ios.yml` declares it — to the required set, not the workflow name.

> **Phase 14.4 changed no branch-protection setting, and none is pending.** The
> required context `ios-build` still exists and still reports; it simply means
> "both slices compiled" now instead of "the simulator slice compiled". Adding
> `ios-build-slice`'s two leg contexts to the required set is **optional** and can
> happen later or never — `ios-build` already fails if either leg does, including
> if the matrix is skipped entirely.

> **`ios.yml` had no `push` trigger and a `paths:` filter until the M6-audit fix.**
> It therefore never ran on `main` at all, and a PR that broke the Swift shell from
> a non-Apple path (`tests/**`, `scripts/**`, `Directory.Build.props`) did not even
> run the lane. Both are gone. Public-repo macOS minutes are free; the filter bought
> nothing but a blind spot with a green tick on it.

#### The cross-shell contracts live in the required lane

Neither shell's own lane can see the other's source (the Android lane has no Xcode;
the iOS lane has no Gradle). `build-test` can see **both, plus .NET** — it is the
only lane where all three languages are checkout-visible — so every cross-language
contract in this repo is pinned there, as a test that parses the shells' sources as
text:

- `ShellStyleTableDriftTests` — the Yoga style routing tables and the scroll
  ignore-lists (Kotlin ↔ `.mm` ↔ `NativeRenderer`).
- `ShellFrameTableDriftTests` — **the demo pages' canonical frame tables**. Both
  shells declare them in one machine-readable file each
  (`BnDemoFrameTables.kt` / `BnDemoFrameTables.swift`); this demands they be equal,
  number for number. "Identical frames on both platforms" is M6's entire
  architectural claim, and until the audit's finding F2 it was held by careful
  transcription rather than by an invariant.
- `BnImageDemoTests` — the image fixtures' natural pixel sizes, across .NET, the
  Kotlin fixture server and the Swift one.
- The Yoga version pin — asserted equal across `build.gradle.kts`, `ios.yml` and
  `ci.yml`'s own `YOGA_VERSION` (which is what `ios-build-slice` compiles, once
  per leg, against that leg's SDK) and the template's `build.gradle.kts`.

### NuGet trusted publishing — no stored secret

**This repository keeps no NuGet API key.** The `push` job in
`release-please.yml` logs in to nuget.org with its own GitHub OIDC token, using
the `NuGet/login@v1` action, and gets an API key that lasts about an hour. There
is nothing long-lived to mint, rotate or leak, and an expired key can no longer
surface as a 401 on a Release.

**One-time setup, on nuget.org** (avatar → **Trusted Publishing** → **Create**):

| Field | Value | Why |
|---|---|---|
| Repository owner | `MarcelRoozekrans` | the policy matches the OIDC token's repository |
| Repository | `BlazorNative` | |
| Workflow file | `release-please.yml` | the only workflow that pushes; add a second policy for any workflow that ever pushes |
| Environment | (empty) | the workflow uses no GitHub environment |

**One-time setup, on GitHub:** repo → **Settings** → **Secrets and variables** →
**Actions** → **Variables** → add `NUGET_USER`, your nuget.org **profile name**
(not your email address). It is a variable, not a secret: it is not sensitive.
The `push` job also declares `permissions: id-token: write`, which is what lets it
request the OIDC token.

**The standing law, and it is a test rather than a promise:** the login step is
referenced by **exactly one job in exactly one workflow** — `release-please.yml`'s
`push` job, guarded on `needs.release-please.outputs.release_created == 'true'`.
`ReleaseWorkflowPinTests` reds the **required** `build-test` lane if the login
appears in any other workflow, or if a stored-secret reference to the old
`NUGET_API_KEY` ever comes back anywhere under `.github/workflows/`. The audit is
two greps:

```bash
grep -rF 'NuGet/login@' .github/workflows/   # exactly one hit — that hit is the door
grep -rF 'secrets.NUGET_API_KEY' .github/    # no hits — the stored key is gone
```

> **Scoping.** The policy is tied to the repository and the workflow file, with
> no environment, so any run of `release-please.yml` that reaches the `push`
> step can log in. The `push` job is `if:`-guarded on `release_created`, so only
> the release-PR merge gets there. That keeps the owner's law: *the release-PR
> merge is the go*, with no second approval gate.

> **If you are migrating from the old key:** after the first release publishes
> through trusted publishing, delete the `NUGET_API_KEY` repository secret and
> revoke the matching key on nuget.org.

**Phase 8.6 automated everything up to a manual Publish click; the Phase 9.x
re-cut removed that last click too — "auto release of everything".** `release-please`
computes the version, writes `CHANGELOG.md`, and opens a release PR. When you
merge it, release-please cuts the tag and Release, and — in the **same run** — its
`validate` job packs and proves the packages with no key present, then its `push`
job (the one place the NuGet trusted publishing login lives) pushes them to nuget.org.

> **Why the publish had to move into `release-please.yml`.** It used to live in
> `release.yml`, gated on `release: types: [published]`. That never fired:
> release-please cuts the Release with `GITHUB_TOKEN`, and **GitHub does not fire
> workflow triggers for `GITHUB_TOKEN`-created events** (anti-recursion). So the
> Release and tag appeared, `release.yml` never ran, and **nothing ever reached
> nuget.org** — proven live, `v0.1.0` existed while every package 404'd. A human
> clicking Publish used to supply that event (a click is not a `GITHUB_TOKEN`
> action); removing the human removed the trigger. Publishing in the same run,
> gated on release-please's own `release_created` output, needs no second event.
> `release.yml` remains, keyless, as the PR-time validation lane.

**The tag namespace — this is the part to read before you need it:**

| Tag | Means | Publishes? |
|---|---|---|
| `v<semver>` — `v0.1.0` | **package release**, cut by release-please | **the only shape that does** |
| `v<N>.<M>` — `v1.0` … `v8.0` | **legacy milestone** — the namespace was **retired in Phase 8.6** | **never — it is now a RED** |
| `pkg/<semver>` — `pkg/0.1.0` | **legacy package** — 8.2's namespace, **retired in Phase 8.6** | **never — it is now a RED** |

**The two namespaces can never collide, and the reason is arithmetic rather than
convention:** `v<N>.<M>` has two components and **two components is not valid
SemVer**. So `v8.0` can never be a valid `v<semver>` tag — while `v8.0.0` can,
and *should* publish 8.0.0 if this repo ever gets there.

> **⚠ `v8.0` REDS NOW. It used to skip-and-say-so, and that changed on purpose.**
>
> Under Phase 8.2 a Release on `v8.0` announced a milestone and exited green, on
> one stated premise: *"a milestone Release is a legitimate thing the owner may
> do at M8's close."* **Phase 8.6 deleted that premise** — the milestone-tag
> namespace is **retired**, `v1.0`–`v7.0` **were deleted** on **2026-07-17**
> (the last step of 8.6's close; `git ls-remote --tags origin` is now empty, so
> **`git checkout v6.0` fails in a fresh clone** — `docs/planning/ROADMAP.md`'s
> standing note is the place that explains why), and `v8.0` was
> **cancelled** (M8 DoD #6's tag named a ritual, not a result — see
> `docs/plans/2026-07-17-milestone-8-audit-addendum.md`). **No `v<N>.<M>` will
> ever be cut again.** A Release on `v8.0` is no longer a legitimate action;
> **it is a mistake, and a green "nothing was published" would tell you all is
> well after you did something meaningless.**
>
> **The RED never waited for the deletion**, and that is why nothing here
> changed when the tags went. The namespace was retired by *decision*, and the
> classifier reds on the tag's **shape** — so `v8.0` red while all seven tags
> were live, exactly as it does now they are gone. **Retiring a namespace and
> emptying it are two different acts**, and only the first one ever had to have
> happened for this box to be true.

**The ritual — release-please's. You author nothing; the machine writes the
version, the tag and the changelog, and the merge does the rest:**

> Every step below is a **review or a go** — you *merge* work, you *approve* the
> release PR's checks, you *read* the changelog, and you *merge* the release PR.
> That final merge is the whole publish: tag, Release, and nuget.org, in one run.
> There is no draft to publish and no Publish click any more — removing it is the
> "auto release of everything" decision.

1. **Merge PRs with conventional titles.** The PR title becomes main's commit
   subject, and it is the only text release-please ever reads. See *The commit
   contract* below.
2. **release-please opens a release PR** — it bumps the version, writes the
   changelog, and updates **all seven version literals**. Read it; the changelog
   in it is the changelog your consumers get.
3. **Click "Approve workflows to run" on that PR.** **Its checks do not start by
   themselves, and this will look like a stuck PR if you are not expecting it.**
   release-please opens the PR with `GITHUB_TOKEN`, and when a workflow using
   `GITHUB_TOKEN` opens or updates a PR, GitHub creates the resulting runs in an
   **approval-required** state — a banner, and a click by someone with write
   access. **Until you click, `build-test` / `android-build` / `ios-build` have
   not run**, which also means the pin that audits release-please itself
   (`TheManifest_AgreesWithTheProps` — it reds if the manifest bumped and the
   props did not) **has not run either.** The click starts them; they then red a
   bad release PR *before* you can merge it.
   **The same click starts the checks on the drain commit.** On every run that leaves a
   release PR open, the `api-drain` job in `release-please.yml` checks whether the branch is
   already drained, and only if it is not, adds a
   `chore(api): drain public API baselines` commit to it. It moves each
   `src/*/PublicAPI.Unshipped.txt` into its `PublicAPI.Shipped.txt`; the body is one
   `<Package>: +A -R` line per changed package, and as a `chore` it is not in the changelog.
   It is pushed with `GITHUB_TOKEN`, so its runs arrive approval-required too. **When there is anything to
   drain, the PR head you merge must be the drain commit, with its checks green.** When there
   is nothing to drain, there is no drain commit and release-please's own head is the one to
   merge. If the head is release-please's own commit and there is something to drain, the branch is undrained and `build-test` reds by design (the step "API baselines:
   Shipped is release-only, the release PR is drained"). release-please rebuilds the branch on
   every push to `main` and drops the drain commit; the job re-adds it, so wait for the new
   head before approving.
   > **If `api-drain` fails**, the release PR has no drain commit and cannot go green. Read the
   > job's log; the failing step says which case it is:
   >
   > - **Exit code 2 from `check` or `apply` with a drain message.** An orphan `*REMOVED*`
   >   entry, one with no matching `Shipped.txt` line, or a duplicate line. Fix it in
   >   `Unshipped.txt` through an ordinary PR: an ordinary PR may edit `Unshipped.txt`, never an
   >   existing `Shipped.txt`.
   > - **Exit code 2 naming a package directory that holds only one of its two baseline
   >   files.** Add the missing file through an ordinary PR. For a lone `PublicAPI.Unshipped.txt`,
   >   add a `PublicAPI.Shipped.txt` holding only the header line `#nullable enable`. For a lone
   >   `PublicAPI.Shipped.txt`, add a `PublicAPI.Unshipped.txt` holding only that header line.
   > - **Exit code 2 from `check` or `apply` with an IO error** (a file that could not be read
   >   or written). Nothing in the tree is wrong; re-run the workflow.
   > - **The library build fails** (the step "Build every library with a Shipped baseline
   >   against the drained baselines"). The drained baselines do not match the code: an
   >   analyzer error such as RS0016 or RS0017 names the member. Fix the API or its
   >   `Unshipped.txt` entry through an ordinary PR.
   > - **The push is rejected.** The release branch moved under the job, usually because
   >   release-please rebuilt it. Nothing is wrong; re-run the workflow and it drains the new head.
   >
   > A fix merged to `main` re-runs the job with that push. To re-run without waiting for a
   > push, start `release-please.yml` by hand: Actions, release-please, **Run workflow**
   > (its `workflow_dispatch` trigger) on `main`.
   >
   > **A new package** may add its `PublicAPI.Shipped.txt` in an ordinary PR, as long as the
   > file holds only the header line `#nullable enable` (a BOM, a CRLF line ending or a missing
   > final newline is fine).
   > Its API goes in its `PublicAPI.Unshipped.txt` like any other, and the next release
   > drains it. Any other change to a `Shipped.txt` in an ordinary PR (an add with API lines,
   > an edit, a delete) reds `build-test`.
   > **If you never click, nothing breaks — it stalls.** A required check that
   > never ran cannot be satisfied, so the PR cannot merge: no tag, no Release, no
   > publish. **The failure direction is safe.** This is the deliberate price of
   > keeping no stored secret in this repo; a PAT would start the checks
   > automatically and was rejected for being a secret that expires.
4. **Merge the release PR** once it is green. **That merge is the go.** In the
   same `release-please.yml` run it cuts the tag, publishes the Release, and then
   — gated on `release_created` — `validate` packs and proves the seven packages
   with **no key in the run at all**, and only then does `push` log in to nuget.org and
   send them to nuget.org. Watch that run: the check is *"did `push` run?"*, since
   the one quiet failure mode (U8 below) skips `push` rather than reddening it.

**Four things that will otherwise surprise you:**

- **The commit type now MOVES the version — that is new in Phase 8.7.** Under the
  old `1.0.0-preview.N` scheme the version was a *counter*: `fix:`, `feat:` and
  `feat!:` all produced `preview.N+1` and the type changed nothing. **Dropping the
  preview suffix for 0.x turned inference back on.** Measured against
  release-please 17.10.3's own `DefaultVersioningStrategy`, from `0.1.0`:

  | commit | next version |
  |---|---|
  | `fix:` | **0.1.1** |
  | `feat:` | **0.2.0** |
  | `feat!:` | **0.2.0** — *the same as `feat:`* |

  **`feat!:` and `feat:` agree at 0.x, and that is deliberate.** `bump-minor-pre-major`
  keeps a breaking change on the minor while `major < 1` — semver's own rule for
  pre-1.0 — which is what stops a stray `feat!:` from silently shipping `1.0.0`.
  **A mis-typed subject is still cheap** (a patch where a minor belonged, or the
  reverse) and it **can never reach 1.0.0**. What *can* set the version outright is
  a `release-as` footer in a commit **body** — that is `footer-check`'s subject.
- **The tag is a claim; the props wins.** The workflow *asserts* that
  `v0.1.0` matches the props and **never overrides it**. Tag ahead
  of props, props ahead of tag, tag on the wrong commit — all three are RED,
  naming both values. (Overriding via `-p:Version=` would make the packages
  irreproducible from the commit they name; it is banned and pinned.)
- **Recovery from a partial push is an Actions re-run.** Three packages up and
  three failed is recoverable: **re-run the `push` job from the Actions UI** —
  `--skip-duplicate` makes the three that landed no-ops. (Re-running the whole
  `release-please.yml` run works too, but re-running just `push` is enough, and
  it re-uses the feed `validate` already uploaded.)
- **A published version can never be replaced.** nuget.org has **no hard
  delete** — only *unlist*. If a wrong version publishes, the recovery is
  unlist → bump → release again. It is never "fix it and re-push the same
  version". That single fact is why every check runs before the key.

#### ⚠ Graduating to `1.0.0` — and the danger now runs the OTHER way

**Phase 8.7 deleted the trap that used to live here.** Under the old
`1.0.0-preview.N` scheme, reaching `1.0.0` took a `Release-As:` commit **and** a
config change, and stopping at the commit silently re-entered preview. **That
scheme is gone, and its trap went with it.** Graduating is now one move:

| # | The move | Why that is all |
|---|---|---|
| 1 | A commit whose **body** carries a release-as footer naming `1.0.0` | `bump-minor-pre-major` / `bump-patch-for-minor-pre-major` are gated on `major < 1`. **At `1.0.0` they deactivate themselves.** There is nothing to remember and nothing to delete. |

**What changes at graduation is BEHAVIOUR, not config** — and this is the part to
know before you do it. Measured against release-please 17.10.3's own strategy:

```
        0.x (today)              1.0.0 and after
fix:    0.1.0 -> 0.1.1           1.0.0 -> 1.0.1
feat:   0.1.0 -> 0.2.0           1.0.0 -> 1.1.0
feat!:  0.1.0 -> 0.2.0    <--    1.0.0 -> 2.0.0    <-- THIS ONE MOVES
```

**`feat!:` is a minor at 0.x and a major at 1.x.** The day you graduate, the same
commit type starts costing a major version. Nothing warns; it is simply true.

> ### ⚠ **THE REAL HAZARD IS AN ACCIDENTAL GRADUATION, AND IT IS PERMANENT**
>
> **`bump-minor-pre-major: true` is the only thing keeping a `feat!:` off `1.0.0`.**
> Set it to `false` — which is exactly what *"mirror AdoNet.Async"* invites, because
> **the reference really does set it, and this repo mirrors that reference by
> habit** — and the **very next `feat!:` computes `1.0.0`**. Not a proposal you get
> to reconsider: a release PR, and then a version.
>
> **nuget.org has NO hard delete.** An accidental `1.0.0` is permanent — you cannot
> go back to `0.x`, only forward. **The recovery is unlist and keep walking.**
>
> **Nothing catches it.** The manifest and the props would *agree* on `1.0.0`, so
> `TheManifest_AgreesWithTheProps` is happy. The tag and the props would agree, so
> the classifier is happy. **Every pin in this repo stays green while the project
> graduates itself.** This box is the guard, which is why it is here — where the
> person editing that config is standing — and not in a design doc nobody opens.

**The same is true of the footer that does it on purpose.** A release-as footer at
the start of a line in the **last paragraph** of a commit body sets the version
outright — release-please reads it **before** it counts any commit types. It is
**case-insensitive** (measured: lowercase works), so it is easier to write by
accident than it looks. `scripts/footer-check.ps1` is the guard: your body may only
declare that footer if your **PR title names the same version**.

#### What the first Release is actually testing

Honesty about the machinery, because **the release mechanism is the one thing in
this repo that cannot be tested by using it** — there is no key, no throwaway
registry, and no publish until you publish. Everything provable is proven on
every PR; what remains is listed here rather than implied. **Every arrow below
fails in the safe direction — nothing publishes — and announces itself to you,
standing there having just merged the release PR.**

| # | Unproven until your first Release | If it is wrong, you see |
|---|---|---|
| U1 | release-please's `release_created` output actually gates the publish jobs to fire on a real release-PR merge | **Nothing happens** — the `validate` / `push` jobs skip. Safe: it cannot mis-publish. (`actionlint` proves the `if:`/`needs` expression chain is real; that the merge run actually emits `release_created == 'true'` and starts the jobs is what the first release proves.) |
| U2 | The trusted publishing login works — the `NUGET_USER` variable holds your profile name and the nuget.org policy names this repository and `release-please.yml` | The *Log in to NuGet* step reds with the action's own error, before anything is pushed |
| U3 | nuget.org **accepts** these nupkgs — no reserved-prefix 403 | A 403 or an async validation failure on first push. All six ids are unregistered today, so nothing is reserved — but a reserved-prefix answer cannot be obtained without a key |
| U4 | Retired: symbols no longer go to the symbol server. Every PDB is embedded in its dll with a Source Link map, and consumer-smoke checks that on the packed bytes before anything is pushed | — |
| U5 | `--skip-duplicate` no-ops a real 409 | A re-run reds instead of skipping. Recoverable by hand |
| U6 | Six pushes across a minutes-wide async indexing window behave | A consumer restoring inside the window sees an unindexed dependency. **Self-healing** |
| U7 | The **artifact hand-off** from `validate` to `push` carries the packed feed | The upload is `release_created`-gated, so **no PR can exercise it** — only a real release-PR merge does. A loud RED: *"ZERO .nupkg found — the artifact hand-off from validate is broken"*. That guard exists so this fails **loudly** instead of pushing nothing and going green. Safe: nothing publishes. (Same actions and versions as `publish-so → emulator` in the nightly `android-instrumented.yml`, which runs this shape every night.) |
| U8 | `needs.validate.outputs.verdict` **reaches the `push` job** | This is the repo's **first** `needs.<job>.outputs` consumer — no other lane uses one. If it is wrong, the value is empty, the `if:` is false, and **`push` skips silently** — safe (nothing publishes) but **quiet**: you would see a *skipped* job, not a red one. So check that `push` actually ran. `actionlint` statically rules out every **typo** shape *in this chain* (job-output names, step ids, `needs.<job>.outputs.<name>`, and `needs:` itself — all mutant-tested), so "is it spelled right" is settled; what a Release proves is that the runtime does what the syntax says |

**The blast radius of the first firing is one unlistable preview of a package
nobody depends on yet** — which is the cheapest possible way to learn all eight of
these at once, and it is cheap *on purpose*.

> **All eight fail in the safe direction — nothing publishes — and seven of them
> say so loudly. U8 is the one quiet failure**: an empty `release_created` skips
> `push` rather than reddening it. So when you merge the first release PR, the
> check is **"did `push` actually run?"**, not just "was there a red?". *(U7 and U8 were
> added by the Phase 8.2 Gate 1 review, finding I-2: both are arrows no PR can
> exercise, and a table that omitted them was claiming more coverage than the
> lane has.)*

---

### PR-merge workflow (from Phase 4.1 onward)

Once branch protection is live, phases merge **via PR** instead of a local
`merge --no-ff`:

1. Work happens on a phase branch (`phase-N.N-description`), same as before.
2. `gh pr create` targeting `main`; the phase's review checkpoints happen
   against the PR.
3. CI (`ci / build-test` **and** `ci / ios-build`) must be green and
   conversations resolved.
4. Merge on GitHub (`gh pr merge --merge` — keep the merge commit; the
   per-phase merge points remain the project's history spine).

Same review rhythm as M1–M3 — the merge just happens on GitHub with CI as the
gate.

### Issue templates

Live in `.github/ISSUE_TEMPLATE/`:
- `bug_report.md` — for bugs
- `feature_request.md` — for new features outside the roadmap
- `platform_api.md` — for new platform API proposals (camera, GPS, etc.),
  framed around the host-registered C-ABI bridge

### PR template

Lives at `.github/pull_request_template.md`. The platform checklist matches the
surfaces every change must hold on — the iOS row joined in M5 once the Swift
shell landed (render in Phase 5.2, interactivity in Phase 5.3):

```markdown
## Platform tested
- [ ] JVM dev loop (`testDebugUnitTest`)
- [ ] Android emulator (`connectedAndroidTest`)
- [ ] iOS (`ios` lane — `xcodebuild test` on the simulator leg; the device leg compiles only)
```

---

## Attracting contributors

Once the repo is public with the issue structure:

1. **Write a good README** — the current `README.md` reflects the NativeAOT
   architecture; keep the badge and status banner current
2. **Add to awesome lists:**
   - [awesome-blazor](https://github.com/AdrienTorris/awesome-blazor)
   - [awesome-dotnet](https://github.com/quozd/awesome-dotnet)
3. **Post on:**
   - r/dotnet, r/Blazor, r/androiddev
   - Hacker News (Show HN — the two-page native demo app is the hook)
   - .NET Foundation Discord
   - Blazor Discord
4. **Tag issues with `good-first-issue`** — GitHub surfaces these to new contributors automatically
5. **Respond fast** — first-time contributors drop off if they don't hear back within 48 hours
