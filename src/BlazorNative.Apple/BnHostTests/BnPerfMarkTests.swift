// ─────────────────────────────────────────────────────────────────────────────
// BnPerfMarkTests — 19.2 Task 6. The Verbose gate, the line format and the once-flag of
// BnPerfMark, the iOS twin of BnPerfMarkTest.kt.
//
// Every test uses the point "unit.test" or its own once-flag, so a mark another test's
// runtime writes on a lane thread cannot reach these assertions: the sink is filtered to
// that point. DOES NOT COVER: the sysctl process-start read, which only runs on a device or
// simulator and is not asserted here beyond not crashing; the placement of the marks in
// BnRuntime and BnWidgetMapper, which the perf run measures.
//
// The route, phase 19.7 finding 24. Under OS_ACTIVITY_DT_MODE a mark goes to fd 2 and not to
// os_log; without it, to os_log and not to fd 2. The tests set and clear the variable with
// setenv and unsetenv and put it back as they found it, read fd 2's copy through
// BnPerfMark.consoleForTest and os_log's through BnLog.emitHookForTest, each kept to lines
// written on the test's own thread. writeLine, the one fd-2 write, is read back through a
// pipe. Both the route and the pump's stand-aside read the variable through
// BnStderrPump.osActivityDtMode. The pump reads it once at install and the mark reads it live, so they agree only while nothing sets or clears it after launch, as in an app.
//
// DOES NOT COVER, and no other run does either: that the write goes to fd 2 and not
// another descriptor, and that the line and its newline are one write call. A console run
// cannot tell: devicectl --console and the simulator's capture carry fd 1 as well as fd 2,
// so a write to fd 1 would arrive the same, and a split write shows only if another
// thread's line lands between its halves. Both rest on reading BnPerfMark.writeToStderr,
// which passes STDERR_FILENO, and writeLine, which makes one Darwin.write. The harm if
// either broke is small: on fd 1 the marks still reach both consoles, since the collector
// reads stdout as well as stderr, and a mark split by another thread's line arrives with that line's text
// inside it, which PerfReport's parser refuses as malformed rather than reading a number.
// ─────────────────────────────────────────────────────────────────────────────

import XCTest
@testable import BnHost

final class BnPerfMarkTests: XCTestCase {

    private let point = "unit.test"
    private var lines: [String] = []
    private let linesLock = NSLock()
    private var clockReads = 0
    private var testThread: Thread!
    private var consoleLines: [String] = []
    private var perfLogs: [(Int32, String)] = []
    private var savedDtMode: String?

    override func setUp() {
        super.setUp()
        lines = []
        clockReads = 0
        // The clock counts reads made on this thread only: a runtime thread left over from an
        // earlier test could mark at Verbose and bump a process-wide counter.
        testThread = Thread.current
        BnPerfMark.sinkForTest = { [unowned self] line in
            guard line.hasPrefix("BNPERF \(self.point) ") else { return }
            self.linesLock.lock(); self.lines.append(line); self.linesLock.unlock()
        }
        BnPerfMark.clockForTest = { [unowned self] in
            if Thread.current === self.testThread {
                self.linesLock.lock(); self.clockReads += 1; self.linesLock.unlock()
            }
            return 4242
        }
        consoleLines = []
        perfLogs = []
        savedDtMode = getenv("OS_ACTIVITY_DT_MODE").map { String(cString: $0) }
        // Both routes are read on this thread only, so a mark a leftover runtime thread
        // writes cannot reach the assertions, and no test writes into the runner's stderr.
        BnPerfMark.consoleForTest = { [unowned self] line in
            guard Thread.current === self.testThread else { return }
            self.linesLock.lock(); self.consoleLines.append(line); self.linesLock.unlock()
        }
        BnLog.emitHookForTest = { [unowned self] level, category, message in
            guard Thread.current === self.testThread, category == BnPerfMark.category else { return }
            self.linesLock.lock(); self.perfLogs.append((level, message)); self.linesLock.unlock()
        }
    }

    override func tearDown() {
        BnPerfMark.sinkForTest = nil
        BnPerfMark.clockForTest = nil
        BnPerfMark.consoleForTest = nil
        BnLog.emitHookForTest = nil
        if let saved = savedDtMode { setenv("OS_ACTIVITY_DT_MODE", saved, 1) } else { unsetenv("OS_ACTIVITY_DT_MODE") }
        BnLog.setLevelFromOrdinal(BnLogLevel.unset)
        super.tearDown()
    }

    func testMarkAtWarnReadsNoClockAndWritesNothing() {
        BnLog.setLevelFromOrdinal(BnLogLevel.warn)
        BnPerfMark.mark(point)
        BnPerfMark.mark(point, id: 7)
        BnPerfMark.bootStart()
        BnPerfMark.bootContentOnce(once: BnOnceFlag())
        XCTAssertEqual(clockReads, 0, "below Verbose a mark must not read the clock")
        XCTAssertTrue(lines.isEmpty, "below Verbose a mark must write nothing, got \(lines)")
    }

    func testMarkAtVerboseWritesOneLine() {
        BnLog.setLevelFromOrdinal(BnLogLevel.verbose)
        BnPerfMark.mark(point)
        BnPerfMark.mark(point, id: 9)
        XCTAssertEqual(clockReads, 2)
        XCTAssertEqual(lines.count, 2)
        let first = lines[0].split(separator: " ").map(String.init)
        XCTAssertEqual(first.count, 4, "no id field when id is 0: \(lines[0])")
        XCTAssertEqual(first[0], "BNPERF")
        XCTAssertEqual(first[1], point)
        XCTAssertTrue(first[2].hasPrefix("seq="))
        XCTAssertEqual(first[3], "t=4242")
        let seq1 = Int(first[2].dropFirst(4))
        XCTAssertNotNil(seq1)
        let second = lines[1].split(separator: " ").map(String.init)
        XCTAssertEqual(second.count, 5, "an id field when id is not 0: \(lines[1])")
        XCTAssertEqual(second[4], "id=9")
        XCTAssertEqual(Int(second[2].dropFirst(4)), seq1.map { $0 + 1 }, "seq counts per point")
    }

    func testBootContentFiresOnce() {
        BnLog.setLevelFromOrdinal(BnLogLevel.verbose)
        var contentLines: [String] = []
        BnPerfMark.sinkForTest = { line in
            if line.hasPrefix("BNPERF boot.content ") { contentLines.append(line) }
        }
        let once = BnOnceFlag()
        XCTAssertTrue(BnPerfMark.bootContentPending(once: once))
        BnPerfMark.bootContentOnce(once: once)
        BnPerfMark.bootContentOnce(once: once)
        XCTAssertFalse(BnPerfMark.bootContentPending(once: once))
        XCTAssertEqual(contentLines.count, 1, "boot.content is once per flag, got \(contentLines)")
        XCTAssertTrue(contentLines[0].hasSuffix(" t=4242"))
    }

    func testBootContentConsumesTheFlagBelowVerbose() {
        BnLog.setLevelFromOrdinal(BnLogLevel.warn)
        let once = BnOnceFlag()
        BnPerfMark.bootContentOnce(once: once)
        XCTAssertFalse(BnPerfMark.bootContentPending(once: once),
                       "the flag is consumed at Warn, so the first-content scan stops after boot")
        XCTAssertEqual(clockReads, 0)
    }

    func testBootStartWritesOneLineAtVerbose() {
        BnLog.setLevelFromOrdinal(BnLogLevel.verbose)
        var startLines: [String] = []
        BnPerfMark.sinkForTest = { line in
            if line.hasPrefix("BNPERF boot.start ") { startLines.append(line) }
        }
        BnPerfMark.clockForTest = nil
        BnPerfMark.bootStart()
        XCTAssertEqual(startLines.count, 1)
        let t = startLines.first.flatMap { $0.split(separator: " ").last }.flatMap { UInt64($0.dropFirst(2)) }
        XCTAssertNotNil(t)
        XCTAssertGreaterThan(t ?? 0, 1_500_000_000 * 1_000_000_000, "the process start is a wall clock in ns")
        XCTAssertLessThanOrEqual(t ?? .max, clock_gettime_nsec_np(CLOCK_REALTIME))
    }

    // ── The route, finding 24 ────────────────────────────────────────────────

    func testUnderDtModeAMarkGoesToFd2AndNotToOsLog() {
        setenv("OS_ACTIVITY_DT_MODE", "YES", 1)
        BnLog.setLevelFromOrdinal(BnLogLevel.verbose)
        BnPerfMark.mark(point)
        BnPerfMark.mark(point, id: 3)
        XCTAssertEqual(consoleLines.count, 2,
                       "under OS_ACTIVITY_DT_MODE each mark is written to fd 2 once, got \(consoleLines)")
        XCTAssertEqual(consoleLines, lines, "fd 2 gets the line the sink sees, unchanged")
        XCTAssertTrue(perfLogs.isEmpty,
                      "under OS_ACTIVITY_DT_MODE a mark must not also be an os_log record: with debug "
                      + "enabled the mirror would print it a second time, got \(perfLogs.map { $0.1 })")
    }

    func testWithoutDtModeAMarkGoesToOsLogAndNotToFd2() {
        unsetenv("OS_ACTIVITY_DT_MODE")
        BnLog.setLevelFromOrdinal(BnLogLevel.verbose)
        BnPerfMark.mark(point)
        XCTAssertTrue(consoleLines.isEmpty,
                      "without OS_ACTIVITY_DT_MODE fd 2 is the stderr pump's pipe, so no mark is written "
                      + "there, got \(consoleLines)")
        XCTAssertEqual(perfLogs.count, 1, "without OS_ACTIVITY_DT_MODE a mark is one os_log record")
        XCTAssertEqual(perfLogs.first?.0, BnLogLevel.verbose)
        XCTAssertEqual(perfLogs.first?.1, lines.first)
    }

    func testUnderDtModeAMarkAtWarnWritesNothingToFd2() {
        setenv("OS_ACTIVITY_DT_MODE", "YES", 1)
        BnLog.setLevelFromOrdinal(BnLogLevel.warn)
        BnPerfMark.mark(point)
        BnPerfMark.mark(point, id: 7)
        BnPerfMark.bootStart()
        BnPerfMark.bootContentOnce(once: BnOnceFlag())
        XCTAssertTrue(consoleLines.isEmpty,
                      "the fd-2 write is behind the Verbose gate too, so the default level stays quiet "
                      + "on the console, got \(consoleLines)")
        XCTAssertTrue(perfLogs.isEmpty)
    }

    func testWriteLineIsTheLineAndOneNewline() {
        var fds: [Int32] = [0, 0]
        XCTAssertEqual(pipe(&fds), 0)
        BnPerfMark.writeLine("BNPERF unit.test seq=1 t=4242", toFd: fds[1])
        close(fds[1])
        var bytes: [UInt8] = []
        var buffer = [UInt8](repeating: 0, count: 256)
        while true {
            let n = buffer.withUnsafeMutableBytes { read(fds[0], $0.baseAddress, $0.count) }
            if n <= 0 { break }
            bytes.append(contentsOf: buffer[0..<n])
        }
        close(fds[0])
        XCTAssertEqual(String(decoding: bytes, as: UTF8.self), "BNPERF unit.test seq=1 t=4242\n",
                       "a console line is the mark and exactly one newline")
    }
}
