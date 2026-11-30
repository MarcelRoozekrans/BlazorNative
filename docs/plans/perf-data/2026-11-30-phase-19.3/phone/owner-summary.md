# Android phone perf: head vs v0.15.0 baseline

Two interleaved passes on one physical arm64 phone, collected with `scripts/perf/interleave.ps1`
(boot and click phases, `-Runs 20`, 5 clicks per process) and parsed with `tools/BlazorNative.PerfReport`.
See `scripts/perf/README.md` for the method.

| side | commit | SDK | app id |
|---|---|---|---|
| head | `3872b662` (main) | 11.0.100 | `io.blazornative.shell` |
| v015 | `c34a5dfc` (`perf/v0.15.0-marks`) | 10.0.404 | `io.blazornative.shell.v015` |

Both builds were debug APKs with arm64-v8a and x86_64 runtimes. Neither pass dropped a sample on either side
(20 boots and 25 clicks per side per pass, from 5 measured click processes). Values are medians in ms.

| metric | head, pass 1 | v015, pass 1 | head, pass 2 | v015, pass 2 |
|---|---|---|---|---|
| boot | 348.8 | 338.2 | 334.8 | 333.9 |
| boot_fully_drawn | 425.0 | 419.5 | 418.0 | 412.0 |
| boot_total_time | 351.5 | 350.0 | 347.0 | 360.0 |
| dispatch total | 0.623 | 0.617 | 0.660 | 0.524 |
| dispatch lane | 0.469 | 0.593 | 0.526 | 0.494 |
| dispatch dotnet | 0.140 | 0.020 | 0.134 | 0.020 |
| frame_apply | 7.563 | 6.517 | 6.919 | 7.045 |
| click_to_content | 8.572 | 7.778 | 8.218 | 8.429 |

## Reading

- **Boot, frame apply and click to content:** pass 1 showed head about 16% slower on frame apply. Pass 2
  did not reproduce it (6.92 against 7.05), and every boot and click difference is inside the IQR
  (20 to 60 ms for boot, 1 to 4 ms for clicks). There is no measurable regression on this phone.
- **dispatch dotnet:** about 0.13 ms on head against 0.02 ms on v015, in both passes and in every
  per-process median. The lane part is lower on head by a similar amount in pass 1, and the totals are
  equal, so this looks like the .NET marks being stamped at a different point rather than slower work.
  This has not been confirmed in the code.
- **Limits:** 25 clicks from 5 processes per side per pass is a small sample. Head and v015 were built on different
  SDKs, so an SDK effect is part of any difference. Debug builds, one device.
- **The first attempt of pass 2** failed with a boot timeout because the phone's screen was off. The
  collectors need the screen on and unlocked.
