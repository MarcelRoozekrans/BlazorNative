# .NET 10 run of HEAD (Task 11, step 4)

`analysis.md` has two rows that regress in both CI runs, both on iOS and both `provisional until 19.7`: `dispatch` `total`, and `click_to_content` `total`. To separate an SDK effect from a framework change, the plan builds HEAD on the SDK v015 uses, 10.0.404, and runs the same measurement.

- Run: perf.yml 46534689067 on `perf/19.3-head` at `8e015ffd`, `head_sdk` 10.0.404, `runs` 30, started 2026-11-30T23:13:50Z. Attempt 1 failed.
- The HEAD builds fail before any measurement. `publish-so head`, `publish-so-arm64 head` and `build-ios head` all stop with `error NETSDK1045: The current .NET SDK does not support targeting .NET 11.0.` The v015 builds succeeded. The device jobs were skipped.

**Finding:** HEAD cannot be built with the .NET 10 SDK as perf.yml's `head_sdk` input is wired today, so this measurement cannot separate the SDK from the framework. The cause is not the app: `samples/BlazorNative.SampleApp` targets `net10.0` on both sides. Every library it references (Components, Core, Device, Http, Renderer, Runtime) multi-targets `net10.0;net11.0`, and the .NET 10 SDK refuses their `net11.0` inner builds. The failing projects in the log are all `::TargetFramework=net11.0`.

Making it build would mean changing how HEAD is built, for example by narrowing the libraries to `net10.0`. The plan says to record the failure rather than force it, so the run was not repeated. The `head_sdk` input cannot work while the libraries carry `net11.0`. That defect in the 19.2 harness is filed as #752 for 19.4. Any regression 19.4 confirms keeps the SDK change, 10.0.404 to 11.0.100, which also changes the compiler and ILC that build the `net10.0` app, as a possible cause next to the framework changes.
