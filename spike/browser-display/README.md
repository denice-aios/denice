# Denice spike v2: the browser display (your mock-up, built in Denice)

Branch `spike/browser-display` (new, off `origin/working` at 1956311). Draft PR: see the PR link in the report. Recorded Dec 1, 3:18 PM to 3:19 PM US Central, on this Mac (Intel Core i9, osx-x64).

The spec is the approved mock-up, `../display-mockup.html`. Its CSS for the display, the browser box, the toolbar, the address bar, the progress line and the Diagnostics button is copied into `spike/browser-display/pages/display.css` and `main.html`, not redrawn.

## The video

`display-v2.mp4` (79.5 s, 2048x1458) was made by **the app's own recorder** (`gui --record`), app process 71791. The caption at the bottom names each step; it is demo narration only, not part of the design. Times are approximate (within about half a second).

| Time | Step | What it shows |
|---|---|---|
| 0:00 to 0:02 | start | Denice's GPU scene (the orb). The main page loads, then the display opens. |
| 0:02 to 0:07 | 1 | One display with the JARVIS border, showing one tab of the embedded browser (starting state: one tab). Dark page colour (this Mac is in dark mode), frosted over the orb. |
| 0:07 to 0:10 | 2 | The Diagnostics button, upper right, pressed and then released. |
| 0:10 to 0:13 | 3 | A click on a link inside the page. The next page slides in from the right; the progress line runs. |
| 0:13 to 0:17.5 | 4 | A click in the address bar, then `denice.ai/status` typed and Return. In from the right. |
| 0:17.5 to 0:22 | 5 | Back, twice. Each page slides in from the left. |
| 0:22 to 0:25 | 6 | Forward. In from the right. |
| 0:25 to 0:27.5 | 7 | Reload. A fade. |
| 0:27.5 to 0:33 | 8 | `http://example.test/` typed. The lock becomes the red warning icon. |
| 0:33 to 0:36 | 9 | A link back to https. The green lock again. |
| 0:36 to 0:39 | 10 | The move-away button. The display slides out to the right of the screen. |
| 0:39 to 0:42 | 11 | The display comes back in from the right. |
| 0:42 to 0:46 | 12 | Light mode: the page colour is now light, still frosted over the orb. |
| 0:46 to 0:50.5 | 13 | Light: a link (in from the right), then Back (in from the left). |
| 0:50.5 to 0:56 | 14 | Light: out to the right and back in from the right. |
| 0:56 to 0:59.5 | 15 | Dark again: the app follows macOS (dark). |
| 0:59.5 to 1:05.5 | 16 | A second tab is created hidden. The display still shows tab 1. Frames tab 2 painted while hidden: **0**. |
| 1:05.5 to 1:08.5 | 17 | Swap: tab 2 fades into the display; tab 1 is hidden. Back and Forward are disabled (tab 2 has no history yet). |
| 1:08.5 to 1:11.5 | 18 | A link in tab 2, in from the right. |
| 1:11.5 to 1:16 | 19 | Swap back to tab 1: a fade. Its page and history are intact (Back is enabled). Frames tab 1 painted while hidden: **0**. |
| 1:16 to 1:19.5 | 20 | End: 2 tabs, one shown. Frames painted while hidden: tab 1 **0**, tab 2 **0**. |

## How input was delivered

The screen was **not** locked (`IOConsoleLocked` false), but Tim was using the Mac, so no OS-level click or key was sent: that would have moved Tim's own pointer and typed into whatever had focus. Every click and key was an **NSEvent posted into the app's own Cocoa event queue** (`NSApplication postEvent:atStart:`). From that queue on, it takes the same path a real event does: `nextEvent` → `MacGpuWindow.HandleEvent` → the display's hit test → CEF (`SendMouseClickEvent` / `SendKeyEvent`) on the main page or the active tab. `host.log` records each posted event and where it was routed: 15 clicks posted, 15 received, none from anywhere else. A physical click or keypress was not tested.

"Bring the display back", light and dark, "create a hidden tab" and "swap" are the mock-up's **demo-panel** actions. The mock-up has no in-window control for them either, so the demo script calls them directly. Light and dark are switched by setting this app's macOS appearance (`NSApp.appearance`); both browsers follow it, as they would a system change. By default the app follows macOS.

## Item by item against the mock-up

1. **One display over the GPU scene, JARVIS border.** Matches: 1px `#73c8fa` edge at 0.6, 8px radius, accent fill at 0.04, `0 0 10px` glow (the mock-up's `.display` rule). The display is self-contained: `DeniceDisplay.mount(region)` builds it inside any positioned region. Its size here is the mock-up's (10%, 12%, 80% by 78% of the window); no screen layout was built.
2. **One tab shown at a time; one tab to start; hidden tabs created and swapped in; hidden tabs don't paint.** Matches. Tabs are created with `WasHidden(true)` and painted 0 frames while hidden; a swapped-out tab gets `WasHidden(true)` and painted 0 frames.
3. **Controls.** Back, forward, reload; an address bar with the green lock for https and the red warning icon for http; the progress line; the move-away button. Matches the mock-up's markup and icons. Back and Forward are disabled when there is no history.
4. **System-default page colour, frosted.** Matches the mock-up's rules (`Canvas` at 62%, toolbar at 70%, blur 14px, saturate 1.2). Light and dark both shown.
5. **Animations.** Display: out to the right and in from the right (`translateX(130%)`, 0.45 s, the mock-up's curve). Pages: forward and new pages in from the right, back from the left, reload and tab swap fade (0.35 s, 40 px, the mock-up's curve; opacity on CSS `ease` as in the mock-up).
6. **Diagnostics button.** Matches: JARVIS control-button style and the pulse-line icon, upper right.

## What does not match, or works differently

- **Progress line on a tab swap.** The mock-up runs the line on a swap (its pages are fake). Here the line shows only real page loads, so a swap shows no line.
- **The frost is drawn by Denice, not CSS.** CSS `backdrop-filter` cannot see the GPU scene, which is not part of the page. Denice blurs the scene under the browser box itself, on a quarter-size copy (the same picture as a 14 px blur). A full-size blur every frame starved Chromium's own GPU work (10 page frames instead of 109 in the same check run), which made the toolbar lag the page by about half a second during the slide.
- **Text is slightly soft.** Denice's scene and main page are 1024x768 logical and scaled up to the window; the tabs are drawn the same way. This is Denice's existing pipeline, not new.
- **The sample pages and addresses are the mock-up's.** The app serves `https://denice.ai/…` and `http://example.test/` itself in this spike. The lock is decided by the address's scheme, as in the mock-up, not by a certificate check.
- **The video has black side bars.** The recorder fits the 4:3 scene into the window; that is existing behaviour.
- **The first page appears about 1 s after start**, while the Inter font loads from Google Fonts.
- **The JARVIS border values come from the mock-up's CSS** (which names them as JARVIS's). The JARVIS prototype source itself was not opened.

## OPEN DECISION (not decided here)

A real second instance needs its own `CefRequestContext`, which crashed in `--single-process` (`../isolated-request-context-crash.ips`). In this spike the embedded tabs share the main browser's (global) request context: **a real second instance needs multi-process CEF (and redoing audio capture) or the embedded tabs share the main profile.** CEF was not switched to multi-process.

## Files here

- `display-v2.mp4`: the demo.
- `host.log`: the spike host's timestamped log: every command, posted event and its route, navigation and its history index, each transition, the hidden-frame counts, appearance changes.
- `app.log`: the app's console output, with the recorder's statistics.
- `driver.log`: the run script's output (process id, exit, process gone).

Reproduce from the branch: `dotnet build src/Denice.Runtime -c Debug -p:RunAnalyzers=false -p:TreatWarningsAsErrors=false`, then `spike/browser-display/tools/run-demo.sh src/Denice.Runtime/bin/Debug/net10.0 <out-dir>`. The script bundles the build as `Denice.app` (CEF exits with SIGTRAP outside an app bundle). The spike turns on only when the environment variable `DENICE_SPIKE_DIR` is set; that is a spike switch and would never ship.
