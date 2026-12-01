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

- Started: 2026-11-30 17:16:11 UTC
- Commit: b6a44c0b
- Runtime: .NET 11.0.0, linux-x64
- OS: Debian GNU/Linux 13 (trixie), 12 logical CPUs
- Build: Release; TieredCompilation in runtimeconfig: false
- GC: workstation, latency mode Interactive
- Stopwatch: 1000000000 ticks/s, high resolution True

## Method

A Stopwatch loop: 200 warm-up repetitions, then 1000 timed ones for #12 and #13 and 200 for #575, each repetition timed on its own. Quartiles use linear interpolation, the method of PerfReport. #12 rebuilds its tree before every repetition, outside the timed region. #13's tree is read-only under the timed call. Each case checks its setup before it times anything, and a case whose check fails prints no numbers. The `scale count` case is one of those checks: it fails when a sample page no longer mounts or the counter's reflection no longer finds its fields, and then the bench exits 1 and the realistic-scale rows are skipped, while the fixed-size rows still run and are valid. So an exit 1 whose only failed case is `scale count` means the sample app changed, not that a measurement is bad. The file headers of RemoveComponentBench.cs, TranslateBench.cs and HostCallHopBench.cs say what each case builds and times.

- **#12** times `NativeWidgetTree.RemoveComponent`'s bucket scan and `RemoveComponentSlot`'s list removal, as `NativeRenderer.CleanupDisposedComponent` calls them for one disposed child, with N sibling components in one parent's slot list. `cleanup` is the parent lookup and both calls, `slot-remove` is the lookup + `RemoveComponentSlot`, `bucket-scan` is `RemoveComponent` alone. A case name ending in `-bucketsB` has B buckets in all; otherwise the tree has N + 2.
- **#13** times one `TranslateToHostInsertIndex`, the translation behind one mid-list insert patch, which recomputes the component-slot chain's base offset every call. `depth-*` rows are a chain of N components at width 1, `width-*` rows N component slots in the anchor bucket at depth 1. `depth-patch`, `depth-frame` and the `width-*` rows insert mid-list in the bottom bucket, so `HasHostViewsAfter` returns there without recursing and the depth cost is `HostBaseOffset`'s chain walk. `depth-tail-*` rows insert at the end of the bottom bucket with the only later view in the anchor, so `HasHostViewsAfter` finds no view in any chain bucket and climbs every one of them to the anchor, which the setup check replays bucket by bucket through the tree's public reads. At each bucket it climbs it counts the whole subtree below, which makes the call quadratic in depth. `depth-tail-frame` runs only up to depth 100: beyond it, 1200 repetitions of 51 quadratic calls would not fit the 10-minute deadline. `*-frame` rows time 51 identical warm translations against an unchanged tree in one region: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost, since the click's patches are all ReplaceText, and not a bound in either direction, since a real frame of inserts lengthens the lists as it goes and runs on colder caches.
- **#575** times `NativeShellBridge.CompleteHostCall` to the awaiting method's continuation on a single-threaded SynchronizationContext standing in for the render thread, through `CheckGeolocationPermissionAsync`. `idle` has a free pool and completes 100 ms after the call parks, so the threads involved have gone idle. `held` holds every pool worker from before the completion and releases them 50 ms after it; `held-after-release` is the release-to-continuation part of the same repetitions. `control-no-pool-hop` awaits a bare TaskCompletionSource on the stand-in with the idle case's gap: one post and no pool hop, so `idle` minus it is the pool hop's share. The `idle` and `control-no-pool-hop` figures are this host's thread-wake latencies, which vary with the machine and its load: quote `idle - control-no-pool-hop`, the cost of the pool hop, not either figure alone.

## Results

| issue | case | n | unit | median | Q1 | Q3 | IQR | reps | setup |
|---|---|---|---|---|---|---|---|---|---|
| timer | empty-region | 0 | ns | 24.000 | 24.000 | 24.000 | 0.000 | 1000 | passed |
| #12 | cleanup-first | 10 | ns | 164.000 | 151.000 | 178.250 | 27.250 | 1000 | passed |
| #12 | cleanup-middle | 10 | ns | 164.000 | 149.000 | 166.000 | 17.000 | 1000 | passed |
| #12 | cleanup-last | 10 | ns | 157.000 | 138.000 | 178.000 | 40.000 | 1000 | passed |
| #12 | slot-remove-first | 10 | ns | 46.000 | 45.000 | 49.000 | 4.000 | 1000 | passed |
| #12 | slot-remove-middle | 10 | ns | 45.000 | 44.000 | 50.000 | 6.000 | 1000 | passed |
| #12 | slot-remove-last | 10 | ns | 40.000 | 39.000 | 45.000 | 6.000 | 1000 | passed |
| #12 | bucket-scan-first | 10 | ns | 129.000 | 113.000 | 132.000 | 19.000 | 1000 | passed |
| #12 | bucket-scan-middle | 10 | ns | 129.500 | 115.000 | 133.000 | 18.000 | 1000 | passed |
| #12 | bucket-scan-last | 10 | ns | 113.000 | 112.000 | 114.000 | 2.000 | 1000 | passed |
| #12 | cleanup-first | 100 | ns | 475.000 | 466.000 | 523.000 | 57.000 | 1000 | passed |
| #12 | cleanup-middle | 100 | ns | 512.500 | 494.000 | 561.250 | 67.250 | 1000 | passed |
| #12 | cleanup-last | 100 | ns | 490.000 | 484.000 | 506.000 | 22.000 | 1000 | passed |
| #12 | slot-remove-first | 100 | ns | 53.000 | 51.000 | 56.000 | 5.000 | 1000 | passed |
| #12 | slot-remove-middle | 100 | ns | 69.000 | 67.000 | 71.000 | 4.000 | 1000 | passed |
| #12 | slot-remove-last | 100 | ns | 69.000 | 68.000 | 71.000 | 3.000 | 1000 | passed |
| #12 | bucket-scan-first | 100 | ns | 428.000 | 424.000 | 438.000 | 14.000 | 1000 | passed |
| #12 | bucket-scan-middle | 100 | ns | 436.000 | 433.000 | 443.000 | 10.000 | 1000 | passed |
| #12 | bucket-scan-last | 100 | ns | 430.000 | 423.000 | 438.000 | 15.000 | 1000 | passed |
| #12 | cleanup-first | 1000 | ns | 3582.000 | 3569.000 | 3615.000 | 46.000 | 1000 | passed |
| #12 | cleanup-middle | 1000 | ns | 3707.000 | 3664.000 | 3900.250 | 236.250 | 1000 | passed |
| #12 | cleanup-last | 1000 | ns | 3750.000 | 3730.000 | 3957.000 | 227.000 | 1000 | passed |
| #12 | slot-remove-first | 1000 | ns | 142.000 | 136.000 | 148.000 | 12.000 | 1000 | passed |
| #12 | slot-remove-middle | 1000 | ns | 221.000 | 216.000 | 232.000 | 16.000 | 1000 | passed |
| #12 | slot-remove-last | 1000 | ns | 308.000 | 296.000 | 318.000 | 22.000 | 1000 | passed |
| #12 | bucket-scan-first | 1000 | ns | 3478.000 | 3456.000 | 3670.000 | 214.000 | 1000 | passed |
| #12 | bucket-scan-middle | 1000 | ns | 3487.000 | 3471.000 | 3547.000 | 76.000 | 1000 | passed |
| #12 | bucket-scan-last | 1000 | ns | 3474.000 | 3449.000 | 3637.000 | 188.000 | 1000 | passed |
| #12 | cleanup-first-buckets108 | 52 | ns | 506.000 | 488.000 | 543.250 | 55.250 | 1000 | passed |
| #12 | cleanup-middle-buckets108 | 52 | ns | 535.000 | 507.000 | 563.000 | 56.000 | 1000 | passed |
| #12 | cleanup-last-buckets108 | 52 | ns | 537.000 | 533.000 | 545.000 | 12.000 | 1000 | passed |
| #12 | slot-remove-first-buckets108 | 52 | ns | 52.000 | 50.000 | 55.000 | 5.000 | 1000 | passed |
| #12 | slot-remove-middle-buckets108 | 52 | ns | 52.000 | 51.000 | 55.000 | 4.000 | 1000 | passed |
| #12 | slot-remove-last-buckets108 | 52 | ns | 59.000 | 57.000 | 62.000 | 5.000 | 1000 | passed |
| #12 | bucket-scan-first-buckets108 | 52 | ns | 447.000 | 444.000 | 455.000 | 11.000 | 1000 | passed |
| #12 | bucket-scan-middle-buckets108 | 52 | ns | 464.000 | 459.000 | 474.250 | 15.250 | 1000 | passed |
| #12 | bucket-scan-last-buckets108 | 52 | ns | 463.000 | 457.000 | 472.000 | 15.000 | 1000 | passed |
| #12 | cleanup-first-buckets1080 | 520 | ns | 3804.000 | 3790.000 | 3851.000 | 61.000 | 1000 | passed |
| #12 | cleanup-middle-buckets1080 | 520 | ns | 4085.500 | 3876.000 | 4132.500 | 256.500 | 1000 | passed |
| #12 | cleanup-last-buckets1080 | 520 | ns | 3925.500 | 3896.000 | 4158.000 | 262.000 | 1000 | passed |
| #12 | slot-remove-first-buckets1080 | 520 | ns | 101.000 | 98.000 | 105.000 | 7.000 | 1000 | passed |
| #12 | slot-remove-middle-buckets1080 | 520 | ns | 148.000 | 144.000 | 155.000 | 11.000 | 1000 | passed |
| #12 | slot-remove-last-buckets1080 | 520 | ns | 182.000 | 178.000 | 189.250 | 11.250 | 1000 | passed |
| #12 | bucket-scan-first-buckets1080 | 520 | ns | 3944.000 | 3734.750 | 4011.750 | 277.000 | 1000 | passed |
| #12 | bucket-scan-middle-buckets1080 | 520 | ns | 3898.500 | 3740.000 | 3973.000 | 233.000 | 1000 | passed |
| #12 | bucket-scan-last-buckets1080 | 520 | ns | 3969.000 | 3946.750 | 4026.000 | 79.250 | 1000 | passed |
| #13 | depth-patch | 3 | ns | 106.000 | 105.000 | 107.000 | 2.000 | 1000 | passed |
| #13 | depth-frame | 3 | us | 4.165 | 4.145 | 4.182 | 0.037 | 1000 | passed |
| #13 | depth-patch | 10 | ns | 247.000 | 246.000 | 249.000 | 3.000 | 1000 | passed |
| #13 | depth-frame | 10 | us | 11.419 | 11.373 | 11.894 | 0.521 | 1000 | passed |
| #13 | depth-patch | 30 | ns | 747.000 | 732.000 | 761.000 | 29.000 | 1000 | passed |
| #13 | depth-frame | 30 | us | 35.791 | 33.819 | 36.028 | 2.209 | 1000 | passed |
| #13 | depth-patch | 100 | ns | 2739.000 | 2699.750 | 2806.000 | 106.250 | 1000 | passed |
| #13 | depth-frame | 100 | us | 133.547 | 128.221 | 136.082 | 7.861 | 1000 | passed |
| #13 | depth-patch | 1000 | ns | 27756.000 | 27599.500 | 28032.750 | 433.250 | 1000 | passed |
| #13 | depth-frame | 1000 | us | 1353.662 | 1331.588 | 1403.418 | 71.830 | 1000 | passed |
| #13 | depth-tail-patch | 3 | ns | 317.000 | 315.000 | 320.000 | 5.000 | 1000 | passed |
| #13 | depth-tail-frame | 3 | us | 15.502 | 15.323 | 15.708 | 0.385 | 1000 | passed |
| #13 | depth-tail-patch | 10 | ns | 1998.000 | 1965.000 | 2067.000 | 102.000 | 1000 | passed |
| #13 | depth-tail-frame | 10 | us | 100.612 | 99.692 | 104.454 | 4.761 | 1000 | passed |
| #13 | depth-tail-patch | 30 | ns | 15572.500 | 15371.000 | 16134.500 | 763.500 | 1000 | passed |
| #13 | depth-tail-frame | 30 | us | 793.776 | 788.267 | 808.984 | 20.717 | 1000 | passed |
| #13 | depth-tail-patch | 100 | ns | 168294.000 | 159720.500 | 171323.000 | 11602.500 | 1000 | passed |
| #13 | depth-tail-frame | 100 | us | 8247.471 | 8168.065 | 8401.076 | 233.012 | 1000 | passed |
| #13 | depth-tail-patch | 1000 | ns | 16128673.000 | 16020781.750 | 16383852.750 | 363071.000 | 1000 | passed |
| #13 | width-patch | 10 | ns | 156.000 | 151.000 | 161.000 | 10.000 | 1000 | passed |
| #13 | width-frame | 10 | us | 7.186 | 6.989 | 7.315 | 0.326 | 1000 | passed |
| #13 | width-patch | 52 | ns | 598.000 | 589.000 | 613.000 | 24.000 | 1000 | passed |
| #13 | width-frame | 52 | us | 29.321 | 29.116 | 29.872 | 0.756 | 1000 | passed |
| #13 | width-patch | 100 | ns | 1157.500 | 1143.000 | 1190.000 | 47.000 | 1000 | passed |
| #13 | width-frame | 100 | us | 59.035 | 57.828 | 60.702 | 2.874 | 1000 | passed |
| #13 | width-patch | 520 | ns | 5992.000 | 5943.000 | 6060.000 | 117.000 | 1000 | passed |
| #13 | width-frame | 520 | us | 306.152 | 302.897 | 313.837 | 10.941 | 1000 | passed |
| #13 | width-patch | 1000 | ns | 12212.500 | 11829.000 | 12594.000 | 765.000 | 1000 | passed |
| #13 | width-frame | 1000 | us | 606.626 | 596.322 | 630.806 | 34.483 | 1000 | passed |
| #575 | control-no-pool-hop | 0 | us | 157.388 | 125.927 | 204.156 | 78.230 | 200 | passed |
| #575 | idle | 0 | us | 303.022 | 239.819 | 362.235 | 122.416 | 200 | passed |
| #575 | held | 0 | us | 50136.499 | 50102.030 | 50199.696 | 97.666 | 200 | passed |
| #575 | held-after-release | 0 | us | 136.127 | 101.675 | 199.098 | 97.423 | 200 | passed |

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
- #575 control-no-pool-hop n=0: a TaskCompletionSource with RunContinuationsAsynchronously, awaited on the stand-in and completed from the main thread: one post to the stand-in, no pool hop; same 100 ms gap. idle minus this is the pool hop's share
- #575 idle n=0: CompleteHostCall to continuation on the render-thread stand-in, idle pool, completed 100 ms after the call parked
- #575 held n=0: every pool worker held, released 50 ms after CompleteHostCall; 0 of 200 continuations ran before the release
- #575 held-after-release n=0: release of the gate to continuation, same repetitions

## Setup checks

All 79 cases passed their setup checks.
