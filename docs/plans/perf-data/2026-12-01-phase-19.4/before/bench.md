# BlazorNative.PerfBench

## Realistic scale

Counted live on this run from the 23 rows of `SampleAppPages.All`. Each page is mounted through `HostSession.TryMount`, the production mount path, and the renderer's `NativeWidgetTree` is read on its render thread after the first render; no page is clicked or scrolled. Per page: **buckets** is the live slot-list buckets, what #12's bucket scan reads; **sibling components** is the most component slots in one bucket, #12's N and #13's width; **chain** is the longest component-slot chain, the levels `HostBaseOffset` walks: a component counts 1 when its slot sits in an element bucket, plus 1 for each ancestor level whose slot sits in its parent's root bucket. The realistic scale is the maximum of each figure over all pages, with the bucket total of the page that has the most. Re-count alone with `dotnet run --project tests/BlazorNative.PerfBench -c Release -- --count-scale`. 0 capability calls began during the count and were left unanswered, as a shell leaves them until its user responds.

| page | route | buckets | sibling components | chain |
|---|---|---|---|---|
| PerfProbe | /perf | 108 | 52 | 3 |
| BnDemo | / | 47 | 19 | 3 |
| BnListDemo | /list | 47 | 13 | 3 |
| BnImagePolishDemo | /imagepolish | 44 | 8 | 3 |
| BnLayoutDemo | /layout | 38 | 6 | 3 |
| BnScrollDemo | /scroll | 30 | 10 | 3 |
| BnImageDemo | /image | 24 | 4 | 3 |
| BnFormDemo | /form | 19 | 10 | 3 |
| BnSecureDemo | /secure | 19 | 7 | 3 |
| BnGeolocationDemo | /geolocation | 15 | 5 | 3 |
| BnNotificationsDemo | /notifications | 15 | 5 | 3 |
| CompositionProbe | - | 14 | 2 | 1 |
| BnModalDemo | /modal | 14 | 6 | 3 |
| BnCameraDemo | /camera | 14 | 5 | 3 |
| SlowHandlerProbe | - | 14 | 7 | 1 |
| ClipboardProbe | - | 10 | 4 | 1 |
| BnSafeAreaDemo | /safearea | 8 | 2 | 3 |
| BnSettingsPage | /settings | 7 | 2 | 2 |
| BackHoldProbe | - | 6 | 2 | 1 |
| FocusProbe | - | 5 | 2 | 1 |
| HelloComponent | - | 4 | 0 | 0 |
| HostEventProbe | - | 4 | 1 | 1 |
| EmptyFirstRenderProbe | - | 0 | 0 | 0 |

Realistic scale: N = 52 siblings in a tree of 108 buckets (PerfProbe) for #12, width 52 and depth 3 for #13. 10x: N = 520 in 1080 buckets, width 520, depth 30. Both run as their own cases below, beside the 10/100/1000 grid.

## Run

- Started: 2026-12-01 12:50:51 UTC
- Commit: 2693e0ee
- Runtime: .NET 11.0.0, linux-x64
- OS: Debian GNU/Linux 13 (trixie), 12 logical CPUs
- Build: Release; TieredCompilation in runtimeconfig: false
- GC: workstation, latency mode Interactive
- Stopwatch: 1000000000 ticks/s, high resolution True

## Method

A Stopwatch loop: 200 warm-up repetitions, then 1000 timed ones for #12 and #13 and 200 for #575, each repetition timed on its own. Quartiles use linear interpolation, the method of PerfReport. #12 rebuilds its tree before every repetition, outside the timed region. #13's tree is read-only under the timed call. Each case checks its setup before it times anything, and a case whose check fails prints no numbers. The `scale count` case is one of those checks: it fails when a sample page no longer mounts or the counter's reflection no longer finds its fields, and then the bench exits 1 and the realistic-scale rows are skipped, while the fixed-size rows still run and are valid. So an exit 1 whose only failed case is `scale count` means the sample app changed, not that a measurement is bad. The file headers of RemoveComponentBench.cs, TranslateBench.cs and HostCallHopBench.cs say what each case builds and times.

- **#12** times `NativeWidgetTree.RemoveComponent`'s bucket scan and `RemoveComponentSlot`'s list removal, as `NativeRenderer.CleanupDisposedComponent` calls them for one disposed child, with N sibling components in one parent's slot list. `cleanup` is the parent lookup and both calls, `slot-remove` is the lookup + `RemoveComponentSlot`, `bucket-scan` is `RemoveComponent` alone. A case name ending in `-bucketsB` has B buckets in all; otherwise the tree has N + 2.
- **#13** times one `TranslateToHostInsertIndex`, the translation behind one mid-list insert patch, which recomputes the component-slot chain's base offset every call. `depth-*` rows are a chain of N components at width 1, `width-*` rows N component slots in the anchor bucket at depth 1. `depth-patch`, `depth-frame` and the `width-*` rows insert mid-list in the bottom bucket, so `HasHostViewsAfter` returns there without recursing and the depth cost is `HostBaseOffset`'s chain walk. `depth-tail-*` rows insert at the end of the bottom bucket with the only later view in the anchor, so `HasHostViewsAfter` finds no view in any chain bucket and climbs every one of them to the anchor, which the setup check replays bucket by bucket through the tree's public reads. At each bucket it climbs it counts the whole subtree below, which makes the call quadratic in depth. `depth-tail-frame` runs only up to depth 100: beyond it, 1200 repetitions of 51 quadratic calls would not fit the 10-minute deadline. `*-frame` rows time 51 identical warm translations against an unchanged tree in one region: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost, since the click's patches are all ReplaceText, and not a bound in either direction, since a real frame of inserts lengthens the lists as it goes and runs on colder caches.
- **#575** times `NativeShellBridge.CompleteHostCall` to the awaiting method's continuation on a single-threaded SynchronizationContext standing in for the render thread, through `CheckGeolocationPermissionAsync`. `idle` has a free pool and completes 100 ms after the call parks, so the threads involved have gone idle. `held` holds every pool worker from before the completion and releases them 50 ms after it; `held-after-release` is the release-to-continuation part of the same repetitions. `control-no-pool-hop` awaits a bare TaskCompletionSource on the stand-in with the idle case's gap: one post and no pool hop, so `idle` minus it is the pool hop's share. `idle` and `control-no-pool-hop` are measured interleaved, one sample of each per repetition, control first in even repetitions and idle first in odd ones, warm-ups included, so a drift in the host's wake latency over the run reaches both alike; `held` runs as its own block after them. The `idle` and `control-no-pool-hop` figures are this host's thread-wake latencies, which vary with the machine and its load: quote `idle - control-no-pool-hop`, the cost of the pool hop, not either figure alone. The timed repetitions' own timings and which of the pair ran first are in `hop-samples.csv`, next to `bench.csv`.

## Results

| issue | case | n | unit | median | Q1 | Q3 | IQR | reps | setup |
|---|---|---|---|---|---|---|---|---|---|
| timer | empty-region | 0 | ns | 19.000 | 19.000 | 20.000 | 1.000 | 1000 | passed |
| #12 | cleanup-first | 10 | ns | 167.000 | 156.000 | 182.000 | 26.000 | 1000 | passed |
| #12 | cleanup-middle | 10 | ns | 149.000 | 144.000 | 175.000 | 31.000 | 1000 | passed |
| #12 | cleanup-last | 10 | ns | 140.000 | 137.000 | 164.000 | 27.000 | 1000 | passed |
| #12 | slot-remove-first | 10 | ns | 51.000 | 46.000 | 54.000 | 8.000 | 1000 | passed |
| #12 | slot-remove-middle | 10 | ns | 50.000 | 48.000 | 54.000 | 6.000 | 1000 | passed |
| #12 | slot-remove-last | 10 | ns | 46.000 | 42.000 | 48.000 | 6.000 | 1000 | passed |
| #12 | bucket-scan-first | 10 | ns | 125.000 | 120.000 | 127.000 | 7.000 | 1000 | passed |
| #12 | bucket-scan-middle | 10 | ns | 119.000 | 114.000 | 133.000 | 19.000 | 1000 | passed |
| #12 | bucket-scan-last | 10 | ns | 118.000 | 115.000 | 128.000 | 13.000 | 1000 | passed |
| #12 | cleanup-first | 100 | ns | 510.000 | 494.000 | 563.000 | 69.000 | 1000 | passed |
| #12 | cleanup-middle | 100 | ns | 594.000 | 560.000 | 621.000 | 61.000 | 1000 | passed |
| #12 | cleanup-last | 100 | ns | 525.000 | 516.000 | 576.000 | 60.000 | 1000 | passed |
| #12 | slot-remove-first | 100 | ns | 62.000 | 58.000 | 67.000 | 9.000 | 1000 | passed |
| #12 | slot-remove-middle | 100 | ns | 80.000 | 76.000 | 85.000 | 9.000 | 1000 | passed |
| #12 | slot-remove-last | 100 | ns | 79.000 | 75.000 | 84.000 | 9.000 | 1000 | passed |
| #12 | bucket-scan-first | 100 | ns | 458.000 | 446.000 | 489.000 | 43.000 | 1000 | passed |
| #12 | bucket-scan-middle | 100 | ns | 529.000 | 478.000 | 545.000 | 67.000 | 1000 | passed |
| #12 | bucket-scan-last | 100 | ns | 516.000 | 499.000 | 526.000 | 27.000 | 1000 | passed |
| #12 | cleanup-first | 1000 | ns | 3815.000 | 3779.750 | 4050.250 | 270.500 | 1000 | passed |
| #12 | cleanup-middle | 1000 | ns | 3892.000 | 3722.000 | 4110.000 | 388.000 | 1000 | passed |
| #12 | cleanup-last | 1000 | ns | 3895.000 | 3811.000 | 4179.000 | 368.000 | 1000 | passed |
| #12 | slot-remove-first | 1000 | ns | 139.000 | 134.000 | 147.000 | 13.000 | 1000 | passed |
| #12 | slot-remove-middle | 1000 | ns | 241.000 | 230.750 | 261.000 | 30.250 | 1000 | passed |
| #12 | slot-remove-last | 1000 | ns | 316.000 | 301.000 | 336.000 | 35.000 | 1000 | passed |
| #12 | bucket-scan-first | 1000 | ns | 3825.500 | 3571.500 | 4032.250 | 460.750 | 1000 | passed |
| #12 | bucket-scan-middle | 1000 | ns | 3498.000 | 3472.000 | 3682.000 | 210.000 | 1000 | passed |
| #12 | bucket-scan-last | 1000 | ns | 3658.000 | 3466.000 | 3722.250 | 256.250 | 1000 | passed |
| #12 | cleanup-first-buckets108 | 52 | ns | 526.000 | 517.000 | 542.000 | 25.000 | 1000 | passed |
| #12 | cleanup-middle-buckets108 | 52 | ns | 518.000 | 513.000 | 533.000 | 20.000 | 1000 | passed |
| #12 | cleanup-last-buckets108 | 52 | ns | 516.000 | 510.000 | 533.000 | 23.000 | 1000 | passed |
| #12 | slot-remove-first-buckets108 | 52 | ns | 62.000 | 57.000 | 66.000 | 9.000 | 1000 | passed |
| #12 | slot-remove-middle-buckets108 | 52 | ns | 75.000 | 71.000 | 78.000 | 7.000 | 1000 | passed |
| #12 | slot-remove-last-buckets108 | 52 | ns | 69.000 | 66.000 | 72.000 | 6.000 | 1000 | passed |
| #12 | bucket-scan-first-buckets108 | 52 | ns | 449.000 | 441.000 | 475.000 | 34.000 | 1000 | passed |
| #12 | bucket-scan-middle-buckets108 | 52 | ns | 461.000 | 454.000 | 481.250 | 27.250 | 1000 | passed |
| #12 | bucket-scan-last-buckets108 | 52 | ns | 497.000 | 490.000 | 510.000 | 20.000 | 1000 | passed |
| #12 | cleanup-first-buckets1080 | 520 | ns | 4062.000 | 4030.000 | 4345.250 | 315.250 | 1000 | passed |
| #12 | cleanup-middle-buckets1080 | 520 | ns | 4123.000 | 4079.000 | 4368.250 | 289.250 | 1000 | passed |
| #12 | cleanup-last-buckets1080 | 520 | ns | 4135.000 | 3918.750 | 4259.000 | 340.250 | 1000 | passed |
| #12 | slot-remove-first-buckets1080 | 520 | ns | 108.000 | 103.000 | 118.000 | 15.000 | 1000 | passed |
| #12 | slot-remove-middle-buckets1080 | 520 | ns | 163.000 | 154.000 | 178.000 | 24.000 | 1000 | passed |
| #12 | slot-remove-last-buckets1080 | 520 | ns | 191.000 | 181.000 | 206.000 | 25.000 | 1000 | passed |
| #12 | bucket-scan-first-buckets1080 | 520 | ns | 3767.500 | 3721.750 | 3987.750 | 266.000 | 1000 | passed |
| #12 | bucket-scan-middle-buckets1080 | 520 | ns | 3961.000 | 3743.000 | 4168.500 | 425.500 | 1000 | passed |
| #12 | bucket-scan-last-buckets1080 | 520 | ns | 3846.000 | 3737.000 | 3999.250 | 262.250 | 1000 | passed |
| #13 | depth-patch | 3 | ns | 127.000 | 121.000 | 129.000 | 8.000 | 1000 | passed |
| #13 | depth-frame | 3 | us | 4.012 | 3.990 | 4.170 | 0.180 | 1000 | passed |
| #13 | depth-patch | 10 | ns | 235.000 | 234.000 | 237.000 | 3.000 | 1000 | passed |
| #13 | depth-frame | 10 | us | 10.898 | 10.828 | 11.284 | 0.456 | 1000 | passed |
| #13 | depth-patch | 30 | ns | 678.000 | 640.000 | 720.000 | 80.000 | 1000 | passed |
| #13 | depth-frame | 30 | us | 31.527 | 31.381 | 33.194 | 1.814 | 1000 | passed |
| #13 | depth-patch | 100 | ns | 2502.000 | 2473.000 | 2542.000 | 69.000 | 1000 | passed |
| #13 | depth-frame | 100 | us | 126.491 | 124.681 | 132.142 | 7.462 | 1000 | passed |
| #13 | depth-patch | 1000 | ns | 27090.500 | 26649.000 | 28512.250 | 1863.250 | 1000 | passed |
| #13 | depth-frame | 1000 | us | 1398.178 | 1377.120 | 1439.718 | 62.598 | 1000 | passed |
| #13 | depth-tail-patch | 3 | ns | 357.000 | 345.000 | 370.000 | 25.000 | 1000 | passed |
| #13 | depth-tail-frame | 3 | us | 16.626 | 16.030 | 17.378 | 1.348 | 1000 | passed |
| #13 | depth-tail-patch | 10 | ns | 2110.000 | 2084.000 | 2143.250 | 59.250 | 1000 | passed |
| #13 | depth-tail-frame | 10 | us | 104.690 | 100.254 | 108.065 | 7.811 | 1000 | passed |
| #13 | depth-tail-patch | 30 | ns | 15543.000 | 15245.000 | 16173.250 | 928.250 | 1000 | passed |
| #13 | depth-tail-frame | 30 | us | 814.198 | 792.575 | 835.188 | 42.613 | 1000 | passed |
| #13 | depth-tail-patch | 100 | ns | 168489.000 | 160487.750 | 170953.750 | 10466.000 | 1000 | passed |
| #13 | depth-tail-frame | 100 | us | 8239.666 | 8163.853 | 8391.730 | 227.877 | 1000 | passed |
| #13 | depth-tail-patch | 1000 | ns | 16409736.000 | 16249775.500 | 16672783.000 | 423007.500 | 1000 | passed |
| #13 | width-patch | 10 | ns | 151.000 | 147.000 | 154.000 | 7.000 | 1000 | passed |
| #13 | width-frame | 10 | us | 7.211 | 7.018 | 7.342 | 0.324 | 1000 | passed |
| #13 | width-patch | 52 | ns | 635.000 | 628.000 | 646.000 | 18.000 | 1000 | passed |
| #13 | width-frame | 52 | us | 31.242 | 31.060 | 32.930 | 1.870 | 1000 | passed |
| #13 | width-patch | 100 | ns | 1115.000 | 1101.000 | 1134.000 | 33.000 | 1000 | passed |
| #13 | width-frame | 100 | us | 56.284 | 55.761 | 59.075 | 3.314 | 1000 | passed |
| #13 | width-patch | 520 | ns | 6178.000 | 6114.000 | 6583.250 | 469.250 | 1000 | passed |
| #13 | width-frame | 520 | us | 315.637 | 311.826 | 323.185 | 11.359 | 1000 | passed |
| #13 | width-patch | 1000 | ns | 11878.000 | 11800.000 | 12002.000 | 202.000 | 1000 | passed |
| #13 | width-frame | 1000 | us | 610.439 | 605.327 | 619.036 | 13.709 | 1000 | passed |
| #575 | control-no-pool-hop | 0 | us | 128.820 | 82.721 | 182.673 | 99.952 | 200 | passed |
| #575 | idle | 0 | us | 279.333 | 227.547 | 343.610 | 116.063 | 200 | passed |
| #575 | held | 0 | us | 50158.285 | 50113.746 | 50284.257 | 170.511 | 200 | passed |
| #575 | held-after-release | 0 | us | 157.315 | 113.342 | 283.296 | 169.954 | 200 | passed |

## Notes per row

- timer empty-region n=0: two back-to-back Stopwatch.GetTimestamp calls: the floor under every ns figure
- #12 cleanup-first n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first n=10: 10 siblings in a tree of 12 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-middle n=10: 10 siblings in a tree of 12 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-last n=10: 10 siblings in a tree of 12 buckets; RemoveComponent alone: the scan over every bucket key
- #12 cleanup-first n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first n=100: 100 siblings in a tree of 102 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-middle n=100: 100 siblings in a tree of 102 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-last n=100: 100 siblings in a tree of 102 buckets; RemoveComponent alone: the scan over every bucket key
- #12 cleanup-first n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first n=1000: 1000 siblings in a tree of 1002 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-middle n=1000: 1000 siblings in a tree of 1002 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-last n=1000: 1000 siblings in a tree of 1002 buckets; RemoveComponent alone: the scan over every bucket key
- #12 cleanup-first-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first-buckets108 n=52: 52 siblings in a tree of 108 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-middle-buckets108 n=52: 52 siblings in a tree of 108 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-last-buckets108 n=52: 52 siblings in a tree of 108 buckets; RemoveComponent alone: the scan over every bucket key
- #12 cleanup-first-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-middle-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; RemoveComponent alone: the scan over every bucket key
- #12 bucket-scan-last-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; RemoveComponent alone: the scan over every bucket key
- #13 depth-patch n=3: depth 3, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 depth-frame n=3: depth 3, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-patch n=10: depth 10, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 depth-frame n=10: depth 10, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-patch n=30: depth 30, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 depth-frame n=30: depth 30, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-patch n=100: depth 100, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 depth-frame n=100: depth 100, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-patch n=1000: depth 1000, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 depth-frame n=1000: depth 1000, width 1, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-tail-patch n=3: depth 3, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, replayed by the setup check; one TranslateToHostInsertIndex
- #13 depth-tail-frame n=3: depth 3, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, replayed by the setup check; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-tail-patch n=10: depth 10, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, replayed by the setup check; one TranslateToHostInsertIndex
- #13 depth-tail-frame n=10: depth 10, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, replayed by the setup check; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-tail-patch n=30: depth 30, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, replayed by the setup check; one TranslateToHostInsertIndex
- #13 depth-tail-frame n=30: depth 30, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, replayed by the setup check; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-tail-patch n=100: depth 100, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, replayed by the setup check; one TranslateToHostInsertIndex
- #13 depth-tail-frame n=100: depth 100, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, replayed by the setup check; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-tail-patch n=1000: depth 1000, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, replayed by the setup check; one TranslateToHostInsertIndex
- #13 width-patch n=10: depth 1, width 10, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 width-frame n=10: depth 1, width 10, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 width-patch n=52: depth 1, width 52, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 width-frame n=52: depth 1, width 52, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 width-patch n=100: depth 1, width 100, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 width-frame n=100: depth 1, width 100, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 width-patch n=520: depth 1, width 520, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 width-frame n=520: depth 1, width 520, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 width-patch n=1000: depth 1, width 1000, mid insert, HasHostViewsAfter returns at the bottom bucket; one TranslateToHostInsertIndex
- #13 width-frame n=1000: depth 1, width 1000, mid insert, HasHostViewsAfter returns at the bottom bucket; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #575 control-no-pool-hop n=0: a TaskCompletionSource with RunContinuationsAsynchronously, awaited on the stand-in and completed from the main thread: one post to the stand-in, no pool hop; same 100 ms gap. idle minus this is the pool hop's share; measured interleaved with idle: repetition i runs control first when i is even, idle first when i is odd, warm-ups included (100 of 200 timed repetitions control first)
- #575 idle n=0: CompleteHostCall to continuation on the render-thread stand-in, idle pool, completed 100 ms after the call parked; measured interleaved with control-no-pool-hop: repetition i runs control first when i is even, idle first when i is odd, warm-ups included (100 of 200 timed repetitions control first)
- #575 held n=0: every pool worker held, released 50 ms after CompleteHostCall; 0 of 200 continuations ran before the release
- #575 held-after-release n=0: release of the gate to continuation, same repetitions

## Setup checks

All 79 cases passed their setup checks.
