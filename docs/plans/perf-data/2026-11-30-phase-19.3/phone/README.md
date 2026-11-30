# Phone pass (Task 8)

Two interleaved passes that the owner ran on 2026-11-30 on one physical arm64 phone, with `scripts/perf/interleave.ps1` (`-Runs 20`, 5 clicks per process) on a Windows host. They were not run through `phone-run.ps1`. The owner's own summary is `owner-summary.md`, also in PR #751.

- `pass-1/` is the owner's `perf2` folder, and `pass-2/` is the owner's `perf3` folder. Each holds `samples.csv` and `summary.md` from the pass's `report/`, `load.txt` from its `data/`, and both sides' `data/<side>/meta.json`, renamed `meta-head.json` and `meta-v015.json`.
- Head is `3872b662`, the merge-base of `perf/19.3-head` with main. Its product code is identical to `8e015ffd`, the commit the CI runs measured: `git diff --stat 3872b662 8e015ffd -- src/ samples/` shows only `src/BlazorNative.Jni/build.gradle.kts`, the CI-only `ciAbi` property. v015 is `c34a5dfc`, the same commit as in the CI runs.
- Deviations from the plan, accepted by the owner on 2026-11-30: 20 boots and 25 clicks per side after run 0 is excluded, not 30; the head commit is the product-identical `3872b662`; the APKs carry both arm64-v8a and x86_64 runtimes; no `device.txt` was recorded.
- Every `load.txt` line reads `load=unavailable`, because the host's load sampler calls `sysctl`, which does not exist on Windows. H1 uses only the CI runs' load, so the phone's load is not used.
