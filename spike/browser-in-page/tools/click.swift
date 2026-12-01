// SPIKE driver: posts a REAL OS mouse click (CGEvent) at a point of the Denice scene (1024x768 logical), after checking
// that the frontmost window under that point is the Denice window of the given process. Usage: click <pid> <sceneX> <sceneY>
import AppKit
import CoreGraphics

let args = CommandLine.arguments
guard args.count == 4, let pid = Int32(args[1]), let sx = Double(args[2]), let sy = Double(args[3]) else {
    print("usage: click <pid> <sceneX> <sceneY>"); exit(2)
}
if let app = NSRunningApplication(processIdentifier: pid) { app.activate(options: [.activateAllWindows]) }
usleep(600_000)
guard let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] else { exit(3) }
guard let mine = list.first(where: { ($0[kCGWindowOwnerPID as String] as? Int32) == pid && ($0[kCGWindowLayer as String] as? Int) == 0 }),
      let b = mine[kCGWindowBounds as String] as? [String: Double] else { print("no Denice window"); exit(4) }
let wx = b["X"]!, wy = b["Y"]!, ww = b["Width"]!, wh = b["Height"]!
// Content area: the window minus the standard title bar.
let titleBar = 28.0
let cw = ww, ch = wh - titleBar
let scale = min(cw / 1024.0, ch / 768.0)
let ox = wx + (cw - 1024.0 * scale) / 2, oy = wy + titleBar + (ch - 768.0 * scale) / 2
let point = CGPoint(x: ox + sx * scale, y: oy + sy * scale)
func layerOf(_ w: [String: Any]) -> Int { (w[kCGWindowLayer as String] as? Int) ?? -1 }
// Safety: the topmost normal window containing the point must be ours.
let top = list.first(where: { (w: [String: Any]) -> Bool in
    guard layerOf(w) == 0, let r = w[kCGWindowBounds as String] as? [String: Double] else { return false }
    return CGRect(x: r["X"]!, y: r["Y"]!, width: r["Width"]!, height: r["Height"]!).contains(point)
})
guard let topWindow = top, (topWindow[kCGWindowOwnerPID as String] as? Int32) == pid else {
    print("refusing: another window is on top at \(point)"); exit(5)
}
let down = CGEvent(mouseEventSource: nil, mouseType: .leftMouseDown, mouseCursorPosition: point, mouseButton: .left)!
let up = CGEvent(mouseEventSource: nil, mouseType: .leftMouseUp, mouseCursorPosition: point, mouseButton: .left)!
CGEvent(mouseEventSource: nil, mouseType: .mouseMoved, mouseCursorPosition: point, mouseButton: .left)!.post(tap: .cghidEventTap)
usleep(150_000)
down.post(tap: .cghidEventTap)
usleep(90_000)
up.post(tap: .cghidEventTap)
print("clicked screen \(point) for scene \(sx),\(sy) window \(b)")
