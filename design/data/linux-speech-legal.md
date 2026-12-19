## Legal evaluation (research, not legal advice)

Researched 2026-12-18 to inform a lawyer's review. Sources read directly: the GPL-3.0 text, the FSF's GPL FAQ, espeak-ng 1.52.0's own files, Debian's copyright file, and the Denice code on `origin/working`. Full data: design site `design/data/linux-speech-legal.json`.

### Verdict

Go ahead, with changes. On the FSF's own published criteria and on ordinary copyright principles, Denice and the helper are two programs, and Denice does not come under GPL-3. Confidence is moderately high, not certain: no court has ruled on a process boundary like this one, and the weak point is that one company wrote both programs for each other.

The plan gets one thing wrong. The run-time download is not what keeps Denice closed. Separate programs may be shipped together, and if the two were one program, a download that Denice performs from Denice.ai's own release would not save it. The legal basis is separate programs at arm's length. That has to be true in substance, not only in the README.

### Recommendations, in order of risk reduced

1. **Get counsel's written confirmation** that Denice and the helper are separate programs, before the helper is released.
2. **Make the helper usable and replaceable without Denice.** A standalone command (text to a WAV file or the sound device), a protocol with its own version numbers, and a Settings entry "speech engine program" that accepts any program speaking the protocol, including a user-built helper, without the pinned checksum.
3. **Keep the protocol engine-neutral and coarse.** Text, voice, rate, pitch and volume in; PCM and start, word, end and error events out, in Web Speech API terms. No Denice-internal identifiers or mixer sizes. Never shared memory or passed file descriptors. Publish the specification under CC0 or MIT.
4. **Rename and reword on the Denice side.** `LinuxHelperProcesses.cs` today says "Starts DENICE's own bundled Linux helpers", lists `denice-speech`, and loads from the `helpers` folder beside the application. All of that contradicts the position and must change before the helper ships.
5. **Rewrite section 4 of the plan and the helper README.** State facts: the helper is GPL because it links espeak-ng, and Denice is a separate program that can use it. Remove "so that any party can use it in compliance" and the claim that the download "keeps the distribution with the helper project".
6. **Show the GPL notices where the user is.** `COPYING`, the notices and a `SOURCE` file inside the downloaded archive, and an entry in Denice's third-party notices with the version, licence and exact source link.
7. **Publish one complete source archive per helper release:** helper source, vendored Rust crates, the full pinned espeak-ng tree, the pinned Sonic library (or a build without it) and the build scripts. Never delete a release that any Denice version still pins. Add a crate-licence check to the helper's CI.
8. **Add a carve-out to Denice's end-user terms:** the helper is a separate program under GPL-3.0-or-later, not part of the licensed software, and open-source licences prevail for their components.
9. **Prefer the distribution's own libespeak-ng when it is installed,** with the downloaded build as the fallback. Denice.ai then conveys only code it wrote.
10. **Ship only espeak-ng's own data.** Build with MBROLA off, check what Debian's `+dfsg` repack removes and remove the same, keep all upstream notices, and mark any patched espeak-ng file with a dated change notice.
11. **Licence the helper repository GPL-3.0-or-later,** with SPDX headers and "Copyright (C) 2026 Denice.ai". Take outside contributions only with DCO sign-off plus a short licence-grant CLA, so Denice.ai keeps the right to relicense its own helper code.
12. **Keep the pin as a documented switch-off,** and keep patentable work in Denice, not in the helper.
13. **Word the privacy notice precisely:** GitHub sees the user's IP address; Denice sends nothing else. Keep the Settings off switch and address override.

### Risks

| Risk | Severity | Why |
|---|---|---|
| The helper is read as a wrapper that makes espeak-ng part of Denice | High impact, low likelihood | The FSF says a wrapper does not help when everything is one program, and that communication "intimate enough, exchanging complex internal data structures" can combine two processes. Text in and audio plus simple events out is not that. The weak facts are common authorship, no other user of the helper, and an exact pin. |
| The plan relies on the run-time download as its legal basis | Medium | The GPL allows separate programs on one medium. If they were one program the download would not cure it. Leaning on it reads as a device. |
| GPL duties are missed because the user never sees the release page | Medium | Denice.ai conveys the helper. The licence text and source directions must reach the user, and each release's source must stay up as long as its binary. |
| The source archive is incomplete | Medium | espeak-ng's build fetches Sonic (Apache-2.0) from the network, and a Rust helper links crates statically. Both are part of the Corresponding Source. |
| Existing Denice code and names say "DENICE's own bundled helper" | Medium | The FSF treats how the software is described as part of the test. |
| Written statements read as a scheme to get round the GPL | Medium | This issue's "Why each step matters legally" section and "presented as general" wording would be used against Denice.ai in a dispute. |
| Denice's terms or installer restrict the helper | Medium | GPL-3 section 10 forbids further restrictions. |
| A checksum-only pin looks like lock-down | Low | Not a legal duty for download-only desktop software. It becomes one if Denice ships on hardware. |
| Non-commercial MBROLA voices shipped by accident | Low | They are not in espeak-ng, and must stay out of the helper's data. |
| Patent licence granted by publishing the helper | Low | It covers Denice.ai patent claims that read on the helper, not on Denice. |
| Privacy and store policy of the automatic download | Low | The connection shows the user's IP address to GitHub. Store rules were not researched. |

### The nine questions

**1. One combined work, or two programs?** Two programs. The FSF: "pipes, sockets and command-line arguments are communication mechanisms normally used between two separate programs. So when they are used for communication, the modules normally are separate programs. But if the semantics of the communication are intimate enough, exchanging complex internal data structures, that too could be a basis to consider the two parts as combined into a larger program." ([FAQ](https://www.gnu.org/licenses/gpl-faq.en.html#MereAggregation))

- The protocol carries text and voice settings in, and PCM audio and start, word, end and error events out. That is what the Web Speech API and speech-dispatcher expose. It is not internal data structures.
- Denice has no espeak-ng code and is not written against espeak-ng's API. `ISpeechEngine` takes a request and receives samples and word positions. Resampling, mixing and event timing are in Denice's `SpeechUtterance`.
- The bundled extension is Denice's own code. It talks only to Denice over a local WebSocket and never to the engine, so it does not bear on the GPL question.
- GPL-3 section 5 leaves outside the licence "separate and independent works, which are not by their nature extensions of the covered work, and which are not combined with it such as to form a larger program". A browser shell is not by its nature an extension of a speech synthesiser, and Denice runs without one.
- Section 2: "The output from running a covered work is covered by this License only if the output, given its content, constitutes a covered work." The audio Denice mixes is not GPL material.
- The "generic helper" framing matters only a little. The FSF calls the test "partly a matter of substance and partly form". Description helps only when it matches what the software really is. Common authorship is not part of the FSF's test, but it means independence must be shown by facts.

**2. Run-time download or bundling?** Legally almost the same. Denice.ai conveys the helper either way ("To 'convey' a work means any kind of propagation that enables other parties to make or receive copies"). The duties:

- Give the licence text with the program (section 4) and keep notices intact.
- Provide complete Corresponding Source. By download this means "clear directions next to the object code saying where to find the Corresponding Source", and "you remain obligated to ensure that it is available for as long as needed" (section 6(d)). No written offer is needed when the source sits beside the binary.
- Add no further restrictions (section 10).
- Installation Information does not apply. A "User Product" is "tangible personal property", and the duty arises only when that product is transferred to the user. Signing keys need not be published.

The download does bring product benefits: clean separation of artefacts, independent helper updates, and a switch-off through the pin.

**3. Does it look like a way round the GPL?** It can, if the generality is only on paper. The FSF's view of "the user does the combining" is the NeXT episode, where shipping object files for users to link "would not evade the requirements" ([source](https://www.gnu.org/philosophy/pragmatic.html)). That was about linking into one program. Here nothing is ever linked, so the question is only whether the two are one program.

- Strengthens the separation: standalone use, an independent protocol version, a user-chosen engine in Settings, a second implementation or client, use of the system's libespeak-ng, distribution packaging, neutral names.
- Weakens it: the `denice-speech` name, a protocol that mirrors Denice's internals, checksum-only acceptance, any move to shared memory (FSF: "pretty much equivalent to dynamic linking"), and Denice documents calling the helper part of Denice.

**4. espeak-ng's licence.** "eSpeak NG Text-to-Speech is released under the GPL version 3 or later license" (README, 1.52.0). Other terms in the tree are all compatible with GPL-3:

- `getopt.c` is 2-clause BSD and is used on Windows only.
- `ieee80.c` is GPL-3-or-later or 2-clause BSD. The older Apple-notice file that Fedora's review flagged was rewritten in 2022.
- Unicode data is under Unicode's terms. speechPlayer is GPL-3-or-later. Sonic is Apache-2.0.
- MBROLA voices "are cost-free for non-commerical purposes, but are not open source". They are not included and must stay out.
- Dictionaries and phoneme data carry no separate licence, so they are GPL-3-or-later as part of the work. Per-file provenance is not documented.
- No trademark claim was found. Use the name only descriptively. A registry search was not done.

**5. Licence for our own helper code.** GPL-3.0-or-later for the whole repository. The binary must be GPL-3 in any case, and "-only" buys nothing. Denice.ai can relicense code it wrote at any time. It loses that for outside contributions taken under the DCO alone, hence DCO plus a short licence-grant CLA.

**6. Patents (section 11).** Publishing the helper grants recipients a royalty-free licence to "all patent claims owned or controlled by the contributor, whether already acquired or hereafter acquired" that the helper as published would infringe. It does not reach Denice. Denice.ai also may not bring a patent claim against anyone over the helper.

**7. Denice's own terms.** They must not call the helper part of the licensed software, apply Denice's restrictions to it, or gate its source behind acceptance. They should carry the carve-out and the in-app notice with a source link. The privacy notice should say that GitHub sees the IP address.

**8. Alternatives.**

| Alternative | Legal effect | Cost to the product |
|---|---|---|
| Helper uses the system's libespeak-ng when installed | Denice.ai conveys only its own code | Needs espeak-ng installed; behaviour varies by version |
| Denice runs the user's installed `espeak-ng` command | Plainest separate-program case; nothing conveyed | No live word positions, so pages lose word events |
| speech-dispatcher | LGPL client library | Returns no audio, so it cannot feed the mixer |
| Flite (permissive licence) | No GPL question | Unmaintained since 2022, English-centred |
| Piper | Same GPL-3 structure | Larger; no word timings from its C API |
| Commercial or cloud engine | No GPL question | Fees, or page text leaves the machine |

**9. Missing or wrong in the plan.**

- Wrong: that bundling would change the legal position; that the download "keeps the distribution with the helper project"; that every listed step is legally essential. Shared code and the pipe protocol are essential. The separate repository and the download are not.
- Missing: in-app and in-archive notices; the terms carve-out; a user-replaceable engine; standalone use; a complete source archive including Sonic and crates; MBROLA off; change notices for patched files; source retention per pinned release; contributor terms; the Denice-side renaming; a rule that the protocol never moves to shared memory; the pin as switch-off (section 8 gives 30 days to cure on a first notice); and what happens if Denice ships on hardware.

### Questions for counsel

1. Do you agree the two are separate works under GPL-3 section 5 and under US and EU copyright law? Does common authorship change that?
2. Which cases on interoperating works without copying should we weigh? Candidates, not re-checked here: Lewis Galoob v. Nintendo, Micro Star v. FormGen, Oracle v. Google, SAS Institute v. World Programming.
3. Does run-time download versus bundling matter legally?
4. Are in-archive licence files plus an in-app notice enough for sections 4 and 6(d) in every market?
5. Please draft the end-user terms carve-out.
6. Confirm "User Product" does not reach download-only desktop software, and what changes on hardware.
7. Which Denice.ai patent claims, present or future, would section 11 license?
8. Is DCO plus a licence-grant CLA the right instrument, and should the protocol specification be CC0 or MIT?
9. Is espeak-ng's own licence statement plus Debian's acceptance enough for dictionary provenance, or is an audit of the shipped languages needed?
10. Is any trademark claimed in "eSpeak NG" in our markets?
11. Do Artifex v. Hancom and the reported December 2025 ruling in SFC v. Vizio change who can sue or the remedies?
12. Is privacy-notice disclosure of the GitHub download sufficient, or is a first-run notice needed?

### Primary sources

- GPL-3.0: https://www.gnu.org/licenses/gpl-3.0.html (sections 0, 1, 2, 4, 5, 6, 8, 10, 11)
- FSF GPL FAQ: [aggregate](https://www.gnu.org/licenses/gpl-faq.en.html#MereAggregation), [plug-ins](https://www.gnu.org/licenses/gpl-faq.en.html#GPLPlugins), [nonfree program loading a GPL plug-in](https://www.gnu.org/licenses/gpl-faq.en.html#NFUseGPLPlugins), [proprietary system](https://www.gnu.org/licenses/gpl-faq.en.html#GPLInProprietarySystem), [wrapper](https://www.gnu.org/licenses/gpl-faq.en.html#GPLWrapper), [module licence](https://www.gnu.org/licenses/gpl-faq.en.html#GPLModuleLicense), [source on a different site](https://www.gnu.org/licenses/gpl-faq.en.html#SourceAndBinaryOnDifferentSites), [tivoization](https://www.gnu.org/licenses/gpl-faq.en.html#Tivoization), [signing keys](https://www.gnu.org/licenses/gpl-faq.en.html#GiveUpKeys), [two-party circumvention](https://www.gnu.org/licenses/gpl-faq.en.html#TwoPartyTivoization)
- FSF, "Copyleft: Pragmatic Idealism" (NeXT): https://www.gnu.org/philosophy/pragmatic.html
- espeak-ng 1.52.0: [README](https://github.com/espeak-ng/espeak-ng/blob/1.52.0/README.md), [COPYING](https://github.com/espeak-ng/espeak-ng/blob/1.52.0/COPYING), [MBROLA](https://github.com/espeak-ng/espeak-ng/blob/1.52.0/docs/mbrola.md), [deps.cmake](https://github.com/espeak-ng/espeak-ng/blob/1.52.0/cmake/deps.cmake), [ieee80.c](https://github.com/espeak-ng/espeak-ng/blob/1.52.0/src/libespeak-ng/ieee80.c)
- Debian's copyright file for espeak-ng: https://sources.debian.org/data/main/e/espeak-ng/1.52.0%2Bdfsg-5/debian/copyright
- Fedora review of the old `ieee80.c`: https://bugzilla.redhat.com/show_bug.cgi?id=1376900
- Developer Certificate of Origin: https://developercertificate.org/

Not reached in this research: Fedora's legal-list thread (access denied) and the copyleft.org guide (page unavailable).
