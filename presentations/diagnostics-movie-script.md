# Denice Diagnostics: movie script

Length: 84 seconds, 12 scenes. Picture: 1920 × 1080, 16:9, 60 fps.

## Brief for the movie agent

**Purpose.** A short film about Denice's Diagnostics feature. It shows two things:
1. How Diagnostics checks and documents every build. Each build carries one script. CI runs that script through the real loader on macOS, Windows and Linux and records the run. The recordings go into the release output and are linked from the pull request.
2. Why those recordings also make good marketing material: each one shows real Denice running on a real machine.

**Audience.** People who follow Denice's development: the team, open-source contributors, and anyone Tim shares the film with. Assume they have never seen Denice.

**Tone.** Calm, confident and plain. The look is dark JARVIS classic: near-black ground, cool blue light. Show, don't sell, and don't hype. Short sentences.

**Status (say it honestly).** The design is decided, and the production build is being built now. The first CI recordings don't exist yet. Don't say or suggest that the feature ships today.

**Assets.** All paths are in the `denice-design-site` worktree, `/Users/timothystockstill/code/macos/denice/denice-design-site/`.

| Asset | Path | How to use it |
|---|---|---|
| The slide deck (the main source) | `presentations/diagnostics.html` | Open it in Chromium at a 1920 × 1080 window as `presentations/diagnostics.html?clean#N`, where N is the slide number. `?clean` hides the slide counter and the key hint. The arrow keys move between slides, and P replays the current slide's animation. Screen-record each slide in turn. |
| The boot show with its sound | Slide 1 of the deck, or `design/orb-startup.html` | Click **Power on** (slide 1) or **Play** (the page). The sound is the "Inviting" sound, made live by the page, so record system audio along with the screen (OBS, or `ffmpeg` with a loopback device). Playwright's video has no audio. |
| The diagnostics run | Slide 3 of the deck | Plays on entry: the OS card, the CPU card, then the end step. It takes about 7 seconds. Press P to play it again. |
| The YAML script | Slide 2 of the deck | Its lines light up in turn. |
| The AAIE logo (Tim's own) | `design/brand/aaie-logo-assembled-02.png` (1800 × 1800, transparent) | Use it for the end card. |
| Real CI recordings (they don't exist yet) | `~/Desktop/denice-diagnostics/diagnostics-<os>.mp4` (`<os>` is `macos`, `windows` or `linux`), each with a result `.txt` | Once the build produces them, cut them into scenes 7 and 9 where the script says so. Until then, use the deck slides named in those scenes, and **don't** present a deck capture as a CI recording. |
| Still references | `/private/tmp/claude-501/s/343433557146/scratchpad/deck/` | Screenshots of every slide, for framing only. They may be cleared on reboot. |

**What it must not do.**
- **No third-party logos.** The Diagnostics cards in Denice show the Apple, Microsoft, Intel, AMD, Arm, Qualcomm, Ubuntu and Tux logos under Tim's attribution-and-opt-out policy. Marketing is different, because a logo there can imply endorsement. Third-party logos must not appear in marketing footage without the owner's permission. The deck already shows Denice's neutral display mark in their place. Don't film `design/diagnostics.html` directly, because it shows the real logos. When the real CI recordings are cut in, crop out or blur every OS and chip-maker logo on the cards.
- **Never call Denice's scripted user an LLM, AI or model**, not on screen and not in the narration. (Tim: "that it's an LLM is NOT noted AND NEVER will BE on the GUI".)
- Don't invent features, numbers, customers, dates or claims. Everything said here traces to Tim's decisions. Don't add any.
- Quote Tim only word for word, as written in this script.
- Don't show readable "Sample:" lines from the speech area of the window. They are design placeholders, not features. Frame the Diagnostics side of the window, as each scene says.
- No stock footage, no other products' screens, and no music you don't have the rights to.
- Don't redraw, recolour or restyle Denice's window, cards, orb or runner. Film them as they render.

**Music.** One original or royalty-free ambient synth bed, about 80 BPM, in A major so it sits under the boot sound's A-major swell. Keep it quiet: duck it 6 dB under narration. It enters after the boot sound (scene 1, 3.5 s) and resolves on the end card.

**Voice.** One calm narrator, about 150 words a minute. Read the narration exactly as written.

**Transitions.** Use crossfades of 12 frames (0.2 s) unless the scene says otherwise. No wipes, spins or flashy effects.

## Scenes

### Scene 1: Power on (0:00–0:08, 8 s)
- **On screen:** Slide 1. Record from the click on **Power on**. The orb starts tight, its core forms the AAIE mark, an abrupt jitter switches it on, and it opens into the Denice orb at idle. Start on a slow push-in (100 % to 104 %) on the window.
- **Narration** (starts at 3.5 s, after the jitter): "This is Denice. Every build runs one script, and records it."
- **On-screen text:** The slide's own title, "Denice Diagnostics", and its line, "Every build runs one script, and records it."
- **Sound:** The boot show's own "Inviting" sound, at full level: the surge, sparkle and thump on the jitter at 2.0 s, and the swell from 2.35 s. The music bed fades in from 3.5 s.
- **Transition out:** A crossfade.

### Scene 2: One script (0:08–0:16, 8 s)
- **On screen:** Slide 2. The YAML script, with its lines lighting up in turn.
- **Narration:** "The script is plain YAML. One per build, kept in the repo's diagnostics folder."
- **On-screen text:** "One script per build." / "Plain YAML, kept in the repo's diagnostics/ folder."
- **Sound:** A soft tick (−18 dB) each time a line group lights.
- **Transition out:** A crossfade.

### Scene 3: Watch it run (0:16–0:27, 11 s)
- **On screen:** Slide 3. Start recording when the slide enters, so the run begins empty. Hold the full window for 2 s, then push in on the Diagnostics display on the right (the cards and the runner) and keep the speech area out of frame. The OS card comes in, then the CPU card, then "end" runs, and the run reads Passed.
- **Narration:** "Denice runs it on screen. A live cursor walks each step: show the OS, show the chip, end. Every step reports its state."
- **On-screen text:** "Watch it run." / "A live cursor walks the script. Each step reports where it is."
- **Sound:** A soft whoosh (−20 dB) as each card enters, and a light two-note chime when the run turns Passed.
- **Transition out:** A crossfade.

### Scene 4: Three views (0:27–0:33, 6 s)
- **On screen:** Slide 4. The Compact, Golden and Full windows. Golden plays its run. Use a slow pan from left to right.
- **Narration:** "The same cards fit Compact, Golden and Full."
- **On-screen text:** "One card, three views." / "The OS card and the CPU card in Compact, Golden and Full."
- **Sound:** The music bed only.
- **Transition out:** A crossfade.

### Scene 5: Nothing made up (0:33–0:40, 7 s)
- **On screen:** Slide 5. The Windows runner's cards in Full. Push in on the two cards until "UBR Unknown" and "Unknown cores" can be read. Keep the speech area out of frame.
- **Narration:** "And nothing is made up. If Denice can't read a fact, it says Unknown."
- **On-screen text:** "Nothing made up." / "A fact Denice can't read says Unknown, with the reason."
- **Sound:** The music bed only.
- **Transition out:** A crossfade.

### Scene 6: Three systems (0:40–0:48, 8 s)
- **On screen:** Slide 6. Light flows from the script, through the real loader, to the macOS, Windows and Linux boxes, and their recording dots blink.
- **Narration:** "On every build, CI launches Denice through the real loader on macOS, Windows and Linux, and records the run."
- **On-screen text:** "Every build, on three systems." / "CI launches Denice through the real loader on macOS, Windows and Linux."
- **Sound:** A low, soft pulse in time with the blinking dots (−22 dB).
- **Transition out:** A crossfade.

### Scene 7: Recorded and kept (0:48–0:56, 8 s)
- **On screen:** Slide 7: the three video tiles and "Release output" and "Linked from the PR". **When the real recordings exist:** from 0:51 to 0:55, play about 1.3 s of each of `~/Desktop/denice-diagnostics/diagnostics-macos.mp4`, `diagnostics-windows.mp4` and `diagnostics-linux.mp4` inside the matching tile, with every logo cropped out or blurred. Until then, hold the slide.
- **Narration:** "The videos and results go into the release output, linked from the pull request."
- **On-screen text:** "Recorded, and kept." / "A video and a result for each system, in the release output and linked from the PR."
- **Sound:** A soft click as each tile lights.
- **Transition out:** A crossfade.

### Scene 8: A build log you can watch (0:56–1:04, 8 s)
- **On screen:** Slide 8. Five "Feature PR" cards rise one after another along a line.
- **Narration:** "That gives us a build log you can watch: a visual record of what we have done."
- **On-screen text:** "A build log you can watch." / Tim's words, exactly as on the slide: "This is how we will start documenting features as they come in with a PR and build the build log and visual notice of what we have done." — Tim
- **Sound:** A soft tick (−18 dB) as each card lands.
- **Transition out:** A crossfade.

### Scene 9: Proof for us, footage for everyone (1:04–1:11, 7 s)
- **On screen:** Slide 9: two windows playing the run, "For the team" on the left and "For everyone else" on the right. **When the real recordings exist:** replace the right-hand window with 6 s of `~/Desktop/denice-diagnostics/diagnostics-macos.mp4`, with every logo cropped out or blurred.
- **Narration:** "The recording that checks a build is also footage of real Denice, on a real machine."
- **On-screen text:** "Proof for us. Footage for everyone." / "The recording that checks a build also shows what Denice can do."
- **Sound:** The music lifts a little here (+2 dB) and then settles.
- **Transition out:** A crossfade.

### Scene 10: Command line only (1:11–1:16, 5 s)
- **On screen:** Slide 10: the terminal with its blinking cursor, showing `denice gui --diagnostics-script <script.yaml> --record <file.mp4>` (the options the build is implementing now; CI adds `--record`), then the lock and "Runs".
- **Narration:** "For now, scripts start only from the command line."
- **On-screen text:** "Command line only." / Tim's words: "Diagnostic scripts must be cli launched for now." — Tim
- **Sound:** A soft lock click when the lock comes into view.
- **Transition out:** A crossfade.

### Scene 11: Where it stands (1:16–1:21, 5 s)
- **On screen:** Slide 11: Design is lit (Decided), Production build pulses (Being built now), and First CI recordings is dim (Next).
- **Narration:** "The design is decided. The build is under way."
- **On-screen text:** "Where it stands." / "The design is decided. The build is under way."
- **Sound:** The music begins to resolve.
- **Transition out:** A 0.5 s fade through black.

### Scene 12: End card (1:21–1:24, 3 s, then hold to black)
- **On screen:** Slide 12: the AAIE logo (`design/brand/aaie-logo-assembled-02.png`), "Denice" and "The Adaptive AI Enterprise". The logo eases from 96 % to 100 %.
- **Narration:** "Denice. From The Adaptive AI Enterprise."
- **On-screen text:** "Denice" / "The Adaptive AI Enterprise"
- **Sound:** The music resolves on an A-major chord and rings out. Fade to black over the last 0.5 s.

## Timing check

| Scene | Start | Length (s) |
|---|---|---|
| 1 Power on | 0:00 | 8 |
| 2 One script | 0:08 | 8 |
| 3 Watch it run | 0:16 | 11 |
| 4 Three views | 0:27 | 6 |
| 5 Nothing made up | 0:33 | 7 |
| 6 Three systems | 0:40 | 8 |
| 7 Recorded and kept | 0:48 | 8 |
| 8 Build log | 0:56 | 8 |
| 9 Proof and footage | 1:04 | 7 |
| 10 Command line only | 1:11 | 5 |
| 11 Where it stands | 1:16 | 5 |
| 12 End card | 1:21 | 3 |
| **Total** | | **84** |
