// THROWAWAY (branch mp-proof): prints, for each process id given, the name macOS shows for the app (menu bar) and the
// titles of its on-screen windows.
import AppKit
import CoreGraphics

let pids = CommandLine.arguments.dropFirst().compactMap { Int32($0) }
let windows = (CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]]) ?? []
if let front = NSWorkspace.shared.frontmostApplication {
    print("frontmost app: pid \(front.processIdentifier) name \"\(front.localizedName ?? "-")\" bundle \(front.bundleURL?.path ?? "-")")
}
for pid in pids {
    guard let app = NSRunningApplication(processIdentifier: pid) else { print("pid \(pid): not an app"); continue }
    print("pid \(pid): app name (localizedName) \"\(app.localizedName ?? "-")\" bundle id \(app.bundleIdentifier ?? "-") bundle \(app.bundleURL?.path ?? "-") activation \(app.activationPolicy.rawValue)")
    for w in windows where (w[kCGWindowOwnerPID as String] as? Int32) == pid {
        let owner = w[kCGWindowOwnerName as String] as? String ?? "-"
        let title = w[kCGWindowName as String] as? String ?? "(no title readable)"
        let layer = w[kCGWindowLayer as String] as? Int ?? -1
        print("pid \(pid): window owner \"\(owner)\" title \"\(title)\" layer \(layer)")
    }
}
