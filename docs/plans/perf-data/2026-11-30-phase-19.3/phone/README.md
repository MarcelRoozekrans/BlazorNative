# Phone pass (Task 8)

Two interleaved passes that the owner ran on 2026-11-30 on one physical arm64 phone, with `scripts/perf/interleave.ps1` (`-Runs 20`, 5 clicks per process) on a Windows host. They were not run through `phone-run.ps1`. The owner's own summary is `owner-summary.md`, also in PR #751.

- `pass-1/` is the owner's `perf2` folder, and `pass-2/` is the owner's `perf3` folder. Each holds `samples.csv` and `summary.md` from the pass's `report/`, `load.txt` from its `data/`, and both sides' `data/<side>/meta.json`, renamed `meta-head.json` and `meta-v015.json`.
- Head is `3872b662`, the merge-base of `perf/19.3-head` with main, and v015 is `c34a5dfc`, the same commit as in the CI runs. Both are as labelled in the `meta` files.

Deviations from the plan, all accepted by the owner: runs 20 and the HEAD commit on 2026-11-30, the others on 2026-12-01.

- Runs 20: each pass ran 20 runs, giving 20 boots and 25 clicks per side from 5 click processes, not 30 and 35. `PerfReport` ran with `--min-runs 20`. CI keeps 30.
- HEAD on the phone is `3872b662`, not `8e015ffd`. Its product code is identical to `8e015ffd`: `git diff --stat 3872b662 8e015ffd -- src/ samples/` shows only `src/BlazorNative.Jni/build.gradle.kts`, the CI-only `ciAbi` property.
- The owner built the APKs, and where they were built is not recorded. They carry both arm64-v8a and x86_64 runtimes, so they are not `perf.yml`'s arm64 artifacts, which Decision 5 of the spec planned for.
- The phone's `meta.json` values are the owner's labels, not CI-attested. The analysis can check that the labels name the expected commits, not that the APKs were built from them.
- No `device.txt`: the phone model, Android version and charging state are not recorded.
- The phone's load is unavailable. Every `load.txt` line reads `unavailable`, because the host's load sampler called `sysctl`, which Windows lacks. The phone does not feed H1.
- No q1 ran on the phone. Each `load.txt` holds only `boot` and `click` lines, so the spec's level and readiness check never ran against the phone's builds.
- Pass 2 was retried. Its first attempt failed with a boot timeout because the phone's screen was off, and it was repeated with the screen on.

The phone keeps its role as the Android direction check in the verdicts, with these caveats next to it: its builds are owner-built and owner-labelled, and no q1 confirmed their levels.
