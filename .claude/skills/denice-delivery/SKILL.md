---
name: denice-delivery
description: Deliver Denice work through a pull request and report it after a release. Use when opening a pull request into working, a promotion (working to fast, fast to dev, dev to main) or an urgent fix into main in denice-aios/denice, when closing or cancelling a work item, and after a release publishes. Covers the Work block, the approval recheck, CI cost rules, issue closures, cancelled work, work needing no release and what each channel may claim.
---

# Deliver the work (denice-delivery)

This skill runs from opening a pull request to reporting what a release delivered. Defining the issue is the denice-work-definition skill; implementing it is the denice-development skill.

The rules come from the specification, `docs/feature-release-tracking-spec.html` (sections "When is the work ready for a pull request?", "What stops a merge?", "When is a Task or Feature finished?" and "What did this version ship?"). Each step names the approved requirement it follows by its permanent moniker; the requirement's text is at the end of the specification under "Approved requirements in full".

## Inputs

- The branch.
- The issues the pull request addresses.
- CI records: the pull request's runs, completion records on the issues and, after a release, its signed `release-record.json`.

## Reserved for a person

- The merge approval rules already in force. This skill changes none of them.
- Everything the other two skills reserve: approving public wording (except an in-scope Task description), approving a separate Task pull request, accepting a demonstration exception, resolving a challenge, and UAT sign-off on a Feature's recording.

## Records it leaves

- A pull request whose description carries a `Work:` block.
- Issue closures, each after the record that justifies it.
- A release-report comment after a release.

## CI costs and the developer's Mac

- Push once per finished change, after the local checks pass. Never push to find out whether something works.
- CI minutes cost real money. A fix found while working on a pull request goes into that pull request, not a new one. Rerun a job only for a real cause.
- The developer's Mac is not a CI runner. Run at most one local build or test run at a time across all agents, check the load with `uptime` first, and do not start while it is above about 12. Three-OS builds, publishes and the CrossPlatform and GPU suites run in CI.

## Steps

### 1. Check which pull request may open (`task-pr-exception`)

- A completed Feature, a completed Bug fix or a promotion: open it without prior approval. Existing merge approval rules still apply.
- A separate Task pull request: only when the developer's `/denice approve task-pr <request-id> sha256:<hash>` for that Task's request was posted before the pull request opens (denice-development skill, step 6). Otherwise stop.

### 2. Repeat the approval check for every issue (`ci-enforcement`, `work-approval`)

For every issue the pull request will name, run:

```
python3 eng/work/validate.py issue <n> --require-approval
```

Each must print `#<n>: passes`. A failure here is the same failure CI's `work-check` job would report; fix it with the denice-work-definition skill before opening the pull request. Work approval must be Approved and the current public text must have a current approval; a Task needs its parent Feature approved too.

### 3. Write the Work block (`agent-links`, `pr-content`)

Every pull request names the issues it addresses in a `Work:` block in its description. Each line names one issue by number and says whether the pull request `completes` it or `contributes` to it, followed by the requirement monikers it addresses. The description also gives the user impact and the verification. Spec 4.1:

```
Restore all browser tabs

Work:
- #410 completes  tabs-r1 tabs-r3
- #411 completes
- #412 completes
Impact: Every tab, including duplicates, reopens after a crash.
Verification: RestoreTabsTests (tabs-r1, tabs-r3) on all targets; recording diagnostics/restore-tabs.yaml.
CI: +osx-arm64
```

- Never use GitHub's closing keywords (`Fixes #n`, `Closes #n`). The relationship is the `Work:` block; the agent closes issues itself (step 7).
- A contribution leaves the issue open (`pr-content`).
- Write the title and description in clean, professional prose. Never copy the developer's raw words.
- Add a `CI:` line only when the work needs jobs beyond the branch's defaults, for example a GPU change (README, "Adding jobs to one pull request").

What each kind of pull request names (spec 4.3):

| Kind | Its Work block names |
|---|---|
| Regular pull request into working | The issues it completes or contributes to. |
| Urgent fix into main | A Bug or a Feature (`agent-links`). Backmerge pull requests carry the links down to the other branches. |
| Promotion (working to fast, fast to dev, dev to main) | Only work introduced during the move. The work the promotion carries is found from the merged pull requests it brings (`reuse-links`). |
| A revert or any other new change | Its own issue; a revert gets a fresh Work block like any new change. |

### 4. Check the description locally (`ci-enforcement`)

Save the description to a file and run the same check CI runs:

```
python3 eng/work/validate.py pr --body-file <file> --base <branch>
```

`<branch>` is the pull request's base: `working`, `fast`, `dev` or `main`. Fix every problem it names, then open the pull request with that file as its body.

### 5. Watch CI and fix what it names (`ci-enforcement`)

Read the run's result. When `work-check` fails, its message names the issue, the broken rule and the correction; make that correction on the issue or in the description. Editing the description's `CI:` line starts a run; editing the rest of the description or the title runs nothing.

### 6. Merge under the rules already in force

This skill adds no merge rule. CI's `work-check` repeats its checks in the merge queue, UAT included: the merge that finishes a Feature waits for a maintainer's or administrator's approval of its recording (denice-development skill, step 5).

### 7. Close each issue after the record that justifies it (`pr-content`, `non-release-work`)

A manual close alone proves nothing; closure follows CI's completion records (spec 6).

- **Task**: close it once its completing pull request has merged into working, the required checks pass and CI has recorded it complete. Its Feature stays open while other required work is unfinished.
- **Feature**: close it once CI has posted the `/denice development #<n>` comment on it, which means all its required work merged into working and the required checks passed.
- **Bug**: close it once its completing pull request has merged into its destination and the required checks pass.
- **Work needing no release** (`release-needed: false`): it is complete when its completing pull request merges and its checks pass (`non-release-work`).
- **A contribution** never closes an issue.

### 8. Cancel work (`cancelled-work`)

Write the cancellation reason in `cancellation:` in clean prose and get it approved as public text (denice-work-definition skill, steps 9 and 10). Then close the issue with reason not planned. Its history, pull requests and records stay. Cancelled work is never listed as delivered and is never featured. A cancelled CI run alone cannot cancel a Feature.

### 9. Report what a release delivered (`release-contents`, `availability`, `channel-independence`)

Qualifying pushes to fast, dev and main publish Alpha, Beta and Stable. After a release publishes, read its signed `release-record.json` and post the release-report comment on each issue it lists under `delivered`. Verify it first with `python3 eng/work/release.py verify` against the downloaded release files, as the release job does. Each target's test results are the published `tests-<rid>.json` the record names by hash, with the run that produced them; never fill a result in from elsewhere.

- **What a release delivered** (`release-contents`): the completed Features and fixes in its `delivered` list. Tasks and other partial work appear only under `history` and never mark a Feature as delivered.
- **Where a Feature is available** (`availability`): in a channel only from the first published version in that channel whose record lists it. Before that, it is planned there, not installable.
- **Channels are independent** (`channel-independence`): an urgent fix into main appears first in Stable. Never say Alpha or Beta has it until their own published release records list it.
- If the live download check after publication fails, report a defect in an already published release. Never describe that version as having passed all checks.

## Before reporting the delivery done

Every named issue passed `--require-approval` before the pull request opened, the pull request carries a valid `Work:` block, CI's runs for its head have been read, and every closed issue has the record that justifies its closure.

When reviewing the change, or when another agent's review runs, check every renamed or moved test method: a C# test must carry `[RenamedFrom("<old full name>")]` and a Rust test a `/// RenamedFrom: <old test path>` comment immediately above it, naming exactly one former test. A rename without its marker is a defect the review fixes before reporting; it needs no separate human approval.
