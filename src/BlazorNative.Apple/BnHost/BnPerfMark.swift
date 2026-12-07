// ─────────────────────────────────────────────────────────────────────────────
// BnPerfMark — the iOS shell's half of the phase 19.2 measurement harness, the
// twin of the Android shell's BnPerfMark.kt.
//
// A mark is one line: `BNPERF <point> seq=<n> t=<ns>`, plus ` id=<handlerId>` on
// `dispatch.post`. `seq` is a per-point counter per process, starting at 1.
// scripts/perf/README.md holds the line contract; tools/BlazorNative.PerfReport
// parses it.
//
// The level gate is `BnLog.isEnabled(BnLogLevel.verbose)`, and it is the first
// statement of [mark]. A mark below Verbose returns there, before the clock read
// and before the line is built. BnPerfMarkTests pins that with a counting clock.
//
// The line goes out through `BnLog.verbose`, category `Perf`, with `.safe`
// privacy, because a REDACTED line would be written as `<private>` and hide the
// numbers. It holds a point name, two counters and a handler id. Every call site
// passes one of the seven point names as a string literal, and
// PerfMarkSiteDriftTests pins that for the Swift sources.
//
// Under `OS_ACTIVITY_DT_MODE` the line goes straight to fd 2 INSTEAD (phase 19.7,
// finding 24, owner's ruling of 2026-12-07). That variable is how a device console
// reads the shell: `devicectl device process launch --console` and simctl's
// `--stderr` file carry fd 1 and fd 2, and BnStderrPump stands aside so fd 2 stays
// the console. The os_log copy cannot be the route there: `BnLog.verbose` is an
// `OSLogType.debug` record, which the DT-mode mirror drops unless debug is enabled
// for the subsystem (finding 22), and a phone offers no way to enable it. So under
// the variable the mark is one `write` of `BNPERF ...` plus a newline to fd 2, and
// NO os_log record: if debug were also enabled, by `log config` on a simulator or
// anything else, the mirror would print a second copy, and the collector requires
// exactly one `boot.start` and one `boot.content`. The level gate is unchanged: the
// fd-2 write is reached only through [write], which every entry point calls after
// its gate. BnPerfMarkTests drives both branches through [consoleForTest].
//
// The variable is read through `BnStderrPump.osActivityDtMode`, the same call the
// pump's stand-aside makes (round 10). The pump reads it once at install and the
// mark reads it live, so a mark goes to fd 2 only when the pump left fd 2 as the
// console as long as nothing sets or clears the variable after launch, as in an app. Not pinned by a test: that the write goes to fd 2
// rather than another descriptor, and that the line and its newline are one write
// call. Both rest on reading [writeToStderr] and [writeLine]; see BnPerfMarkTests'
// header for why no console run checks them.
//
// Threads. Marks come from the main, lane and render threads. `seq` is assigned
// under `lock` and the line is handed to the sink and to fd 2 or BnLog after the
// lock is released, so two threads marking the same point get distinct seq values but their
// lines may reach the log in either order.
//
// Clocks. A span that crosses the shell/.NET boundary reads
// `clock_gettime_nsec_np(CLOCK_UPTIME_RAW)`. Boot is a wall-clock pair:
// `boot.start` is the process start the kernel recorded, `kp_proc.p_starttime`
// from sysctl KERN_PROC_PID, and `boot.content` is `CLOCK_REALTIME`, both in
// nanoseconds since the epoch, so the parser can subtract them. Every read goes
// through [clockForTest] when a test has set it.
// ─────────────────────────────────────────────────────────────────────────────

import Foundation
import Darwin

/// A once-flag a test can own. [BnPerfMark.bootContentOnce] takes one so a test does
/// not depend on the process-wide flag another test could have set first.
final class BnOnceFlag {
    private let lock = NSLock()
    private var fired = false

    /// True for exactly the first caller.
    func fire() -> Bool {
        lock.lock()
        defer { lock.unlock() }
        if fired { return false }
        fired = true
        return true
    }

    var hasFired: Bool {
        lock.lock()
        defer { lock.unlock() }
        return fired
    }
}

enum BnPerfMark {

    static let category = "Perf"

    private static let lock = NSLock()
    private static var seqs: [String: UInt64] = [:]
    private static var clockStorage: (() -> UInt64)?
    private static var sinkStorage: ((String) -> Void)?
    private static var consoleStorage: ((String) -> Void)?

    /// The process-wide flag for `boot.content`.
    static let bootContentFlag = BnOnceFlag()

    /// Replaces the nanosecond clock for [mark], [bootStart] and [bootContentOnce], so a
    /// test can count the reads. Nil in production. Guarded by a lock: marks come from
    /// the main, lane and render threads.
    static var clockForTest: (() -> UInt64)? {
        get { lock.lock(); defer { lock.unlock() }; return clockStorage }
        set { lock.lock(); defer { lock.unlock() }; clockStorage = newValue }
    }

    /// Receives every line [mark] and its boot siblings write, in addition to fd 2 or
    /// `BnLog`. Nil in production.
    static var sinkForTest: ((String) -> Void)? {
        get { lock.lock(); defer { lock.unlock() }; return sinkStorage }
        set { lock.lock(); defer { lock.unlock() }; sinkStorage = newValue }
    }

    /// Receives, instead of fd 2, each line [write] would write to fd 2 under
    /// `OS_ACTIVITY_DT_MODE`, so a test sees that route without writing into the test
    /// runner's own stderr. Nil in production.
    static var consoleForTest: ((String) -> Void)? {
        get { lock.lock(); defer { lock.unlock() }; return consoleStorage }
        set { lock.lock(); defer { lock.unlock() }; consoleStorage = newValue }
    }

    /// Writes one mark for [point] when the level gate is at Verbose or finer.
    /// [id] is written as ` id=<id>` when it is not 0: handler ids start at 1, the same
    /// convention as .NET's BnPerfMarks.
    static func mark(_ point: String, id: UInt64 = 0) {
        guard BnLog.isEnabled(BnLogLevel.verbose) else { return }
        let t = (clockForTest ?? { clock_gettime_nsec_np(CLOCK_UPTIME_RAW) })()
        write(point, t, id)
    }

    /// `boot.start`: the process start the kernel recorded, in wall-clock nanoseconds.
    /// When sysctl cannot say, no mark is written, instead of measuring from a start time
    /// that is not the process's. The collector's boot run waits for both boot points, so
    /// it then times out and fails the phase loudly, naming the missing marks.
    static func bootStart() {
        guard BnLog.isEnabled(BnLogLevel.verbose) else { return }
        let read = clockForTest
        guard let t = read.map({ $0() }) ?? processStartWallNs() else { return }
        write("boot.start", t, 0)
    }

    /// `boot.content`, once per process. The mark is gated like every other, and the
    /// once-flag is consumed whether or not it writes, as on Android. [once] defaults to
    /// the process-wide flag; a test passes its own.
    static func bootContentOnce(once: BnOnceFlag = bootContentFlag) {
        guard once.fire() else { return }
        guard BnLog.isEnabled(BnLogLevel.verbose) else { return }
        let t = (clockForTest ?? { clock_gettime_nsec_np(CLOCK_REALTIME) })()
        write("boot.content", t, 0)
    }

    /// True until [bootContentOnce] has run once on [once]. It takes [once]'s lock, so a
    /// per-batch caller keeps its own record of a false answer and stops asking; see
    /// BnWidgetMapper's `bootContentSeen`.
    static func bootContentPending(once: BnOnceFlag = bootContentFlag) -> Bool {
        !once.hasFired
    }

    /// `kp_proc.p_starttime` of this process, as nanoseconds since the epoch. Nil when
    /// sysctl fails: "now" would be a silently wrong start, and a missing mark fails the
    /// collector's boot run instead.
    private static func processStartWallNs() -> UInt64? {
        var info = kinfo_proc()
        var size = MemoryLayout<kinfo_proc>.stride
        var mib: [Int32] = [CTL_KERN, KERN_PROC, KERN_PROC_PID, getpid()]
        let rc = sysctl(&mib, UInt32(mib.count), &info, &size, nil, 0)
        guard rc == 0 else { return nil }
        let tv = info.kp_proc.p_un.__p_starttime
        return UInt64(tv.tv_sec) * 1_000_000_000 + UInt64(tv.tv_usec) * 1_000
    }

    private static func write(_ point: String, _ t: UInt64, _ id: UInt64) {
        lock.lock()
        let seq = (seqs[point] ?? 0) + 1
        seqs[point] = seq
        let sink = sinkStorage
        let console = consoleStorage
        lock.unlock()
        let line = id != 0 ? "BNPERF \(point) seq=\(seq) t=\(t) id=\(id)" : "BNPERF \(point) seq=\(seq) t=\(t)"
        sink?(line)
        // Exactly one copy per mark: fd 2 under the variable, os_log otherwise; see the
        // file header. The pump's own read of the variable, live on every mark, so the
        // mark goes to fd 2 only when fd 2 is the console, not the pump's pipe, and
        // BnPerfMarkTests can drive both branches with `setenv`.
        if BnStderrPump.osActivityDtMode {
            if let console = console { console(line) } else { writeToStderr(line) }
        } else {
            BnLog.verbose(category, line, privacy: .safe)
        }
    }

    private static func writeToStderr(_ line: String) {
        writeLine(line, toFd: STDERR_FILENO)
    }

    /// The line and its newline in ONE `write` to [fd], so lines written from the main,
    /// lane and render threads cannot interleave mid-line: a mark is far shorter than
    /// PIPE_BUF, so one write to a pipe is atomic. A failed or short write is dropped,
    /// as an os_log record the system dropped would be; the collector then reports the
    /// missing mark. Internal so BnPerfMarkTests can read it back through a pipe.
    /// `Darwin.write`, because inside this enum `write` names [write].
    static func writeLine(_ line: String, toFd fd: Int32) {
        let bytes = Array((line + "\n").utf8)
        _ = bytes.withUnsafeBufferPointer { buf in
            Darwin.write(fd, buf.baseAddress, buf.count)
        }
    }
}
