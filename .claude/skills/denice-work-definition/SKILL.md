---
name: denice-work-definition
description: Define a Denice work item as a GitHub issue and get its public wording approved. Use before opening or editing any issue in denice-aios/denice, and before a requirements review. Covers the issue type (Feature, Task, Bug), Feature classification, parent and blocked-by links, the denice-work block, permanent requirement monikers, the demonstration plan and the approval request against exact text.
---

# Define the work (denice-work-definition)

This skill prepares a GitHub issue for review and records that review. It ends when the issue's public text has a current approval and its Work approval field is Approved. Implementation is the denice-development skill; pull requests and releases are the denice-delivery skill.

The rules come from the specification, `docs/feature-release-tracking-spec.html` (sections "What goes in a GitHub issue?" and "What exactly did the developer approve?"). Each step names the approved requirement it follows by its permanent moniker; the requirement's text is at the end of the specification under "Approved requirements in full". The checks below are the same code CI runs (`eng/work/workitem.py`, `eng/work/validate.py`), so a passing local check means CI agrees.

## Inputs

- The request: what the developer asked for, in their words. Those words are input only; they never appear in the issue.
- The parent Feature, when the work is a Task.
- `eng/work/vocabulary.yaml`: the six AIOS guarantees, Bain's 30 consumer Elements of Value, the four classifications and the three systems.
- `eng/work/people.yaml`: the accounts whose approvals count.

## Reserved for a person

The agent never does these, even though it works under the same GitHub account the developer uses:

- Approving public wording, by posting `/denice approve public sha256:<hash>`. The one exception is a Task description inside its parent Feature's approved requirements (step 11).
- Accepting a demonstration exception (step 7).
- Resolving a challenge, by posting `/denice resolve <moniker>` (step 12).
- Approving a new benefit element in `eng/work/vocabulary.yaml`; that takes a Denice administrator's code-owner review (step 5).

CI can check which account posted a reply and the exact text it approved. It cannot check who typed it. The developer has accepted that limitation (`publication-approval`); the agent's part is never to post these replies.

## Records it leaves

- A GitHub issue with its native type, its parent and blocked-by links, and one `denice-work` block in its body.
- The Work approval field set to In review while the work is prepared.
- An approval-request comment holding the exact public JSON.

## Steps

### 1. Choose the type of work (`work-types`, `feature-scope`, `implementation-tasks`)

- **Feature**: what a person gets. Exactly one Feature issue defines a feature and its requirements (`feature-scope`). Every Feature is a top-level issue (`revert-work`).
- **Task**: implementation work inside one Feature. Create Tasks only when parts of a Feature need separate tracking; a Feature can be implemented directly (`implementation-tasks`).
- **Bug**: behavior that differs from what was intended. A Bug stands on its own, with no parent.

Before opening a new issue, search open and closed issues for one that already defines the work, so a feature is never defined twice (`feature-scope`).

Work that several Features need keeps its own identity: it is a Task under the one Feature that owns it, and every other Feature that needs it gets a native blocked-by link to it, never a second parent (`implementation-tasks`; spec 1.3, #420 and #440).

If the change corrects work that already merged into working, the denice-development skill decides whether it is a new Task or a new Feature (`revert-work`), and the block gets `corrects:`.

### 2. Classify a Feature and write the explanation its class needs (`work-types`, `value-by-type`, `guarantee-scope`, `explain-engineering`, `feature-benefits`)

A Feature has exactly one `classification:`:

| Classification | Must have | May have |
|---|---|---|
| AIOS Guarantee | at least one name under `guarantees:` from the vocabulary; `without:` and `with:` | `benefits:` |
| Platform | `without:` and `with:` | `benefits:` |
| Obvious feature | `capability:`, the capability it names | `benefits:` (encouraged) |
| User benefit | at least one `benefits:` entry | |

- An AIOS Guarantee Feature names each guarantee it provides or improves. Several Features may address the same guarantee; each has its own requirements and closes on its own (`guarantee-scope`).
- `without:` and `with:` say what happens without the work and with it, so a reader sees the difference. For AIOS work, connect that difference to the named guarantee (`explain-engineering`).
- Each benefit names one Bain Element of Value exactly as `vocabulary.yaml` spells it, and its `explanation:` says what the person gains from this Feature. Give every benefit that applies, not just one (`feature-benefits`, `value-by-type`).
- A Task points to its parent's purpose and carries no classification or benefits. A Bug gets `observed:` and `expected:`, may name the evidence that will show the fix in `fix-evidence:`, and carries no Bain classification (`value-by-type`).

### 3. Write the public title and summary (`public-copy`, `work-requirements`)

- Every work item gets a public title (the issue title) and a public `summary:`, including engineering and infrastructure work. The summary explains the user benefit where there is one (`public-copy`).
- Write clean, professional prose. Never copy the developer's raw words into the issue, its comments or its block.
- Private engineering notes, sensitive security details and confidential business information never go in a public field. They go in `notes:` inside the block, or in the issue body outside the block. Neither is covered by the approval hash, so editing them leaves an approval in place (`public-copy`; spec 1.2).
- Use the same wording the review and Denice.ai will show (`work-requirements`).

### 4. Write the requirements and their checks (`work-requirements`, `requirement-format`, `acceptance`, `requirement-review`)

Each Feature has at least one requirement under `requirements:`, each with `id`, `text` and `check`:

- **`id`**: a permanent moniker of lower-case letters, digits and hyphens ending in `-r<number>`, such as `tabs-r3`. It never changes when the title, wording, classification or location changes. It must be unused across open, closed and retired issues (`requirement-format`).
- **`text`**: what the work must accomplish (`work-requirements`).
- **`check`**: what a reviewer can observe and the simplest practical way to check it, matched to the work and its risk. Reuse existing evidence when it already shows the result. If a requirement cannot be checked as written, flag the specific gap for review before adding criteria (`acceptance`).
- Record where each requirement came from in `notes:` (for example, "Developer direction, review of #410"), apart from the decision, which is the approval comment (`requirement-review`; spec 2.1).
- A requirement is never deleted once it has been approved. Move it to `retired:`, keeping its moniker and text; a retired moniker is never reused (`requirement-format`).
- A Task's `requirements:` lists the parent's monikers it addresses, such as `[tabs-r1]`. A Task never adds a requirement of its own; that is a scope change for the developer.

Before editing the requirements of an existing Feature, look for a CI comment starting `/denice development` on it. If one exists, its requirements are locked: the change is a new Feature (denice-development skill, `revert-work`, `lock-at-development`).

### 5. Set the systems and keep to the vocabulary (`feature-platforms`, `validate-work`)

- `systems:` lists the operating systems the team intends to support, from macOS, Windows and Linux (`feature-platforms`).
- Use only names in `eng/work/vocabulary.yaml`. CI reads that file from the pull request's base branch, so a change that adds a name and uses it cannot approve itself. Adding a benefit element needs a Denice administrator's sign-off: the administrator owns `vocabulary.yaml` in `.github/CODEOWNERS`, so the pull request that adds the element asks for that code-owner review. Ask for the sign-off and do not merge the change until it is given (`validate-work`).

### 6. Fill the denice-work block (`validate-work`)

The block's schema is in spec 1.2. It is one fenced code block whose info string is `denice-work`, holding YAML with `schema: 1`. Leave out fields that do not apply to the type; the validator rejects fields a type must not have (spec 1.2, per-type rules).

The fields `featured:`, `headline:` and `introduction:` are public and covered by the approval. A featured Feature needs a headline and an introduction (spec 1.5). The developer decides which Features are featured by approving these fields with the Feature's other public wording; the website then rotates the approved stories itself (decision featured-story-rule, Dec 26, 2026). Cancelled work is never featured.

### 7. Agree the demonstration in the same review (`feature-demonstration`)

- A Diagnostics script is the default. Set `demonstration: {kind: script, script: <path>, viewers-see: <what the viewer should see>}`. An existing script may be reused or extended. Its recording is what a maintainer or administrator approves as the Feature's UAT sign-off before the Feature can finish.
- If a recording would add little or cannot meaningfully show the result, propose an exception: `kind: exception` with `limitation:` (why a recording would add little) and `evidence:` (the specific alternative evidence). Spec 2.3 shows an example.
- The developer decides on the exception during the requirements review. Their decision is the approval comment that covers these fields.

### 8. Create or update the issue and its links (`work-types`, `implementation-tasks`, `work-approval`)

- Set the native issue type, for example `gh api -X PATCH repos/denice-aios/denice/issues/<n> -f type=Feature`. Read the type back afterwards; if GitHub dropped it, report the missing permission instead of going on (spec 1.1).
- Link a Task to its parent Feature as a native sub-issue: `gh api -X POST repos/denice-aios/denice/issues/<parent>/sub_issues -F sub_issue_id=<id of the Task>`, where the id is the Task's REST `id`, not its number. A Task has exactly one parent, of type Feature (`implementation-tasks`).
- Link a shared dependency with a native blocked-by link (REST `/issues/<n>/dependencies/blocked_by`).
- Set the Work approval field to In review while the work and its public wording are prepared. While it is unset or In review the agent may investigate and prepare the issue, but implementation cannot begin (`work-approval`).

### 9. Check the issue (`validate-work`)

Run:

```
python3 eng/work/validate.py issue <n>
```

Fix every `PROBLEM` line and run it again until it prints `#<n>: passes`. Each message names the issue, the field and the fix. Exit 2 means GitHub or git could not be read; that never counts as passing.

### 10. Ask the developer to approve the exact public text (`publication-approval`, `public-copy`, `acceptance`)

1. Run `python3 eng/work/validate.py request <n>` and post its output, unchanged, as a comment on the issue. It is the exact public JSON the approval covers: the issue number, type, title and every public field, with sorted keys and no formatting whitespace.
2. Ask the developer for the approval. The request shows the public wording, the requirements and their checks, the benefits, the engineering justification and the demonstration plan, written so it stands alone. It asks the developer to reply on the issue with `/denice approve public sha256:<hash>`, where the hash is the one `validate.py issue <n>` prints as the current text.
3. Never edit or delete an approval-request comment. When the public text changes, post a new request from a fresh `validate.py request` run. An approval for one text never covers another.

Who approves what (spec 2.2):

| Field | Approver |
|---|---|
| Feature and Bug wording, requirements, benefits, engineering justifications, fix evidence, demonstration plan, editorial fields and cancellation reasons | A human developer listed in `eng/work/people.yaml` |
| Task description within the approved Feature scope | The agent may approve it (step 11). Any scope change goes to the developer. |
| Build, test and release results | No approval; they come from CI records |

### 11. Approve an in-scope Task description yourself, and nothing else (`publication-approval`)

The agent may approve a Task's description only when all of these hold:

- the parent Feature's public text has a current approval and its Work approval is Approved;
- every moniker in the Task's `requirements:` is one of the parent's approved requirements, and the Task's summary describes work inside them;
- `python3 eng/work/validate.py issue <n>` passes for the Task.

Then post the request (step 10, item 1) and approve it with `/denice approve public sha256:<hash>`. If the Task needs anything outside the parent's approved requirements, it is a scope change: ask the developer to change the Feature first.

### 12. Handle a challenge (`acceptance`)

A developer who thinks a check would not establish its result replies `/denice challenge <moniker>: <reason>`. The validator then reports the challenge as blocking. Revise the check, post a new request (step 10) and ask the developer to approve it; the developer may instead answer `/denice resolve <moniker>`. The agent never posts a resolve.

### 13. Set Work approval to Approved once the approvals are recorded (`work-approval`)

When `validate.py issue <n>` reports that the current public text is approved (and, for a Task, its parent Feature is approved), set Work approval to Approved. Changing the field alone grants nothing: confirm with

```
python3 eng/work/validate.py issue <n> --require-approval
```

which must print `#<n>: passes`. The field records approval to proceed only; progress, completion, cancellation and release history come from their own records.

### 14. Edit approved work (`publication-approval`, `requirement-format`)

- An edit to any public field needs renewed approval: steps 9 and 10 again. Until it is approved, delivery of the edited text is blocked and the website keeps showing the last approved copy.
- An edit to `notes:` or to the body outside the block leaves the approval in place.
- Renaming an issue changes only its title; links use the issue number. The new title is public text and needs approval.

## Before handing over

The issue is ready for the denice-development skill when `python3 eng/work/validate.py issue <n> --require-approval` passes for it and, for a Task, for its parent Feature.
