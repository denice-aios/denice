---
name: denice-development
description: Implement and test approved Denice work. Use when starting work on a branch for a Feature, Task or Bug in denice-aios/denice, before each CI probe, and when a change touches work already merged into working. Covers the approval gate before code changes, the Feature branch, targeted probes, requirement-to-test links, the demonstration recording, separate Task pull requests and corrections to merged or locked work.
---

# Implement the work (denice-development)

This skill runs from the first code change to the moment the implementation is complete. Defining the issue is the denice-work-definition skill; the pull request, issue closures and release reporting are the denice-delivery skill.

The rules come from the specification, `docs/feature-release-tracking-spec.html` (sections "When is the work ready for a pull request?", "When is a Task or Feature finished?", "Which test checked which promise?" and "How do we know the recording shows this change?"). Each step names the approved requirement it follows by its permanent moniker; the requirement's text is at the end of the specification under "Approved requirements in full".

## Inputs

- The issue numbers of the work: the Feature and its Tasks, or the Bug.
- The branch.

## Reserved for a person

- Approving a separate Task pull request: the developer posts `/denice approve task-pr <request-id> sha256:<hash>` (step 6). The agent never posts it, even though it works under the same GitHub account.
- Everything the denice-work-definition skill reserves: approving public wording (except an in-scope Task description), accepting a demonstration exception and resolving a challenge.
- UAT sign-off (step 5): a reviewer with Maintain or Admin access to denice-aios/denice watches the Feature's recording on Denice.ai and approves or rejects that exact recording.

## Records it leaves

- Commits on the Feature branch.
- Probe requests that carry `work: {issue: <n>}`.
- `[Checks("<moniker>")]` markers on C# tests and `/// Checks: <moniker>` lines on Rust tests.
- Corrections as new Tasks or new Features, with `corrects:`.

## Local work and CI

The developer's Mac is not a CI runner. Run at most one local build or test run at a time across all agents, check the load with `uptime` first, and do not start while it is above about 12. Build one RID locally and run only the fast suites; three-OS builds, publishes and the CrossPlatform and GPU suites run in CI. CI minutes cost real money, so gather CI evidence with the smallest probe that answers the question (step 3).

## Steps

### 1. Check the approval before changing any code (`work-approval`, `implementation-tasks`)

For every issue the work addresses, run:

```
python3 eng/work/validate.py issue <n> --require-approval
```

Each must print `#<n>: passes`. For a Task the command also checks its parent Feature, which must be approved too: a Task is approved only inside an approved Feature. Implementation starts only when Work approval is Approved and a current approval of the exact public text exists; the field alone grants nothing.

If a check fails, do not start. Return to the denice-work-definition skill to fix the issue or request approval. Investigating and preparing are allowed meanwhile; changing product code is not.

Run the check again before each later step that depends on the issue's text, because an edit to a public field withdraws the approval until it is approved again.

### 2. Work on the Feature branch (`feature-pr`)

- Commit each Task to the Feature's branch (for example `feature/410`) as it is done. Task changes may be committed and pushed to the Feature branch throughout development.
- Keep the Tasks on the Feature branch while implementation continues. The preferred delivery is one pull request for the Feature and all its Tasks, opened only when the implementation is complete (step 7).
- Write commit messages in clean, professional prose. Never copy the developer's raw words into a commit.

### 3. Probe only for the evidence you need (`development-probes`, `feature-demonstration`)

Before each probe, decide the one question it answers and the evidence that answers it. Select only the jobs that produce that evidence, plus their required dependencies and cleanup jobs; nothing else. The probe request format and command are in `docs/release-checks.md` ("Run a CI probe without a PR"); preview the job selection with `eng/probe.sh <request> --plan-only` before dispatching.

Name the work in the request with `work: {issue: <n>}`, so the plan and outcome record which issue the evidence belongs to (spec 4.1 and 7.2). For the duplicate-tab question in spec 4.1, the request selects one Linux build, the restore-tab tests and the recording:

```yaml
version: 1
source: {ref: feature/410}
run-type: selected
work: {issue: 410}
systems: [linux-x64, gpu-linux]
tests:
  filters: [<filter file selecting FullyQualifiedName~RestoreTabsTests>]
diagnostics:
  scripts: [diagnostics/restore-tabs.yaml]
```

Every job it runs has a reason: the plan, the version and the Linux build the tests and recording need, the selected tests, the GPU runner's start and the recording, the stop job that deallocates the VM, and the outcome. Read the probe's results. The evidence needed is the tests' results with their `Checks` monikers and a recording whose identity names the issue and a build containing the branch's commits.

### 4. Link each test to the requirement it checks (`requirement-results`, `test-origin`)

- Mark each test with the requirement moniker it checks, by the moniker, never by the requirement's title:

  ```csharp
  [Fact, Checks("tabs-r3")]
  public void DuplicateAddresses_ReopenAsSeparateTabs() { … }
  ```

  ```rust
  /// Checks: tabs-r3
  #[test]
  fn duplicate_addresses_reopen_as_separate_tabs() { … }
  ```

- A requirement passes only through a test that carries its moniker and has an outcome from the test runner. A probe step's name, a test found in the source, or a passing build is not a result.
- When the Feature is complete, every requirement needs a linked check or the approved alternative evidence; otherwise the merge check fails.
- When renaming a test, record its previous name, so its history keeps pointing to the build and work item that introduced it. In C# add `[RenamedFrom("Namespace.Class.OldMethod")]`; in Rust add a `/// RenamedFrom: <old test path>` comment immediately above the test. The previous name must match exactly one former test (`test-origin`); a wrong or ambiguous reference is rejected. The marker may stay on later builds. A rename without its marker cannot be inferred and loses the test's history, so never rename a test without it.

### 5. Record the demonstration and get UAT sign-off (`feature-demonstration`)

- Run the Diagnostics script agreed in the issue's `demonstration:` against a build containing the new implementation, from this branch's pull request run or a probe on its head. A previous script may run again; a previous recording never substitutes for this run.
- Put the Features the script demonstrates at the top of the script: `features: [410]`. An existing script may be reused or extended.
- When the issue has an approved exception instead, produce the agreed alternative evidence in CI's run of this branch's head.
- Approving the recordings is UAT sign-off for the Feature. It needs one recording on every system the Feature's approved `systems:` names. A reviewer watches each on the Feature's page on Denice.ai and approves or rejects that exact recording for that system. Denice.ai stores the decision as a comment on the Feature issue, written by the reviewer's own GitHub account: `/denice demonstration approved sha256:<recording hash>` or `/denice demonstration rejected sha256:<recording hash>: <reason>`.
- Only accounts with Maintain or Admin access to denice-aios/denice decide. Accounts with Write access can watch the recording but cannot approve or reject it.
- `work-check` blocks the merge that finishes the Feature on working, whether that is the Feature's pull request or its last required Task's, until GitHub records approval of the current recording of that pull request's head on every supported system. The current recording is the newest attempt on that system: a later failed attempt, one with no video, or one whose identity file is missing replaces an earlier approved one. A missing, failed, pending or rejected recording on any one system fails, even when the others pass. A new head needs new recordings and their own approvals. CI reads the decision from GitHub, never from Denice.ai, and a promotion needs no new approval.
- Tell the developer that the recording is ready for review, with the Feature number, the recording's sha256 and its run. After the approval, run `work-check` again. Never post a demonstration decision comment: agents work under a person's GitHub account, so a comment they post would carry that person's access.
- With an approved exception, the exception stands in for the recordings once the pull request names the agreed evidence file, one line per Feature: `Evidence: #410 run <run> attempt <attempt> file <artifact>/<file> sha256:<hash>`. `work-check` checks that the run is CI's run of the head, that its live artifact holds the file, and that the file has that hash. Write `<artifact>` as `.github/ci-units.yml` names it. If that file marks the artifact `attempt: true`, `work-check` reads the copy that attempt uploaded, `<artifact>-<attempt>`; any other artifact is read by its exact name.

### 6. A separate Task pull request needs approval before it opens (`task-pr-exception`)

The normal path is one Feature pull request. A Task gets its own pull request only when it must ship independently:

1. Print the request with `python3 eng/work/validate.py task-request <n> --justification "<why it must ship on its own>"` and post its output unchanged as a comment on the Task. It records the Task, its parent Feature and the exact justification as JSON; the comment's GitHub id is the request id, and the hash covers that JSON.
2. Ask the developer to accept that justification. The developer replies `/denice approve task-pr <request comment id> sha256:<hash>`.
3. Open the pull request only after that approval is posted. CI rejects an approval for different wording, an edited or withdrawn approval, and an approval posted after the pull request opened.
4. An approval covers only that Task. A replacement Task needs its own request and approval.

Pull requests for completed Features, completed Bug fixes and promotions need no prior approval.

### 7. Hand over when the implementation is complete (`feature-pr`)

The Feature is ready for its pull request when every required Task is done on the Feature branch, local checks pass and the probe evidence (tests with `Checks` markers, the demonstration) shows the requirements met. Continue with the denice-delivery skill.

### 8. Correct work that is already merged or locked (`revert-work`, `lock-at-development`)

Where a correction goes depends on how far the work has come. Using the spec's example (Feature #410, Tasks #411 and #412):

| State of the work | Where the correction goes |
|---|---|
| The Task is still on the Feature branch | Revise it in place on the branch; keep the Task. |
| The Task merged into working and the Feature is still in progress | A new Task under the same Feature, with `corrects: [<task>]`. The merged Task stays closed and its record is kept. |
| The Feature has its `/denice development` comment | A new top-level Feature with `corrects: [<feature>]`, even when only one Task's code changes. The original requirements stay locked. |
| The Bug has its `/denice completed` comment | A new Bug with `corrects: [<bug>]`. A Task or Feature that corrects a completed Bug fails the validator. |

- A Feature reaches Development when all its required work has merged into working and the required checks pass; CI then posts the `/denice development` comment, and the Feature's completed requirements are locked (`lock-at-development`). A published Alpha release already counts as shipped.
- An edit to a locked requirement fails the validator; open a new Feature that corrects the old one instead.
- Only the back link is written: `corrects:` on the new issue. `python3 eng/work/validate.py issue <n>` notes the issues whose `corrects:` names #<n>, found by searching the blocks; the note passes or fails nothing.
- Define the correcting Task or Feature with the denice-work-definition skill, including its approval, before changing code.

## Before handing over

Every issue still passes `python3 eng/work/validate.py issue <n> --require-approval`, every requirement has a linked test or approved alternative evidence, and the demonstration evidence comes from a build containing the change.
