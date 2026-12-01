# BlazorNative.PerfBench

## Realistic scale

Counted live on this run from the 23 rows of `SampleAppPages.All`. Each page is mounted through `HostSession.TryMount`, the production mount path, and the renderer's `NativeWidgetTree` is read on its render thread after the first render; no page is clicked or scrolled. Per page: **buckets** is the live slot-list buckets, what #12's pre-19.4 bucket scan read; **sibling components** is the most component slots in one bucket, #12's N and #13's width; **chain** is the longest component-slot chain, the levels `HostBaseOffset` walks: a component counts 1 when its slot sits in an element bucket, plus 1 for each ancestor level whose slot sits in its parent's root bucket. The realistic scale is the maximum of each figure over all pages, with the bucket total of the page that has the most. Re-count alone with `dotnet run --project tests/BlazorNative.PerfBench -c Release -- --count-scale`. 0 capability calls began during the count and were left unanswered, as a shell leaves them until its user responds.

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

- Started: 2026-12-01 20:55:09 UTC
- Commit: 1190d028
- Runtime: .NET 11.0.0, linux-x64
- OS: Debian GNU/Linux 13 (trixie), 12 logical CPUs
- Build: Release; TieredCompilation in runtimeconfig: false
- GC: workstation, latency mode Interactive
- Stopwatch: 1000000000 ticks/s, high resolution True

## Method

A Stopwatch loop: 200 warm-up repetitions, then 1000 timed ones for #12 and #13 and 200 for #575, each repetition timed on its own. Quartiles use linear interpolation, the method of PerfReport. #12 rebuilds its tree before every repetition, outside the timed region. #13's tree is read-only under the timed call. Each case checks its setup before it times anything, and a case whose check fails prints no numbers. The `scale count` case is one of those checks: it fails when a sample page no longer mounts or the counter's reflection no longer finds its fields, and then the bench exits 1 and the realistic-scale rows are skipped, while the fixed-size rows still run and are valid. So an exit 1 whose only failed case is `scale count` means the sample app changed, not that a measurement is bad. The file headers of RemoveComponentBench.cs, TranslateBench.cs and HostCallHopBench.cs say what each case builds and times.

- **#12** times `NativeWidgetTree.RemoveComponent`'s walk over the component's own bucket keys (before 19.4 a scan of every bucket) and `RemoveComponentSlot`'s list removal, as `NativeRenderer.CleanupDisposedComponent` calls them for one disposed child, with N sibling components in one parent's slot list. `cleanup` is the parent lookup and both calls, `slot-remove` is the lookup + `RemoveComponentSlot`, `bucket-scan` is `RemoveComponent` alone. A case name ending in `-bucketsB` has B buckets in all; otherwise the tree has N + 2.
- **#13** times one `TranslateToHostInsertIndex`, the translation behind one mid-list insert patch, which recomputes the component-slot chain's base offset every call. `depth-*` rows are a chain of N components at width 1, `width-*` rows N component slots in the anchor bucket at depth 1. `depth-patch`, `depth-frame` and the `width-*` rows insert mid-list in the bottom bucket, so `HasHostViewsAfter` returns there without recursing and the depth cost is `HostBaseOffset`'s chain walk. `depth-tail-*` rows insert at the end of the bottom bucket with the only later view in the anchor, so `HasHostViewsAfter` finds no view in any chain bucket and climbs every one of them to the anchor, which the setup check replays bucket by bucket through the tree's public reads. Each climbed bucket stops at the first later view, and with no later view in a width-1 chain each level examines no later slots, so the call is linear in depth. Before 19.4 each level counted the whole subtree below, which made it quadratic in depth. `depth-tail-frame` runs only up to depth 100: the cap dates from when the call was quadratic, when 1200 repetitions of 51 calls beyond it would not fit the 10-minute deadline. `*-frame` rows time 51 identical warm translations against an unchanged tree in one region: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost, since the click's patches are all ReplaceText, and not a bound in either direction, since a real frame of inserts lengthens the lists as it goes and runs on colder caches.
- **#575** times `NativeShellBridge.CompleteHostCall` to the awaiting method's continuation on a single-threaded SynchronizationContext standing in for the render thread, through `CheckGeolocationPermissionAsync`. `idle` has a free pool and completes 100 ms after the call parks, so the threads involved have gone idle. `held` holds every pool worker from before the completion and releases them 50 ms after it; `held-after-release` is the release-to-continuation part of the same repetitions. `control-no-pool-hop` awaits a bare TaskCompletionSource on the stand-in with the idle case's gap: one post and no pool hop, so `idle` minus it is the facade call's residual cost over a bare post; before #575 that difference was the pool hop. `idle` and `control-no-pool-hop` are measured interleaved, one sample of each per repetition, control first in even repetitions and idle first in odd ones, warm-ups included, so a drift in the host's wake latency over the run reaches both alike; `held` runs as its own block after them. The `idle` and `control-no-pool-hop` figures are this host's thread-wake latencies, which vary with the machine and its load: quote `idle - control-no-pool-hop`, the facade call's residual cost over a bare post, not either figure alone. The timed repetitions' own timings and which of the pair ran first are in `hop-samples.csv`, next to `bench.csv`.

## Results

| issue | case | n | unit | median | Q1 | Q3 | IQR | reps | setup |
|---|---|---|---|---|---|---|---|---|---|
| timer | empty-region | 0 | ns | 25.000 | 24.000 | 25.000 | 1.000 | 1000 | passed |
| #12 | cleanup-first | 10 | ns | 85.000 | 75.000 | 102.000 | 27.000 | 1000 | passed |
| #12 | cleanup-middle | 10 | ns | 75.000 | 72.000 | 82.000 | 10.000 | 1000 | passed |
| #12 | cleanup-last | 10 | ns | 61.000 | 58.000 | 66.000 | 8.000 | 1000 | passed |
| #12 | slot-remove-first | 10 | ns | 49.000 | 48.000 | 54.000 | 6.000 | 1000 | passed |
| #12 | slot-remove-middle | 10 | ns | 50.000 | 49.000 | 52.000 | 3.000 | 1000 | passed |
| #12 | slot-remove-last | 10 | ns | 48.000 | 45.000 | 51.000 | 6.000 | 1000 | passed |
| #12 | bucket-scan-first | 10 | ns | 53.000 | 51.000 | 56.000 | 5.000 | 1000 | passed |
| #12 | bucket-scan-middle | 10 | ns | 48.000 | 47.000 | 53.000 | 6.000 | 1000 | passed |
| #12 | bucket-scan-last | 10 | ns | 55.000 | 53.000 | 57.000 | 4.000 | 1000 | passed |
| #12 | cleanup-first | 100 | ns | 113.000 | 104.000 | 120.000 | 16.000 | 1000 | passed |
| #12 | cleanup-middle | 100 | ns | 115.000 | 107.000 | 124.000 | 17.000 | 1000 | passed |
| #12 | cleanup-last | 100 | ns | 110.000 | 103.000 | 116.000 | 13.000 | 1000 | passed |
| #12 | slot-remove-first | 100 | ns | 58.000 | 55.000 | 63.000 | 8.000 | 1000 | passed |
| #12 | slot-remove-middle | 100 | ns | 76.000 | 71.000 | 82.000 | 11.000 | 1000 | passed |
| #12 | slot-remove-last | 100 | ns | 75.000 | 72.000 | 79.000 | 7.000 | 1000 | passed |
| #12 | bucket-scan-first | 100 | ns | 60.000 | 56.750 | 65.000 | 8.250 | 1000 | passed |
| #12 | bucket-scan-middle | 100 | ns | 56.000 | 52.000 | 60.000 | 8.000 | 1000 | passed |
| #12 | bucket-scan-last | 100 | ns | 51.000 | 48.000 | 55.000 | 7.000 | 1000 | passed |
| #12 | cleanup-first | 1000 | ns | 198.000 | 188.000 | 213.000 | 25.000 | 1000 | passed |
| #12 | cleanup-middle | 1000 | ns | 317.000 | 288.000 | 348.000 | 60.000 | 1000 | passed |
| #12 | cleanup-last | 1000 | ns | 373.000 | 356.000 | 398.000 | 42.000 | 1000 | passed |
| #12 | slot-remove-first | 1000 | ns | 151.000 | 146.000 | 162.000 | 16.000 | 1000 | passed |
| #12 | slot-remove-middle | 1000 | ns | 253.000 | 239.000 | 274.000 | 35.000 | 1000 | passed |
| #12 | slot-remove-last | 1000 | ns | 313.000 | 299.000 | 325.000 | 26.000 | 1000 | passed |
| #12 | bucket-scan-first | 1000 | ns | 80.000 | 75.000 | 88.000 | 13.000 | 1000 | passed |
| #12 | bucket-scan-middle | 1000 | ns | 82.000 | 77.000 | 88.000 | 11.000 | 1000 | passed |
| #12 | bucket-scan-last | 1000 | ns | 65.000 | 61.000 | 70.000 | 9.000 | 1000 | passed |
| #12 | cleanup-first-buckets108 | 52 | ns | 91.000 | 88.000 | 97.000 | 9.000 | 1000 | passed |
| #12 | cleanup-middle-buckets108 | 52 | ns | 101.000 | 97.000 | 108.000 | 11.000 | 1000 | passed |
| #12 | cleanup-last-buckets108 | 52 | ns | 100.000 | 96.000 | 106.000 | 10.000 | 1000 | passed |
| #12 | slot-remove-first-buckets108 | 52 | ns | 56.000 | 53.000 | 60.000 | 7.000 | 1000 | passed |
| #12 | slot-remove-middle-buckets108 | 52 | ns | 67.500 | 65.000 | 73.000 | 8.000 | 1000 | passed |
| #12 | slot-remove-last-buckets108 | 52 | ns | 68.000 | 65.000 | 72.000 | 7.000 | 1000 | passed |
| #12 | bucket-scan-first-buckets108 | 52 | ns | 64.000 | 60.000 | 69.000 | 9.000 | 1000 | passed |
| #12 | bucket-scan-middle-buckets108 | 52 | ns | 63.000 | 58.000 | 68.000 | 10.000 | 1000 | passed |
| #12 | bucket-scan-last-buckets108 | 52 | ns | 64.000 | 60.000 | 69.000 | 9.000 | 1000 | passed |
| #12 | cleanup-first-buckets1080 | 520 | ns | 158.000 | 149.000 | 173.000 | 24.000 | 1000 | passed |
| #12 | cleanup-middle-buckets1080 | 520 | ns | 227.000 | 212.000 | 246.000 | 34.000 | 1000 | passed |
| #12 | cleanup-last-buckets1080 | 520 | ns | 241.000 | 230.000 | 255.000 | 25.000 | 1000 | passed |
| #12 | slot-remove-first-buckets1080 | 520 | ns | 104.000 | 100.000 | 110.000 | 10.000 | 1000 | passed |
| #12 | slot-remove-middle-buckets1080 | 520 | ns | 166.000 | 154.000 | 184.000 | 30.000 | 1000 | passed |
| #12 | slot-remove-last-buckets1080 | 520 | ns | 189.000 | 181.000 | 197.000 | 16.000 | 1000 | passed |
| #12 | bucket-scan-first-buckets1080 | 520 | ns | 81.000 | 76.000 | 87.000 | 11.000 | 1000 | passed |
| #12 | bucket-scan-middle-buckets1080 | 520 | ns | 80.000 | 75.000 | 88.000 | 13.000 | 1000 | passed |
| #12 | bucket-scan-last-buckets1080 | 520 | ns | 76.500 | 72.000 | 81.000 | 9.000 | 1000 | passed |
| #13 | depth-patch | 3 | ns | 98.000 | 94.000 | 100.000 | 6.000 | 1000 | passed |
| #13 | depth-frame | 3 | us | 3.839 | 3.809 | 3.867 | 0.058 | 1000 | passed |
| #13 | depth-patch | 10 | ns | 248.500 | 236.000 | 255.000 | 19.000 | 1000 | passed |
| #13 | depth-frame | 10 | us | 12.686 | 11.822 | 12.835 | 1.013 | 1000 | passed |
| #13 | depth-patch | 30 | ns | 705.000 | 691.000 | 738.250 | 47.250 | 1000 | passed |
| #13 | depth-frame | 30 | us | 32.266 | 32.029 | 34.005 | 1.975 | 1000 | passed |
| #13 | depth-patch | 100 | ns | 2352.000 | 2331.000 | 2388.000 | 57.000 | 1000 | passed |
| #13 | depth-frame | 100 | us | 126.516 | 121.972 | 131.123 | 9.151 | 1000 | passed |
| #13 | depth-patch | 1000 | ns | 27737.000 | 26435.750 | 29167.500 | 2731.750 | 1000 | passed |
| #13 | depth-frame | 1000 | us | 1427.075 | 1401.046 | 1455.098 | 54.051 | 1000 | passed |
| #13 | depth-tail-patch | 3 | ns | 160.000 | 155.000 | 161.000 | 6.000 | 1000 | passed |
| #13 | depth-tail-frame | 3 | us | 6.790 | 6.768 | 7.071 | 0.303 | 1000 | passed |
| #13 | depth-tail-patch | 10 | ns | 505.000 | 453.000 | 510.000 | 57.000 | 1000 | passed |
| #13 | depth-tail-frame | 10 | us | 22.096 | 21.790 | 23.055 | 1.265 | 1000 | passed |
| #13 | depth-tail-patch | 30 | ns | 1465.000 | 1449.000 | 1478.000 | 29.000 | 1000 | passed |
| #13 | depth-tail-frame | 30 | us | 73.416 | 71.852 | 76.154 | 4.302 | 1000 | passed |
| #13 | depth-tail-patch | 100 | ns | 4701.500 | 4677.000 | 4732.250 | 55.250 | 1000 | passed |
| #13 | depth-tail-frame | 100 | us | 239.491 | 233.272 | 245.952 | 12.679 | 1000 | passed |
| #13 | depth-tail-patch | 1000 | ns | 51681.000 | 49311.750 | 53568.500 | 4256.750 | 1000 | passed |
| #13 | width-patch | 10 | ns | 157.000 | 155.000 | 160.000 | 5.000 | 1000 | passed |
| #13 | width-frame | 10 | us | 6.618 | 6.498 | 6.958 | 0.460 | 1000 | passed |
| #13 | width-patch | 52 | ns | 624.000 | 621.000 | 627.000 | 6.000 | 1000 | passed |
| #13 | width-frame | 52 | us | 29.666 | 28.314 | 30.118 | 1.804 | 1000 | passed |
| #13 | width-patch | 100 | ns | 1120.000 | 1090.000 | 1213.250 | 123.250 | 1000 | passed |
| #13 | width-frame | 100 | us | 57.553 | 56.819 | 60.625 | 3.806 | 1000 | passed |
| #13 | width-patch | 520 | ns | 6611.500 | 6398.000 | 6872.250 | 474.250 | 1000 | passed |
| #13 | width-frame | 520 | us | 349.701 | 338.071 | 360.680 | 22.609 | 1000 | passed |
| #13 | width-patch | 1000 | ns | 13088.000 | 12543.500 | 13877.750 | 1334.250 | 1000 | passed |
| #13 | width-frame | 1000 | us | 660.267 | 646.067 | 670.992 | 24.925 | 1000 | passed |
| #575 | control-no-pool-hop | 0 | us | 141.762 | 100.694 | 175.551 | 74.858 | 200 | passed |
| #575 | idle | 0 | us | 151.690 | 111.262 | 176.478 | 65.216 | 200 | passed |
| #575 | held | 0 | us | 135.752 | 87.619 | 195.293 | 107.674 | 200 | passed |
| #575 | held-after-release | 0 | us | -49864.664 | -49912.479 | -49805.357 | 107.122 | 200 | passed |

## Notes per row

- timer empty-region n=0: two back-to-back Stopwatch.GetTimestamp calls: the floor under every ns figure
- #12 cleanup-first n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last n=10: 10 siblings in a tree of 12 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first n=10: 10 siblings in a tree of 12 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-middle n=10: 10 siblings in a tree of 12 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-last n=10: 10 siblings in a tree of 12 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 cleanup-first n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last n=100: 100 siblings in a tree of 102 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first n=100: 100 siblings in a tree of 102 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-middle n=100: 100 siblings in a tree of 102 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-last n=100: 100 siblings in a tree of 102 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 cleanup-first n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last n=1000: 1000 siblings in a tree of 1002 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first n=1000: 1000 siblings in a tree of 1002 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-middle n=1000: 1000 siblings in a tree of 1002 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-last n=1000: 1000 siblings in a tree of 1002 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 cleanup-first-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last-buckets108 n=52: 52 siblings in a tree of 108 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first-buckets108 n=52: 52 siblings in a tree of 108 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-middle-buckets108 n=52: 52 siblings in a tree of 108 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-last-buckets108 n=52: 52 siblings in a tree of 108 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 cleanup-first-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-middle-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 cleanup-last-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them
- #12 slot-remove-first-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-middle-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 slot-remove-last-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list
- #12 bucket-scan-first-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-middle-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; RemoveComponent alone: the walk over the component's own bucket keys
- #12 bucket-scan-last-buckets1080 n=520: 520 siblings in a tree of 1080 buckets; RemoveComponent alone: the walk over the component's own bucket keys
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
- #13 depth-tail-patch n=3: depth 3, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check; one TranslateToHostInsertIndex
- #13 depth-tail-frame n=3: depth 3, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-tail-patch n=10: depth 10, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check; one TranslateToHostInsertIndex
- #13 depth-tail-frame n=10: depth 10, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-tail-patch n=30: depth 30, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check; one TranslateToHostInsertIndex
- #13 depth-tail-frame n=30: depth 30, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-tail-patch n=100: depth 100, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check; one TranslateToHostInsertIndex
- #13 depth-tail-frame n=100: depth 100, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check; 51 identical warm translations against an unchanged tree: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound
- #13 depth-tail-patch n=1000: depth 1000, width 1, tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check; one TranslateToHostInsertIndex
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
- #575 control-no-pool-hop n=0: a TaskCompletionSource with RunContinuationsAsynchronously, awaited on the stand-in and completed from the main thread: one post to the stand-in, no pool hop; same 100 ms gap. idle minus this is the facade call's residual cost over a bare post, which before #575 was the pool hop; measured interleaved with idle: repetition i runs control first when i is even, idle first when i is odd, warm-ups included (100 of 200 timed repetitions control first)
- #575 idle n=0: CompleteHostCall to continuation on the render-thread stand-in, idle pool, completed 100 ms after the call parked; measured interleaved with control-no-pool-hop: repetition i runs control first when i is even, idle first when i is odd, warm-ups included (100 of 200 timed repetitions control first)
- #575 held n=0: every pool worker held, released 50 ms after CompleteHostCall; 200 of 200 continuations ran before the release
- #575 held-after-release n=0: release of the gate to continuation, same repetitions

## Setup checks

All 79 cases passed their setup checks.
