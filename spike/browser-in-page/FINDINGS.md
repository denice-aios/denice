# Denice spike: browser in page control (issue #85)

Exploratory, throwaway. Branch `spike/browser-in-page` (off `working` at ed6c772). Recorded Dec 1, 5:14 AM to 5:15 AM US Central.

**Machine note:** this Mac is an Intel Core i9 (x86_64), not Apple Silicon. Everything ran as osx-x64. There is no arm64 machine here to run on.

## The video

`denice-spike-browser-in-page.mp4` (78.9 s) is the two recordings joined. Both were made by **the app's own recorder** (`gui --record`, the frame after `Present`):
- `segment-1-run.mp4` (58.4 s): app process 34098
- `segment-2-restore.mp4` (20.5 s): a new app process, 34489, started after 34098 had exited

The caption at the top of the main page names each step. Times are approximate.

| Time | Step |
|---|---|
| 0:00 to 0:05 | 1. The main page (Denice's main browser) with three page controls, divs A, B and C. Nothing is embedded yet. |
| 0:05 to 0:16 | 2. Tabs 1 to 5 are created in the one CEF runtime. Tabs 1 to 3 appear in A, B and C; tabs 4 and 5 are created hidden. The panel fills in the cost per tab. |
| 0:16 to 0:24 | 3. Navigation inside view A: tab 1 goes to page 2, then page 3, then Back, then Forward. History shows 3 entries. |
| 0:24 to 0:33 | 4. A mouse click on the "Click me" button inside view B. The window's mouse path and hit-test route it to tab 2, which shows `clicks: 1 (trusted=true)`. See the note on clicks below. |
| 0:33 to 0:37 | 5. "Hello Tim" is typed into tab 1's field with CEF key events, and tab 1 is scrolled 600 px with CEF wheel events. |
| 0:37 to 0:52 | 6. Tab swaps. Tab 4 is shown in A while tab 1 is hidden. A and B are swapped, which have different sizes. Tab 1 is shown in C: its counter, its text and its scroll survived. Then ten fast A and C swaps. Timings are in the panel. |
| 0:52 to 0:56 | 7. Div C moves and resizes, and the embedded view follows it every animation frame. |
| 0:56 to 0:58 | 8. Hibernate: the state is written to disk, every browser closes, and the app process exits. |
| 0:58 to 1:19 | 9 and 10. A new process restores from the files on disk. The panel compares tab 1 before and after, Back is tried and does nothing, and the verdict is **NO**. |

**Note on the click:** the screen was locked all night. When the screen is locked, macOS does not deliver hardware mouse clicks to any app. The driver posted a real CGEvent click (`click-driver.log`), but none arrived. After 6 seconds the app posted mouse-down and mouse-up `NSEvent`s into its own Cocoa event queue. From that queue on, the click takes the same path a real click takes: `nextEvent` → `MacGpuWindow.HandleEvent` → the spike's hit-test → `SendMouseClickEvent` on tab 2. `host-run.log` says which way each click came in. A physical click on an unlocked screen was not tested.

## (1) Embedded browser in a page control: WORKS

Each page control (a div) reports its rectangle to the host every animation frame. In the spike that goes over a console channel; a proper build would use the `IApplicationSession` WebSocket. Each tab is a separate CEF browser rendered offscreen into its own Metal layer. `MacGpuWindow.Present` draws that layer at the div's rectangle, clipped to it, over the main page. The recorder captures it with no change.

**Cost per added view** (`host-run.log`). RSS and threads are for the whole app process. Each step was measured 1.5 s after the tab's first frame.

| Step | Create → first frame | RSS | Threads | Child processes |
|---|---|---|---|---|
| main page only | n/a | 219.3 MB | 77 | 0 |
| tab 1 (A) | 110.5 ms | 240.8 MB (+21.5) | 79 (+2) | 0 |
| tab 2 (B) | 53.2 ms | 246.5 MB (+5.7) | 79 (+0) | 0 |
| tab 3 (C) | 59.8 ms | 253.5 MB (+7.0) | 79 (+0) | 0 |
| tab 4 (hidden) | 54.0 ms | 258.9 MB (+5.4) | 79 (+0) | 0 |
| tab 5 (hidden) | 53.7 ms | 263.1 MB (+4.2) | 79 (+0) | 0 |

**Efficiency (Tim's #1):** after the first tab, each added view costs about 55 ms, about 4 to 7 MB of RSS, no new threads and no new process. Nothing is rebuilt: there is one CEF runtime and one message pump, and the app runs CEF with `--single-process`. RSS does not count GPU memory; each view also holds a GPU texture at its own size.

**Fact you need to know:** the tabs share the **global** request context, which is the same profile as the main page. A separate `CefRequestContext` with its own cache path, which would be a truly separate "second instance" profile, **crashes the app** in this single-process configuration. It is a SIGTRAP inside CEF as soon as the first tab is created in that context. Two runs crashed (crash reports from 4:25 AM and 4:28 AM); one is copied here as `isolated-request-context-crash.ips`. So in today's process model, "one second instance" can only mean a group of tabs that share the main profile. An isolated profile would need multi-process CEF.

## (2) Hibernate the ENTIRE browser state to disk: **NO**

This was done for real. The state was written to disk, process 34098 exited, and new process 34489 read those files back. The CEF/Chromium API has no way to save a live page and load it back:
- the JS heap and DOM (live JS state)
- the back/forward history (`GetNavigationEntries` can read it; nothing can set it)
- form contents and scroll position (Chromium only puts these back during its own history restore, which CEF does not expose)

**Files on disk** (`hibernate-files.txt` has the full list with sizes): 191 files, 8.8 MB. The ones that matter:
- `Default/Cookies`: 20,480 bytes
- `Default/Local Storage/leveldb/*`: the 000003.log is 425 bytes
- `Default/Session Storage/*`: the 000003.log is 1,167 bytes
- `hibernate/manifest.json`: 5,588 bytes. The spike wrote this: each tab's URL, the view it was in, its full history entries and its last page state.

**Tab 1 before → after** (`host-restore.log`, `RESTORE_COMPARE`):

| Part | Before | After | Result |
|---|---|---|---|
| Page | page 3 | page 3 | Same URL, but the page reloaded from the manifest URL. That is URL-only, not a restore. |
| Back/forward history | 3 entries, canGoBack true | 1 entry, canGoBack false; Back does nothing | NOT restored |
| Persistent cookie | set 5:14:21 AM | set 5:14:21 AM | **Restored from disk** |
| Session cookie | set 5:14:21 AM | set 5:14:21 AM | **Restored from disk** (`PersistSessionCookies`) |
| localStorage | set 5:14:21 AM | set 5:14:21 AM | **Restored from disk** |
| sessionStorage | set 5:14:21 AM | new value, set 5:15:20 AM | NOT restored. It **is** on disk: `Session Storage` holds the old namespaces. Each new browser gets a new namespace, and CEF has no API to attach an old one. |
| Scroll position | 600 | 0 | NOT restored |
| Form field | "Hello Tim" | "" | NOT restored |
| Live JS counter | 355 | 39 (started again from 0) | NOT restored. The JS heap cannot go to disk. |

Stored on disk and restored: cookies (persistent and session) and localStorage. Everything else is lost: the history, sessionStorage (it is on disk but cannot be reattached), scroll, form contents and the JS heap.

## (3) Swap multiple tabs: WORKS

Swapping only changes which tab's layer each view draws. A hidden tab gets `WasHidden(false)`, and a resize where the sizes differ. Timing is from the request to the first frame of that tab at the view's size:
- show hidden tab 4 in A: **24.4 ms**
- swap A and B, two different sizes (both views): **58.5 ms**
- show tab 1 in C: **14.9 ms**
- 10 fast A and C swaps (both views), from `RAPID_SWAPS`: **mean 20 ms, max 48.2 ms**

Page state survives a swap. Tab 1, hidden and then shown again, kept its counter (178 → 196), its text ("Hello Tim") and its scroll (600 → 600). While a tab is hidden, Chromium slows its timers to about one tick per second; the page keeps running, just slower.

## What a proper design would need
- Split CEF's once-per-process runtime from browser instances. Each browser gets its own client, renderer, frame sink and id. `IPlatformBrowser`, `IDesktopHost.Browser` and `BrowserLayer` become per-browser.
- Layers keyed by id, each with a destination, clip, z-order and DPI scale, in `SceneLayout`, `DesktopFrames` and each OS window (here only `MacGpuWindow` was done).
- A geometry and command channel over the existing `IApplicationSession` WebSocket, not the console. It must handle scroll, clipping by containers, and visibility.
- Input: wheel, keyboard and IME, one focused browser, mouse capture during drags. Only clicks and moves were routed here.
- Decisions for Tim: (a) whether an isolated profile per instance is needed. If so, that means leaving `--single-process`, because a separate request context crashes in it. (b) Hibernate: the only true option is to keep the process alive or suspended; saving to disk gets back cookies and localStorage only. Saving more would mean the page saving its own state, which is not a browser-level restore.

## Files here
- `denice-spike-browser-in-page.mp4`: the demo. `segment-1-run.mp4` and `segment-2-restore.mp4` are its two raw parts.
- `host-run.log`, `host-restore.log`: the host's timestamped log (ms since start): every command, frame timing, measurement, click route and comparison.
- `app-run.log`, `app-restore.log`: the app's console output, including the recorder's statistics.
- `hibernate-files.txt`, `hibernate-manifest.json`: the hibernate evidence.
- `click-driver.log`, `driver.log`: the external driver's output.
- `isolated-request-context-crash.ips`: the crash from a separate request context.
- `work/`: the run folder, including `cef-profile/`, the on-disk profile that was restored.

Reproduce: from the branch, run `dotnet build src/Denice.Runtime -c Debug -p:RunAnalyzers=false -p:TreatWarningsAsErrors=false`. Copy the build output into `Denice.app/Contents/MacOS` with an Info.plist; CEF exits with SIGTRAP when it is not inside an app bundle. Compile `spike/browser-in-page/tools/click.swift`. Then run `spike/browser-in-page/tools/run-demo.sh <Denice.app> <click> <out-dir>`. The spike turns on only when the environment variable `DENICE_SPIKE_DIR` is set; that is a spike switch and would never ship.
