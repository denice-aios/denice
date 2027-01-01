#!/usr/bin/env python3
"""Tests for eng/work/workitem.py: one fixture per rule in the specification's tables 1.2 and 1.4 and section 2.
Run: python3 -IB eng/work/test_workitem.py (needs the pinned yq, eng/devsetup.sh install probe)."""
import importlib
import json
from pathlib import Path
import sys
import unittest

HERE = Path(__file__).resolve().parent
# Python started with -I does not search the script's folder.
sys.path.insert(0, str(HERE))
workitem = importlib.import_module("workitem")
pullrequest = importlib.import_module("pullrequest")
Comment, Issue, Relative, WorkError = workitem.Comment, workitem.Issue, workitem.Relative, workitem.WorkError

VOCABULARY = workitem.Vocabulary.read((HERE / "vocabulary.yaml").read_text(encoding="utf-8"))
PEOPLE = workitem.read_people((HERE / "people.yaml").read_text(encoding="utf-8"))
DEVELOPER = sorted(PEOPLE)[0]

TABS = """schema: 1
classification: User benefit
summary: Denice reopens every browser tab after a crash, in its original order.
benefits:
  - element: Saves time
    explanation: Reopens the pages you were using without searching for them.
  - element: Organizes
    explanation: Puts every tab back in its original position.
systems: [macOS, Windows, Linux]
requirements:
  - id: tabs-r1
    text: Reopen every tab that was open when the browser stopped.
    check: Crash the browser with three tabs open; all three reopen.
  - id: tabs-r3
    text: Preserve separate tabs containing the same address.
    check: Open the same address twice, crash; two tabs reopen.
demonstration:
  kind: script
  script: diagnostics/restore-tabs.yaml
  viewers-see: Three tabs, two with the same address, reopen in order after the crash.
release-needed: true
notes: private engineering note
"""
AIOS = """schema: 1
classification: AIOS Guarantee
summary: Denice writes each agent decision before the action runs.
guarantees: [Record decisions]
without: A decision an agent took cannot be reviewed afterwards.
with: Every decision is written before it runs, so a reviewer can replay it.
requirements:
  - id: decisions-r1
    text: Write each decision before the action it authorizes runs.
    check: Stop an action before it runs; its decision is already written.
"""
PLATFORM = """schema: 1
classification: Platform
summary: The Rust checks run on all six targets.
without: A Windows ARM64 regression ships unnoticed because only three targets are tested.
with: Each of the six targets passes its own tests and coverage floor.
requirements:
  - id: rust6-r1
    text: Each target reaches 75% line coverage on its own.
    check: Read each target's row in the release record's Rust coverage table.
"""
OBVIOUS = """schema: 1
classification: Obvious feature
summary: Find a setting by typing part of its name.
capability: Find a setting by typing part of its name.
requirements:
  - id: search-r1
    text: Typing part of a setting's name lists the matching settings.
    check: Type "sear" in the settings search; the search setting is listed.
"""
TASK = """schema: 1
summary: Save the order of the open tabs so they can be restored.
requirements: [tabs-r1]
"""
BUG = """schema: 1
summary: The Windows ARM64 installer starts again.
observed: On Windows 11 ARM64, denice-setup exits with code 216.
expected: The installer starts and installs Denice.
fix-evidence: Run the installer on win-arm64 in the release-proof job; it exits 0.
"""


def body(block):
    return f"Engineering notes outside the block.\n\n```denice-work\n{block}```\n"


def issue(number, kind, block, title="A title", **extra):
    return Issue(number, title, body(block), kind, **extra)


def edit(block, old, new):
    assert old in block, old
    return block.replace(old, new)


def problems(item, block_text=None, parent_block=None):
    return workitem.check_block(item, workitem.read_block(item), VOCABULARY, parent_block)


class Examples(unittest.TestCase):
    """Each valid example from section 1.3 passes."""

    def test_each_classification_and_type_passes(self):
        feature = Relative(410, "Feature")
        cases = [issue(410, "Feature", TABS, children=[Relative(411, "Task")]), issue(431, "Feature", AIOS),
                 issue(432, "Feature", PLATFORM), issue(433, "Feature", OBVIOUS),
                 issue(450, "Bug", BUG)]
        for item in cases:
            with self.subTest(number=item.number):
                self.assertEqual(problems(item), [])
        task = issue(411, "Task", TASK, parent=feature)
        self.assertEqual(problems(task, parent_block=workitem.read_block(cases[0])), [])

    def test_shared_dependency_is_not_a_parent(self):
        dependent = issue(440, "Feature", OBVIOUS.replace("search-r1", "forms-r1"), blocked_by=[420])
        self.assertEqual(problems(dependent), [])


class TypeRules(unittest.TestCase):
    """One fixture per row of the per-type rules table (section 1.2)."""

    def expect(self, item, message, parent_block=None):
        found = problems(item, parent_block=parent_block)
        self.assertIn(message, found)

    def test_aios_guarantee(self):
        self.expect(issue(431, "Feature", edit(AIOS, "guarantees: [Record decisions]", "guarantees: []")),
                    "#431: an AIOS Guarantee Feature names at least one guarantee under \"guarantees:\".")
        self.expect(issue(431, "Feature", edit(AIOS, "[Record decisions]", "[Keep secrets]")),
                    "#431: \"Keep secrets\" is not an AIOS guarantee. Use " + ", ".join(VOCABULARY.guarantees) + ".")
        self.expect(issue(431, "Feature", edit(AIOS, "without: A decision an agent took cannot be reviewed afterwards.\n", "")),
                    "#431: an AIOS Guarantee Feature explains what happens without the work in \"without:\".")

    def test_platform(self):
        self.expect(issue(432, "Feature", edit(PLATFORM, "with: Each", "withx: Each")),
                    "#432: an Platform Feature explains what happens with the work in \"with:\".")
        self.expect(issue(432, "Feature", PLATFORM + "guarantees: [No bypass]\n"),
                    "#432: only an AIOS Guarantee Feature names guarantees. Remove \"guarantees:\".")

    def test_obvious_feature(self):
        self.expect(issue(433, "Feature", edit(OBVIOUS, "capability: Find a setting by typing part of its name.\n", "")),
                    "#433: an Obvious feature names the capability in \"capability:\".")

    def test_user_benefit(self):
        without = TABS[:TABS.index("benefits:")] + TABS[TABS.index("systems:"):]
        self.expect(issue(410, "Feature", without), "#410: a User benefit Feature names at least one benefit under \"benefits:\".")
        self.expect(issue(410, "Feature", edit(TABS, "Saves time", "Feels nice")),
                    "#410: benefit 1: \"Feels nice\" is not one of Bain's consumer Elements of Value in "
                    "eng/work/vocabulary.yaml. Adding an element needs a repository administrator's approval.")
        self.expect(issue(410, "Feature", edit(TABS, "    explanation: Puts every tab back in its original position.\n", "")),
                    "#410: benefit 2 needs an \"explanation\" of how the Feature delivers it.")

    def test_feature_has_no_parent_and_only_task_children(self):
        self.expect(issue(410, "Feature", TABS, parent=Relative(400, "Feature")),
                    "#410: a Feature is a top-level issue. Remove it from #400's sub-issues.")
        self.expect(issue(410, "Feature", TABS, children=[Relative(450, "Bug")]),
                    "#410: only Tasks can be sub-issues of a Feature; #450 is a Bug.")
        self.expect(issue(410, "Feature", edit(TABS, "classification: User benefit\n", "")),
                    "#410: the Feature needs \"classification:\", one of " + ", ".join(VOCABULARY.classifications) + ".")
        self.expect(issue(410, "Feature", TABS[:TABS.index("requirements:")] + "requirements: []\n"),
                    "#410: the Feature needs at least one requirement under \"requirements:\".")

    def test_task(self):
        parent_block = workitem.read_block(issue(410, "Feature", TABS))
        self.expect(issue(412, "Task", TASK), "#412 (Task) has no parent Feature. Add it as a sub-issue of its Feature: gh api -X POST "
                    "repos/denice-aios/denice/issues/<Feature number>/sub_issues -f sub_issue_id=<id of #412>")
        self.expect(issue(412, "Task", TASK, parent=Relative(450, "Bug")),
                    "#412 (Task) has parent #450, which is a Bug. A Task's parent is a Feature.")
        self.expect(issue(412, "Task", TASK + "classification: Platform\n", parent=Relative(410, "Feature")),
                    "#412: a Task cannot have \"classification\". Remove it.")
        self.expect(issue(412, "Task", TASK, parent=Relative(410, "Feature"), children=[Relative(413, "Task")]),
                    "#412: a Task has no sub-issues; remove #413.")
        self.expect(issue(412, "Task", edit(TASK, "[tabs-r1]", "[tabs-r9]"), parent=Relative(410, "Feature")),
                    "#412: tabs-r9 is not a requirement of #410. A Task works within its parent's approved "
                    "requirements; refer the scope change to the developer.", parent_block)

    def test_bug(self):
        self.expect(issue(450, "Bug", edit(BUG, "observed: On Windows 11 ARM64, denice-setup exits with code 216.\n", "")),
                    "#450: the Bug needs \"observed:\" describing the observed behavior.")
        self.expect(issue(450, "Bug", BUG + "benefits:\n  - element: Saves time\n    explanation: x\n"),
                    "#450: a Bug cannot have \"benefits\". Remove it.")
        self.expect(issue(450, "Bug", BUG, parent=Relative(410, "Feature")),
                    "#450: a Bug stands on its own. Remove it from #410's sub-issues.")

    def test_every_type(self):
        self.expect(issue(460, None, BUG), "#460: the issue has no work type. Set its GitHub issue type to Feature, Task or Bug.")
        self.expect(issue(450, "Bug", edit(BUG, "summary: The Windows ARM64 installer starts again.\n", "")),
                    "#450 has no public summary. Add \"summary:\" to its denice-work block and approve it.")
        self.expect(issue(450, "Bug", BUG + "colour: red\n"), "#450: \"colour\" is not a denice-work field. Remove it or correct its name.")
        self.expect(issue(450, "Bug", edit(BUG, "schema: 1", "schema: 2")), "#450: the denice-work block needs \"schema: 1\".")
        self.expect(issue(410, "Feature", edit(TABS, "[macOS, Windows, Linux]", "[macOS, BeOS]")),
                    "#410: \"BeOS\" is not a system. Use macOS, Windows, Linux.")

    def test_corrects_is_a_list_of_issue_numbers(self):
        for value in ("411", "\"411\"", "{411: x}"):
            with self.subTest(corrects=value):
                self.assertEqual(problems(issue(450, "Bug", BUG + f"corrects: {value}\n")),
                                 ["#450: \"corrects:\" must be a list of issue numbers, for example \"corrects: [411]\"."])
        self.assertEqual(problems(issue(450, "Bug", BUG + "corrects: [x]\n")),
                         ["#450: corrects lists issue numbers, such as \"corrects: [411]\"; \"x\" is not one."])
        self.assertEqual(problems(issue(450, "Bug", BUG + "corrects: [411]\n")), [])

    def test_systems_is_a_list_of_systems(self):
        for value in ("5", "macOS", "{macOS: x}"):
            with self.subTest(systems=value):
                self.assertEqual(problems(issue(410, "Feature", edit(TABS, "systems: [macOS, Windows, Linux]",
                                                                     f"systems: {value}"))),
                                 ["#410: \"systems:\" must be a list of systems, for example \"systems: [macOS, Windows, "
                                  "Linux]\"."])

    def test_guarantees_is_a_list_of_aios_guarantees(self):
        for value in ("5", "Record decisions", "{Record decisions: x}"):
            with self.subTest(guarantees=value):
                self.assertEqual(problems(issue(431, "Feature", edit(AIOS, "guarantees: [Record decisions]",
                                                                     f"guarantees: {value}"))),
                                 ["#431: \"guarantees:\" must be a list of AIOS guarantees, for example \"guarantees: "
                                  "[Measure operations]\"."])

    def test_retired_is_a_list_of_retired_requirements(self):
        self.assertEqual(problems(issue(410, "Feature", TABS + "retired: 5\n")),
                         ["#410: \"retired:\" must be a list of retired requirements, each with \"id\" and \"text\"."])

    def test_a_parent_whose_requirements_are_not_a_list_owns_no_name(self):
        """A Task is checked against its parent's requirement names; a parent whose "requirements:" is not a list (its
        own check reports it) or whose ids are not text owns none, and nothing crashes."""
        for parent in ({"requirements": 5}, {"requirements": [{"id": ["tabs-r1"]}]}):
            with self.subTest(parent=parent):
                self.assertEqual(problems(issue(412, "Task", TASK, parent=Relative(410, "Feature")), parent_block=parent),
                                 ["#412: tabs-r1 is not a requirement of #410. A Task works within its parent's approved "
                                  "requirements; refer the scope change to the developer."])

    def test_owned_requirements_counts_only_text_names(self):
        task = issue(412, "Task", TASK, parent=Relative(410, "Feature"))
        feature = issue(410, "Feature", TABS)
        self.assertEqual(workitem.owned_requirements(task, {"requirements": ["tabs-r1", {"id": "tabs-r3"}]}), {"tabs-r1"})
        self.assertEqual(workitem.owned_requirements(task, {"requirements": 5}), set())
        self.assertEqual(workitem.owned_requirements(feature, {"requirements": 5}), set())
        self.assertEqual(workitem.owned_requirements(feature, {"requirements": [{"id": ["x"]}, {"id": "tabs-r1"}]}),
                         {"tabs-r1"})

    def test_cancellation(self):
        self.expect(issue(410, "Feature", TABS, state="CLOSED", state_reason="NOT_PLANNED"),
                    "#410: the issue was closed as not planned without a reason. Add \"cancellation:\" with the approved reason.")
        # The reason is drafted and approved before the issue closes, so an open issue may carry it.
        self.assertEqual(problems(issue(410, "Feature", TABS + "cancellation: Superseded by #490.\n")), [])
        cancelled = TABS + "cancellation: Superseded by #490.\nfeatured: true\nheadline: h\nintroduction: i\n"
        self.expect(issue(410, "Feature", cancelled, state="CLOSED", state_reason="NOT_PLANNED"),
                    "#410: cancelled work cannot be featured. Set \"featured: false\".")

    def test_featured_needs_its_wording(self):
        self.expect(issue(410, "Feature", TABS + "featured: true\nheadline: Your tabs come back\n"),
                    "#410: a featured Feature needs \"introduction:\".")


class Blocks(unittest.TestCase):
    def test_missing_block(self):
        with self.assertRaisesRegex(WorkError, r"^#410: the issue has no denice-work block"):
            workitem.read_block(Issue(410, "t", "no block here", "Feature"))

    def test_two_blocks(self):
        with self.assertRaisesRegex(WorkError, "has 2 denice-work blocks"):
            workitem.read_block(Issue(410, "t", body(TASK) + body(TASK), "Feature"))

    def test_invalid_yaml_names_the_issue_and_line(self):
        with self.assertRaisesRegex(WorkError, r"^#410 denice-work block: expected one valid YAML document \(line [0-9]+: "):
            workitem.read_block(Issue(410, "t", body("schema: 1\nsummary: [unclosed\n"), "Feature"))


class Names(unittest.TestCase):
    """The validator messages in table 1.4."""

    def names(self, **blocks):
        return workitem.check_names({int(k[1:]): workitem.read_block(issue(int(k[1:]), "Feature", v)) for k, v in blocks.items()})

    def test_missing_identifier(self):
        self.assertIn("#410: requirement 2 has no id. Add \"id: <slug>-r<n>\" to it.",
                      self.names(n410=edit(TABS, "  - id: tabs-r3\n    text", "  - text")))

    def test_invalid_identifier(self):
        self.assertIn("#410: \"Tabs_R3\" is not a valid moniker. Use lower-case letters, digits and hyphens ending in "
                      "-r<number>, e.g. tabs-r3.", self.names(n410=edit(TABS, "id: tabs-r3", "id: Tabs_R3")))

    def test_duplicated_identifier(self):
        self.assertIn("#440: tabs-r3 is already used by #410. Choose an unused moniker.",
                      self.names(n410=TABS, n440=edit(OBVIOUS, "search-r1", "tabs-r3")))

    def test_retired_identifier_reused(self):
        retired = TABS + "retired:\n  - id: tabs-r2\n    text: Restore the window size.\n"
        self.assertIn("#440: tabs-r2 was retired in #410 and can never be reused. Choose a new moniker.",
                      self.names(n410=retired, n440=edit(OBVIOUS, "search-r1", "tabs-r2")))

    def test_valid_names_pass(self):
        self.assertEqual(self.names(n410=TABS, n431=AIOS, n432=PLATFORM, n433=OBVIOUS), [])


class NamesAcrossApprovals(unittest.TestCase):
    """A name an issue's approved text held stays that issue's though its current block dropped it: another issue
    listing it is refused, and that issue's own approval does not move it there."""

    WITHOUT_R3 = TABS[:TABS.index("  - id: tabs-r3")] + TABS[TABS.index("demonstration:"):]
    TAKES_R3 = edit(OBVIOUS, "search-r1", "tabs-r3")

    @staticmethod
    def approved(number, block):
        item = issue(number, "Feature", block)
        item.comments = [request_comment(item), approve(current_hash(item))]
        return item

    def names(self, *items):
        """check_names over the items' current blocks and their approved texts."""
        return workitem.check_names({item.number: workitem.read_block(item) for item in items},
                                    {item.number: workitem.approved_history(item, PEOPLE) for item in items})

    def test_a_name_dropped_after_approval_stays_its_issue_s(self):
        tabs = self.approved(410, TABS)
        tabs.body = body(self.WITHOUT_R3)
        other = issue(440, "Feature", self.TAKES_R3)
        self.assertEqual(workitem.check_names({410: workitem.read_block(tabs), 440: workitem.read_block(other)}), [],
                         "the current blocks alone free the name")
        self.assertIn("#440: tabs-r3 is already used by #410. Choose an unused moniker.", self.names(tabs, other))

    def test_another_issue_s_approval_does_not_move_a_name(self):
        tabs = self.approved(410, TABS)
        tabs.body = body(self.WITHOUT_R3)
        self.assertIn("#440: tabs-r3 is already used by #410. Choose an unused moniker.",
                      self.names(tabs, self.approved(440, self.TAKES_R3)))

    def test_a_name_retired_in_an_approval_and_since_deleted_stays_retired(self):
        tabs = self.approved(410, self.WITHOUT_R3 + "retired:\n  - id: tabs-r3\n    text: Keep duplicates.\n")
        tabs.body = body(self.WITHOUT_R3)
        self.assertIn("#440: tabs-r3 was retired in #410 and can never be reused. Choose a new moniker.",
                      self.names(tabs, issue(440, "Feature", self.TAKES_R3)))
        owner = workitem.name_owners({410: workitem.read_block(tabs)}, {410: workitem.approved_history(tabs, PEOPLE)})[0]
        self.assertEqual(owner["tabs-r3"], (410, "retired"))
        self.assertEqual(workitem.owner_from_record(workitem.owner_record(owner)), owner)


class TestMonikers(unittest.TestCase):
    """A test checks a requirement some issue lists, never an unknown or retired one; the owner is check_names' (the
    lowest issue number keeps a name), from each issue's current block."""

    WHERE = "Rust test session::tests::restores (test binary denice-core, rust/crates/denice-core/src/session.rs line 40)"

    def problems(self, cited, **blocks):
        blocks = {int(k[1:]): workitem.read_block(issue(int(k[1:]), "Feature", v)) for k, v in blocks.items()}
        return workitem.test_moniker_problems(workitem.name_owners(blocks)[0], [(self.WHERE, name) for name in cited])

    def test_a_listed_requirement_passes(self):
        self.assertEqual(self.problems(["tabs-r1", "tabs-r3", "search-r1"], n410=TABS, n433=OBVIOUS), [])

    def test_an_unknown_moniker_is_refused_with_where_the_test_is(self):
        self.assertEqual(self.problems(["tabs-r9"], n410=TABS), [
            f"{self.WHERE} checks tabs-r9, which no issue lists as a requirement. Check an existing requirement's "
            "moniker, or add the requirement to its issue first."])

    def test_a_moniker_retired_in_another_issue_is_refused(self):
        retired = TABS + "retired:\n  - id: tabs-r2\n    text: Restore the window size.\n"
        self.assertEqual(self.problems(["tabs-r2", "search-r1"], n410=retired, n433=OBVIOUS), [
            f"{self.WHERE} checks tabs-r2, which was retired in #410 and can never be reused. Check the requirement "
            "that replaced it."])

    def test_the_lowest_issue_keeps_a_name_another_issue_retires(self):
        # #440 retiring #410's active tabs-r3 is #440's own name problem; #410 keeps the name, so the test passes.
        retires = OBVIOUS + "retired:\n  - id: tabs-r3\n    text: Preserve separate tabs containing the same address.\n"
        self.assertEqual(self.problems(["tabs-r3"], n410=TABS, n440=retires), [])

    def test_a_requirement_only_in_the_current_draft_counts_as_listed(self):
        # The current text counts, as check_names and the Work: line check (owned_requirements) read it; approval is
        # the issue's own check.
        draft = edit(TABS, "demonstration:", "  - id: tabs-r4\n    text: Keep pinned tabs pinned.\ndemonstration:")
        self.assertEqual(self.problems(["tabs-r4"], n410=draft), [])


def request_comment(item, cid=1, created="2026-12-20T10:00:00Z"):
    return Comment(cid, DEVELOPER, workitem.approval_request(item, workitem.read_block(item)), created)


def approve(digest, cid=2, created="2026-12-20T11:00:00Z", author=DEVELOPER, edited=False):
    return Comment(cid, author, f"/denice approve public sha256:{digest}", created, edited)


def current_hash(item):
    return workitem.fingerprint(workitem.public_text(item, workitem.read_block(item)))


class Approvals(unittest.TestCase):
    """Section 2: approval of exact public text."""

    def state(self, item):
        return workitem.check_approval(item, workitem.read_block(item), PEOPLE)

    def approved_tabs(self, block=TABS, **extra):
        item = issue(410, "Feature", block, **extra)
        item.comments = [request_comment(item), approve(current_hash(item))]
        return item

    def test_public_text_is_canonical_json(self):
        item = issue(410, "Feature", TABS, title="Restore all browser tabs — crash safe")
        text = workitem.public_text(item, workitem.read_block(item))
        data = json.loads(text)
        self.assertEqual(text, json.dumps(data, sort_keys=True, separators=(",", ":"), ensure_ascii=False))
        self.assertIn("—", text)
        self.assertEqual((data["issue"], data["type"], data["title"]), (410, "Feature", "Restore all browser tabs — crash safe"))
        self.assertNotIn("notes", data)
        self.assertNotIn("release-needed", data)

    def test_current_text_approved(self):
        state = self.state(self.approved_tabs())
        self.assertTrue(state.current)
        self.assertEqual(state.problems, [])

    def test_private_edit_keeps_the_approval(self):
        item = self.approved_tabs()
        item.body = body(edit(TABS, "private engineering note", "a different private note")) + "\nMore notes."
        self.assertTrue(self.state(item).current)

    def test_public_edit_needs_a_new_approval_and_keeps_the_old_text(self):
        item = self.approved_tabs()
        item.body = body(edit(TABS, "in its original order", "in any order"))
        state = self.state(item)
        self.assertFalse(state.current)
        self.assertIn("in its original order", state.approved)
        item.work_approval = workitem.WORK_APPROVED
        self.assertTrue(any("changed after it was approved" in p for p in workitem.check_ready(item, state)))

    def test_title_edit_needs_a_new_approval(self):
        item = self.approved_tabs()
        item.title = "Restore some browser tabs"
        self.assertFalse(self.state(item).current)

    def test_unlisted_edited_and_unrequested_approvals_do_not_count(self):
        item = issue(410, "Feature", TABS)
        digest = current_hash(item)
        for comments, note in (
            ([request_comment(item), approve(digest, author="someone-else")], "not listed"),
            ([request_comment(item), approve(digest, edited=True)], "edited after it was posted"),
            ([approve(digest)], "no approval request"),
        ):
            with self.subTest(note=note):
                item.comments = comments
                state = self.state(item)
                self.assertIsNone(state.approved)
                self.assertTrue(any(note in n for n in state.notes))

    def test_deleted_approval_removes_the_approval(self):
        item = self.approved_tabs()
        item.comments = item.comments[:1]
        self.assertIsNone(self.state(item).approved)

    def test_requirement_deleted_instead_of_retired(self):
        item = self.approved_tabs()
        item.body = body(TABS[:TABS.index("  - id: tabs-r3")] + TABS[TABS.index("demonstration:"):])
        self.assertIn("#410: tabs-r3 was in the approved text and is now missing. Move it to \"retired:\" instead of "
                      "deleting it.", self.state(item).problems)
        retired = TABS[:TABS.index("  - id: tabs-r3")] + TABS[TABS.index("demonstration:"):] + (
            "retired:\n  - id: tabs-r3\n    text: Preserve separate tabs containing the same address.\n")
        item.body = body(retired)
        self.assertEqual(self.state(item).problems, [])

    def test_a_draft_renaming_an_approved_id_is_refused(self):
        """Monikers are permanent: a draft that gives an approved requirement, active or retired, another id with the
        same text is refused, naming the approved id it drops."""
        without = TABS[:TABS.index("  - id: tabs-r3")] + TABS[TABS.index("demonstration:"):]
        retired = without + "retired:\n  - id: tabs-r3\n    text: Preserve separate tabs containing the same address.\n"
        for name, approved in (("active", TABS), ("retired", retired)):
            with self.subTest(name):
                item = self.approved_tabs(approved)
                self.assertEqual(self.state(item).problems, [])
                item.body = body(edit(approved, "id: tabs-r3", "id: tabs-r9"))
                state = self.state(item)
                self.assertFalse(state.current)
                self.assertIn("#410: tabs-r3 was in the approved text and is now missing. Move it to \"retired:\" "
                              "instead of deleting it.", state.problems)

    def approved_in_turn(self, *blocks):
        """Feature #410 whose text was approved as each block in turn (a request and an approval each, an hour apart);
        its current block is the last."""
        item = issue(410, "Feature", blocks[0])
        item.comments = []
        for index, block in enumerate(blocks):
            item.body = body(block)
            hour = 10 + 2 * index
            item.comments += [request_comment(item, 2 * index + 1, f"2026-12-20T{hour}:00:00Z"),
                              approve(current_hash(item), 2 * index + 2, f"2026-12-20T{hour + 1}:00:00Z")]
        return item

    WITHOUT_R3 = TABS[:TABS.index("  - id: tabs-r3")] + TABS[TABS.index("demonstration:"):]
    RETIRED_R3 = WITHOUT_R3 + "retired:\n  - id: tabs-r3\n    text: Preserve separate tabs containing the same address.\n"

    def test_a_name_an_approval_dropped_is_refused_until_it_is_restored_and_approved(self):
        """Only the newest approval used to be compared with the current block. tabs-r3, approved, then dropped by a
        later approval, is refused while it is missing; listed again but not yet approved it is still missing from the
        newest approval; restored and approved, it passes: it never left #410, so restoring it is not reuse."""
        dropped = self.approved_in_turn(TABS, self.WITHOUT_R3)
        self.assertEqual(self.state(dropped).problems, ["#410: tabs-r3 was in the approved text and is now missing. Move "
                                                        "it to \"retired:\" instead of deleting it."])
        first, second = (current_hash(issue(410, "Feature", b)) for b in (TABS, self.WITHOUT_R3))
        dropped.body = body(TABS)
        self.assertEqual(self.state(dropped).problems, [
            f"#410: tabs-r3 was in the approved text sha256:{first[:12]}… and is missing from the newest approved text "
            f"sha256:{second[:12]}…. Get the text that lists it again approved, or retire it."])
        self.assertEqual(self.state(self.approved_in_turn(TABS, self.WITHOUT_R3, TABS)).problems, [])

    def test_a_name_retired_in_a_later_approval_of_the_same_issue_passes(self):
        self.assertEqual(self.state(self.approved_in_turn(TABS, self.RETIRED_R3)).problems, [])

    def test_a_name_retired_in_an_earlier_approval_never_returns_in_a_later_one(self):
        item = self.approved_in_turn(self.RETIRED_R3, TABS, self.RETIRED_R3)
        self.assertEqual(self.state(item).problems,
                         ["#410: tabs-r3 was retired in #410 and can never be reused. Choose a new moniker."])

    def test_a_retired_requirement_cannot_return(self):
        """Retired monikers are never reused, in the issue that retired them too: moving an approved retired:
        entry back into requirements: is refused, with the old text or new."""
        without = TABS[:TABS.index("  - id: tabs-r3")] + TABS[TABS.index("demonstration:"):]
        retired = without + "retired:\n  - id: tabs-r3\n    text: Preserve separate tabs containing the same address.\n"
        item = self.approved_tabs(retired)
        self.assertEqual(self.state(item).problems, [])
        for text in ("Preserve separate tabs containing the same address.", "Keep every tab, even duplicates."):
            with self.subTest(text):
                item.body = body(TABS.replace("Preserve separate tabs containing the same address.", text))
                self.assertIn("#410: tabs-r3 was retired in #410 and can never be reused. Choose a new moniker.",
                              self.state(item).problems)

    def test_challenge_blocks_until_resolved_or_reapproved(self):
        item = self.approved_tabs()
        # The repository is public: a challenge from anyone outside people.yaml does not hold the work.
        item.comments.append(Comment(2, "passer-by", "/denice challenge tabs-r3: no", "2026-12-21T08:00:00Z"))
        self.assertEqual(self.state(item).problems, [])
        item.comments.append(Comment(3, DEVELOPER, "/denice challenge tabs-r3: two tabs could be one tab reopened twice", "2026-12-21T09:00:00Z"))
        self.assertTrue(any("tabs-r3 is challenged" in p for p in self.state(item).problems))
        resolved = item.comments + [Comment(4, DEVELOPER, "/denice resolve tabs-r3", "2026-12-21T10:00:00Z")]
        item.comments = resolved
        self.assertEqual(self.state(item).problems, [])

    def test_ready_needs_the_field_and_the_approval(self):
        item = self.approved_tabs()
        state = self.state(item)
        self.assertIn("#410: Work approval is unset. Implementation and delivery need it set to Approved after the "
                      "approvals are recorded.", workitem.check_ready(item, state))
        item.work_approval = "In review"
        self.assertTrue(any("Work approval is In review" in p for p in workitem.check_ready(item, state)))
        item.work_approval = workitem.WORK_APPROVED
        self.assertEqual(workitem.check_ready(item, state), [])
        unapproved = issue(431, "Feature", AIOS, work_approval=workitem.WORK_APPROVED)
        self.assertTrue(any("has no approval" in p for p in workitem.check_ready(unapproved, self.state(unapproved))))

    def test_approved_task_under_unapproved_parent(self):
        parent = issue(410, "Feature", TABS)
        task = issue(411, "Task", TASK, parent=Relative(410, "Feature"), work_approval=workitem.WORK_APPROVED)
        task.comments = [request_comment(task), approve(current_hash(task))]
        found = workitem.check_ready(task, self.state(task), parent, self.state(parent))
        self.assertIn("#411: its parent Feature #410 is not approved. A Task is approved only inside an approved Feature.", found)


# Reference cases shared with Denice.ai's reader (#315), which runs the same table: plain data, made-up issues, reviewers
# and wording. Each gives the comments before the decision ([id, author, posted at, text]), the decision comment's exact
# text, the text decided (the newest approval request's), the revision and reference the comments before it give, and
# the verdict: accepted, or refused for the reasons SHARED_REASONS names.
SHARED_PEOPLE = frozenset({"octo-reviewer", "octo-second", "Octo-Lead"})
SHARED_REASONS = {"revision": "it was decided at revision", "reference": "it names \"", "issue": "it decides ",
                  "form": "its reference is not the one line"}
SHARED_REFERENCE_CASES = [
    {
        "case": "current revision: a resolution of the challenge it was shown",
        "issue": 7342,
        "comments": [
            [101, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}\n```"],
            [102, "octo-second", "2026-12-28T10:00:00Z", "/denice challenge lamp-r2: dimming is not checked"],
        ],
        "decision": [103, "octo-reviewer", "2026-12-28T11:00:00Z", "/denice resolve lamp-r2\nref denice-aios/denice#7342 revision sha256:25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f objection 102"],
        "decided": "{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}",
        "revision": "25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f",
        "reference": "denice-aios/denice#7342 objection 102",
        "verdict": "accepted",
    },
    {
        "case": "current revision: an approval naming the challenge it lifts",
        "issue": 7342,
        "comments": [
            [101, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}\n```"],
            [102, "octo-second", "2026-12-28T10:00:00Z", "/denice challenge lamp-r2: dimming is not checked"],
        ],
        "decision": [103, "octo-reviewer", "2026-12-28T11:00:00Z", "/denice approve public sha256:5e52ba2da48e3719c4222c5bf08f285dbfb726ded0d073596326b079bdd1df3d\nref denice-aios/denice#7342 revision sha256:0161c3660be42e83c65c5a2f47a4d3f8f92bd1402006ef5cce4513be2915ac7a challenges 102"],
        "decided": "{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}",
        "revision": "0161c3660be42e83c65c5a2f47a4d3f8f92bd1402006ef5cce4513be2915ac7a",
        "reference": "denice-aios/denice#7342 challenges 102",
        "verdict": "accepted",
    },
    {
        "case": "current revision: an approval after another reviewer's approval",
        "issue": 7342,
        "comments": [
            [101, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}\n```"],
            [102, "octo-second", "2026-12-28T10:00:00Z", "/denice challenge lamp-r2: dimming is not checked"],
            [103, "Octo-Lead", "2026-12-28T11:00:00Z", "/denice approve public sha256:5e52ba2da48e3719c4222c5bf08f285dbfb726ded0d073596326b079bdd1df3d"],
        ],
        "decision": [104, "octo-reviewer", "2026-12-28T12:00:00Z", "/denice approve public sha256:5e52ba2da48e3719c4222c5bf08f285dbfb726ded0d073596326b079bdd1df3d\nref denice-aios/denice#7342 revision sha256:4aaa047b02fce9d715bb85097722e5499dacb528752a1e488ecd3188df075cbf challenges none"],
        "decided": "{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}",
        "revision": "4aaa047b02fce9d715bb85097722e5499dacb528752a1e488ecd3188df075cbf",
        "reference": "denice-aios/denice#7342 challenges none",
        "verdict": "accepted",
    },
    {
        "case": "stale revision: a check raised and resolved while the page was open",
        "issue": 7342,
        "comments": [
            [101, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}\n```"],
            [102, "octo-second", "2026-12-28T10:00:00Z", "/denice challenge lamp-r2: dimming is not checked"],
            [103, "octo-second", "2026-12-28T11:00:00Z", "/denice challenge lamp-r1: turning on is not checked"],
            [104, "octo-second", "2026-12-28T12:00:00Z", "/denice resolve lamp-r1"],
        ],
        "decision": [105, "octo-reviewer", "2026-12-28T13:00:00Z", "/denice approve public sha256:5e52ba2da48e3719c4222c5bf08f285dbfb726ded0d073596326b079bdd1df3d\nref denice-aios/denice#7342 revision sha256:0161c3660be42e83c65c5a2f47a4d3f8f92bd1402006ef5cce4513be2915ac7a challenges 102"],
        "decided": "{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}",
        "revision": "310cebc1c0db9464998d57ac0dc825914ccdc40c9edbc36d07c7c620449d933a",
        "reference": "denice-aios/denice#7342 challenges 102",
        "verdict": "refused: revision",
    },
    {
        "case": "wrong reference ID: another objection",
        "issue": 7342,
        "comments": [
            [101, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}\n```"],
            [102, "octo-second", "2026-12-28T10:00:00Z", "/denice challenge lamp-r2: dimming is not checked"],
        ],
        "decision": [103, "octo-reviewer", "2026-12-28T11:00:00Z", "/denice resolve lamp-r2\nref denice-aios/denice#7342 revision sha256:25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f objection 109"],
        "decided": "{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}",
        "revision": "25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f",
        "reference": "denice-aios/denice#7342 objection 102",
        "verdict": "refused: reference",
    },
    {
        "case": "wrong reference ID: another issue",
        "issue": 7342,
        "comments": [
            [101, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}\n```"],
            [102, "octo-second", "2026-12-28T10:00:00Z", "/denice challenge lamp-r2: dimming is not checked"],
        ],
        "decision": [103, "octo-reviewer", "2026-12-28T11:00:00Z", "/denice resolve lamp-r2\nref denice-aios/denice#7343 revision sha256:25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f objection 102"],
        "decided": "{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}",
        "revision": "25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f",
        "reference": "denice-aios/denice#7342 objection 102",
        "verdict": "refused: issue",
    },
    {
        "case": "racing objection change: the challenge was replaced before the save",
        "issue": 7342,
        "comments": [
            [101, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}\n```"],
            [102, "octo-second", "2026-12-28T10:00:00Z", "/denice challenge lamp-r2: dimming is not checked"],
            [103, "octo-second", "2026-12-28T11:00:00Z", "/denice challenge lamp-r2: the dim level drifts"],
        ],
        "decision": [104, "octo-reviewer", "2026-12-28T12:00:00Z", "/denice resolve lamp-r2\nref denice-aios/denice#7342 revision sha256:25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f objection 102"],
        "decided": "{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}",
        "revision": "f530500de74718aac404969a5592822a762882fc77a782e71b217c677d0d3822",
        "reference": "denice-aios/denice#7342 objection 103",
        "verdict": "refused: revision, reference",
    },
    {
        "case": "bytes: CRLF between the two lines reads as one line break",
        "issue": 7342,
        "comments": [
            [101, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}\n```"],
            [102, "octo-second", "2026-12-28T10:00:00Z", "/denice challenge lamp-r2: dimming is not checked"],
        ],
        "decision": [103, "octo-reviewer", "2026-12-28T11:00:00Z", "/denice resolve lamp-r2\r\nref denice-aios/denice#7342 revision sha256:25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f objection 102"],
        "decided": "{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}",
        "revision": "25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f",
        "reference": "denice-aios/denice#7342 objection 102",
        "verdict": "accepted",
    },
    {
        "case": "bytes: a trailing line break is not the canonical two lines",
        "issue": 7342,
        "comments": [
            [101, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}\n```"],
            [102, "octo-second", "2026-12-28T10:00:00Z", "/denice challenge lamp-r2: dimming is not checked"],
        ],
        "decision": [103, "octo-reviewer", "2026-12-28T11:00:00Z", "/denice resolve lamp-r2\nref denice-aios/denice#7342 revision sha256:25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f objection 102\n"],
        "decided": "{\"requirements\":[{\"id\":\"lamp-r1\",\"text\":\"The lamp turns on.\"},{\"id\":\"lamp-r2\",\"text\":\"The lamp dims.\"}],\"summary\":\"A desk lamp.\"}",
        "revision": "25b7239245843223791c9b3e122dc7ca2c0cfaccc3a8904aa0169cd45da6a39f",
        "reference": "denice-aios/denice#7342 objection 102",
        "verdict": "refused: form",
    },
    {
        "case": "bytes: unicode, escapes and a number kept as written in the wording",
        "issue": 7344,
        "comments": [
            [201, "octo-second", "2026-12-28T09:00:00Z", "/denice approval-request public\n\n```json\n{\"requirements\":[{\"id\":\"lampe-r1\",\"text\":\"La lampe s'allume — café + <b>\\\"vite\\\"</b> 💡\",\"level\":1.50}]}\n```"],
        ],
        "decision": [202, "octo-reviewer", "2026-12-28T10:00:00Z", "/denice challenge lampe-r1: the bulb icon is wrong\nref denice-aios/denice#7344 revision sha256:a024ee91112d498a1da0357db530bd8e2872d4b3092662231682e3e646c16fe8"],
        "decided": "{\"requirements\":[{\"id\":\"lampe-r1\",\"text\":\"La lampe s'allume — café + <b>\\\"vite\\\"</b> 💡\",\"level\":1.50}]}",
        "revision": "a024ee91112d498a1da0357db530bd8e2872d4b3092662231682e3e646c16fe8",
        "reference": "denice-aios/denice#7344",
        "verdict": "accepted",
    },
]


class ReferencedDecisions(unittest.TestCase):
    """#315: a decision Denice.ai records with the revision its reviewer was shown and the exact objection it decides
    (workitem.REFERENCE) counts only when the comments posted before it give that same reference, so a decision that
    raced a change its reviewer never saw clears nothing. Made-up issue, reviewers and wording."""

    PEOPLE = frozenset({"octo-reviewer", "octo-second"})

    def setUp(self):
        self.item = issue(7342, "Feature", TABS)
        self.item.comments = []
        self.post(5001, workitem.approval_request(self.item, workitem.read_block(self.item)), 9, "octo-second")

    def post(self, cid, text, hour, author="octo-reviewer", edited=False):
        self.item.comments.append(Comment(cid, author, text, f"2026-12-28T{hour:02d}:00:00Z", edited))

    def shown(self, first):
        """The referenced decision `first` as Denice.ai records it from a page that shows the issue as it stands now
        (its earlier referenced decisions read as verified)."""
        return workitem.reference(first, workitem.verified_decisions(self.item, self.PEOPLE), self.PEOPLE)

    def approval(self):
        return f"/denice approve public sha256:{current_hash(self.item)}"

    def state(self):
        return workitem.check_approval(self.item, workitem.read_block(self.item), self.PEOPLE)

    def challenged(self):
        return [problem for problem in self.state().problems if "is challenged" in problem]

    @staticmethod
    def revision(recorded):
        return workitem.REFERENCE.fullmatch(recorded.partition("\n")[2]).group(2)

    def test_a_decision_on_the_current_revision_counts(self):
        self.post(5002, "/denice challenge tabs-r3: two tabs could be one tab reopened twice", 10, "octo-second")
        resolve = self.shown("/denice resolve tabs-r3")
        self.assertTrue(resolve.startswith("/denice resolve tabs-r3\nref denice-aios/denice#7342 revision sha256:"))
        self.assertTrue(resolve.endswith(" objection 5002"))
        self.post(5003, resolve, 11)
        self.assertEqual(self.challenged(), [])
        approve = self.shown(self.approval())
        self.assertTrue(approve.endswith(" challenges none"))
        self.post(5004, approve, 12)
        state = self.state()
        self.assertTrue(state.current)
        self.assertEqual((state.problems, state.notes), ([], []))

    def test_a_decision_on_an_older_revision_is_refused_naming_both_revisions(self):
        """The page showed no check decisions; a challenge raised and resolved while it was open changes the revision,
        though neither shows on it."""
        seen = self.shown(self.approval())
        self.post(5002, "/denice challenge tabs-r1: the order is not checked", 10, "octo-second")
        self.post(5003, "/denice resolve tabs-r1", 11, "octo-second")
        now = self.shown(self.approval())
        self.assertNotEqual(self.revision(seen), self.revision(now))
        self.post(5004, seen, 12)
        state = self.state()
        self.assertIsNone(state.approved)
        self.assertIn(f"#7342: ignored \"{self.approval()}\" by octo-reviewer: it was decided at revision "
                      f"sha256:{self.revision(seen)[:12]}…, but denice-aios/denice#7342 was at revision "
                      f"sha256:{self.revision(now)[:12]}… when it was posted.", state.notes)
        self.post(5005, now, 13)
        self.assertTrue(self.state().current)

    def test_a_racing_approval_cannot_clear_a_challenge_its_reviewer_never_saw(self):
        self.post(5002, "/denice challenge tabs-r3: two tabs could be one tab reopened twice", 10, "octo-second")
        seen = self.shown(self.approval())
        self.assertTrue(seen.endswith(" challenges 5002"))
        self.post(5003, "/denice challenge tabs-r1: the order is not checked", 11, "octo-second")
        self.post(5004, seen, 12)
        state = self.state()
        self.assertIsNone(state.approved)
        self.assertEqual(self.challenged(), [
            "#7342: the check for tabs-r3 is challenged. The developer answers with \"/denice resolve tabs-r3\" or "
            "approves revised text.",
            "#7342: the check for tabs-r1 is challenged. The developer answers with \"/denice resolve tabs-r1\" or "
            "approves revised text."])
        # An approval made after seeing both challenges lifts them.
        both = self.shown(self.approval())
        self.assertTrue(both.endswith(" challenges 5002,5003"))
        self.post(5005, both, 13)
        self.assertEqual(self.state().problems, [])

    def test_a_racing_resolution_cannot_clear_a_challenge_that_replaced_the_one_it_saw(self):
        self.post(5002, "/denice challenge tabs-r3: two tabs could be one tab reopened twice", 10, "octo-second")
        seen = self.shown("/denice resolve tabs-r3")
        self.post(5003, "/denice challenge tabs-r3: a pinned tab reopens unpinned", 11, "octo-second")
        self.post(5004, seen, 12)
        state = self.state()
        self.assertEqual(len(self.challenged()), 1)
        now = self.shown("/denice resolve tabs-r3")
        self.assertIn(f"#7342: ignored \"/denice resolve tabs-r3\" by octo-reviewer: it was decided at revision "
                      f"sha256:{self.revision(seen)[:12]}…, but denice-aios/denice#7342 was at revision "
                      f"sha256:{self.revision(now)[:12]}… when it was posted; it names \"objection 5002\" where "
                      "denice-aios/denice#7342 then held \"objection 5003\".", state.notes)
        # Without its reference the same resolution would have lifted the challenge its reviewer never saw.
        self.item.comments[-1].body = seen.partition("\n")[0]
        self.assertEqual(self.challenged(), [])

    def test_only_a_listed_developer_s_unedited_referenced_decision_counts(self):
        self.post(5002, "/denice challenge tabs-r3: two tabs could be one tab reopened twice", 10, "octo-second")
        resolve = self.shown("/denice resolve tabs-r3")
        for author, edited, note in (("passer-by", False, "its author is not listed"),
                                     ("octo-reviewer", True, "it was edited after it was posted")):
            with self.subTest(note=note):
                self.item.comments = self.item.comments[:2]
                self.post(5003, resolve, 11, author, edited)
                self.assertEqual(len(self.challenged()), 1)
                self.assertTrue(any(note in n for n in self.state().notes))

    def test_a_reference_line_is_never_read_as_part_of_a_challenge_s_reason(self):
        """A challenge counts by its first line only when its reference verifies; otherwise it holds nothing, where
        without a reference line the whole text after the name is its reason."""
        challenge = self.shown("/denice challenge tabs-r3: two tabs could be one tab reopened twice")
        self.assertTrue(challenge.endswith(self.revision(challenge)))
        self.post(5002, challenge, 10)
        self.assertEqual(len(self.challenged()), 1)
        self.item.comments[-1].body = "/denice challenge tabs-r3: two tabs\n  ref the earlier review"
        self.assertEqual(self.challenged(), [])
        self.item.comments[-1].body = "/denice challenge tabs-r3: two tabs\nreferring to the earlier review"
        self.assertEqual(len(self.challenged()), 1)

    def test_the_shared_reference_cases(self):
        for case in SHARED_REFERENCE_CASES:
            with self.subTest(case["case"]):
                before = [Comment(cid, author, text, at) for cid, author, at, text in case["comments"]]
                cid, author, at, text = case["decision"]
                item = issue(case["issue"], "Feature", TABS, comments=before + [Comment(cid, author, text, at)])
                self.assertTrue(any(f"```json\n{case['decided']}\n```" in comment.body for comment in before))
                first = workitem.LINE_BREAK.sub("\n", text).partition("\n")[0]
                wanted = workitem.reference(first, issue(case["issue"], "Feature", TABS, comments=before), SHARED_PEOPLE)
                target, _, detail = case["reference"].partition(" ")
                self.assertEqual(wanted, f"{first}\nref {target} revision sha256:{case['revision']}"
                                         + (f" {detail}" if detail else ""))
                notes = []
                read = workitem.verified_decisions(item, SHARED_PEOPLE, notes)
                accepted = case["verdict"] == "accepted"
                self.assertEqual(read.comments[-1].body, first if accepted else "")
                reasons = [] if accepted else case["verdict"].removeprefix("refused: ").split(", ")
                for reason, note in SHARED_REASONS.items():
                    self.assertEqual(any(note in found for found in notes), reason in reasons, notes)

    def test_a_demonstration_decision_with_a_reference_line_counts_as_nothing(self):
        digest = "e" * 64
        plain = f"/denice demonstration rejected sha256:{digest}: the second tab opens blank"
        self.item.comments = [Comment(5002, "octo-reviewer", plain, "2026-12-28T10:00:00Z", author_id=58003)]
        self.assertEqual(workitem.demonstration_decisions(self.item, lambda login: True)[0],
                         {digest: workitem.Decision("rejected", "the second tab opens blank", "octo-reviewer", 5002,
                                                    "2026-12-28T10:00:00Z", 58003)})
        self.item.comments[0].body = f"{plain}\nref denice-aios/denice#7342 revision sha256:{'f' * 64}"
        decisions, notes = workitem.demonstration_decisions(self.item, lambda login: True)
        self.assertEqual(decisions, {})
        self.assertTrue(any("has a reference line" in note for note in notes))


class Completion(unittest.TestCase):
    """Section 6: completion records and locking."""

    def developed(self, block=TABS, author=workitem.CI_AUTHOR):
        item = issue(410, "Feature", block)
        record = workitem.completion_record(item, workitem.read_block(item), "7c1e2a9", 51234567890, 1)
        item.comments = [Comment(5, author, record, "2026-12-24T10:00:00Z")]
        return item, record

    def test_development_record_locks_each_requirement(self):
        item, record = self.developed()
        self.assertTrue(record.startswith("/denice development #410\ncommit 7c1e2a9  run 51234567890  attempt 1\nlocked tabs-r1 sha256:"))
        self.assertEqual(workitem.check_locked(item, workitem.read_block(item)), [])

    def test_edit_to_a_locked_requirement(self):
        item, _ = self.developed()
        item.body = body(edit(TABS, "Preserve separate tabs containing the same address.", "Preserve duplicate tabs."))
        self.assertEqual(workitem.check_locked(item, workitem.read_block(item)),
                         ["#410: requirement tabs-r3 of #410 is locked; open a new Feature that corrects #410."])

    def test_record_from_anyone_but_ci_proves_nothing(self):
        item, _ = self.developed(author=DEVELOPER)
        self.assertEqual(workitem.records(item), [])

    def test_task_record(self):
        task = issue(411, "Task", TASK, parent=Relative(410, "Feature"))
        self.assertEqual(workitem.completion_record(task, workitem.read_block(task), "7c1e2a9", 5, 2),
                         "/denice completed #411\ncommit 7c1e2a9  run 5  attempt 2")


class RequiredFields(unittest.TestCase):
    """Fields the spec requires on every requirement and in each kind of demonstration plan (requirements acceptance,
    feature-demonstration; section 2.3)."""

    def test_a_requirement_needs_its_check(self):
        without = edit(TABS, "    check: Open the same address twice, crash; two tabs reopen.\n", "")
        self.assertEqual(workitem.check_names({410: workitem.read_block(issue(410, "Feature", without))}),
                         ["#410: requirement tabs-r3 has no \"check:\". Add the simplest practical way a reviewer can "
                          "check it; if it cannot be checked as written, flag the gap for review."])
        self.assertEqual(workitem.check_names({410: workitem.read_block(issue(410, "Feature", TABS))}), [])

    def test_a_retired_requirement_needs_no_check(self):
        retired = TABS + "retired:\n  - id: tabs-r2\n    text: Restore the window size.\n"
        self.assertEqual(workitem.check_names({410: workitem.read_block(issue(410, "Feature", retired))}), [])

    def test_a_script_demonstration_says_what_viewers_see(self):
        without = edit(TABS, "  viewers-see: Three tabs, two with the same address, reopen in order after the crash.\n", "")
        self.assertEqual(problems(issue(410, "Feature", without)),
                         ["#410: the script demonstration needs \"viewers-see:\", what the person watching should see. "
                          "Agree it in the requirements review."])
        self.assertEqual(problems(issue(410, "Feature", TABS)), [])

    def test_an_exception_holds_its_limitation_and_evidence(self):
        plan = TABS[TABS.index("demonstration:"):TABS.index("release-needed:")]
        exception = edit(TABS, plan, "demonstration:\n  kind: exception\n  limitation: No visible behavior changes.\n"
                                     "  evidence: The release record's per-target Rust coverage table, six rows.\n")
        self.assertEqual(problems(issue(410, "Feature", exception)), [])
        self.assertEqual(problems(issue(410, "Feature", edit(exception, "  limitation: No visible behavior changes.\n", ""))),
                         ["#410: the exception demonstration needs \"limitation:\", why a recording would add little. "
                          "Agree it in the requirements review."])
        blank = edit(exception, "  evidence: The release record's per-target Rust coverage table, six rows.\n",
                     "  evidence: \"\"\n")
        self.assertEqual(problems(issue(410, "Feature", blank)),
                         ["#410: the exception demonstration needs \"evidence:\", the agreed alternative evidence. Agree "
                          "it in the requirements review."])


class Corrections(unittest.TestCase):
    """Section 6: where a correction goes (requirement revert-work)."""

    def setUp(self):
        self.issues = {}

    def add(self, item, record=False):
        if record:
            record_text = workitem.completion_record(item, workitem.read_block(item), "7c1e2a9", 51234567890, 1)
            item.comments = [Comment(5, workitem.CI_AUTHOR, record_text, "2026-12-24T10:00:00Z")]
        self.issues[item.number] = item
        return item

    def arrange(self, locked):
        """#410 with Task #411, merged and recorded; #410 has its Development record when `locked`."""
        self.add(issue(410, "Feature", TABS, children=[Relative(411, "Task")]), record=locked)
        self.add(issue(411, "Task", TASK, parent=Relative(410, "Feature")), record=True)

    def problems(self, item):
        self.add(item)
        return workitem.correction_problems(item, workitem.read_block(item), self.issues.get, PEOPLE)

    def task_412(self, extra="corrects: [411]\n"):
        return issue(412, "Task", edit(TASK, "[tabs-r1]", "[tabs-r3]") + extra, parent=Relative(410, "Feature"))

    def feature_490(self, corrects):
        return issue(490, "Feature", OBVIOUS + f"corrects: {corrects}\n")

    def test_a_correction_task_under_a_feature_in_progress(self):
        self.arrange(locked=False)
        self.assertEqual(self.problems(self.task_412()), [])

    def test_no_new_task_under_a_locked_feature(self):
        self.arrange(locked=True)
        self.assertEqual(self.problems(self.task_412()),
                         ["#412: its parent Feature #410 is locked (it has its Development record), so new work on it is a "
                          "new top-level Feature that corrects #410, never a new Task under it."])

    def test_the_locked_features_own_completed_tasks_stay_valid(self):
        self.arrange(locked=True)
        self.assertEqual(self.problems(self.issues[411]), [])

    def test_a_new_feature_corrects_a_locked_feature(self):
        self.arrange(locked=True)
        self.assertEqual(self.problems(self.feature_490("[410]")), [])
        self.assertEqual(self.problems(self.feature_490("[410, 411]")), [])

    def test_no_new_feature_corrects_a_feature_in_progress(self):
        """The spec's corrections table: with #411 merged into working and #410 in progress, the correction is a new Task
        under #410, never a new top-level Feature, whether it names the merged Task or the open Feature."""
        self.arrange(locked=False)
        for corrects, target in (("[411]", 411), ("[410]", 410)):
            with self.subTest(corrects=corrects):
                self.assertEqual(self.problems(self.feature_490(corrects)),
                                 [f"#490: it corrects #{target}, work of Feature #410, which is still in progress (it has "
                                  "no Development record); add a correction Task under the open Feature #410 instead of "
                                  "a new top-level Feature."])

    def test_correcting_a_locked_task_links_its_feature(self):
        self.arrange(locked=True)
        self.assertEqual(self.problems(self.feature_490("[411]")),
                         ["#490: it corrects #411, a Task of the locked Feature #410; link the original Feature too: "
                          "\"corrects:\" also names #410."])

    def test_only_a_feature_corrects_locked_work(self):
        self.arrange(locked=True)
        bug = issue(450, "Bug", BUG + "corrects: [411]\n")
        self.assertEqual(self.problems(bug),
                         ["#450: #411 is locked work of Feature #410; only a new top-level Feature can correct it. Open "
                          "one with \"corrects: [410]\"."])

    def test_a_task_corrects_only_a_task_of_its_own_feature(self):
        self.arrange(locked=False)
        self.add(issue(433, "Feature", OBVIOUS))
        for target in (410, 433):
            with self.subTest(target=target):
                self.assertEqual(self.problems(self.task_412(f"corrects: [{target}]\n")),
                                 [f"#412: a Task corrects a Task of its own parent Feature; #{target} is not one. To "
                                  "correct other work, open a new top-level Feature that corrects it."])

    def test_corrects_names_another_existing_feature_or_task(self):
        self.arrange(locked=True)
        self.add(issue(450, "Bug", BUG))
        self.assertEqual(self.problems(self.feature_490("[999]")),
                         ["#490: \"corrects:\" names #999, which is not an issue. Correct the number."])
        self.assertEqual(self.problems(self.feature_490("[490]")),
                         ["#490: an issue cannot correct itself; remove #490 from \"corrects:\"."])
        self.assertEqual(self.problems(self.feature_490("[450]")),
                         ["#490: a Feature corrects a Feature or one of its Tasks; #450 is a Bug."])

    def test_the_issues_correcting_an_issue_are_found_by_searching_the_blocks(self):
        """Links in both directions: "corrects points back; the website and the validator find the forward links by
        searching blocks for corrects naming the issue, so several later changes can all refer to #411"."""
        self.arrange(locked=False)
        self.add(self.task_412())
        self.add(self.feature_490("[410]"))
        blocks = {number: workitem.read_block(item) for number, item in self.issues.items()}
        self.assertEqual(workitem.corrected_by(411, blocks), [412])
        self.assertEqual(workitem.corrected_by(410, blocks), [490])
        self.assertEqual(workitem.corrected_by(490, blocks), [])
        blocks[490] = {"corrects": [410, 411]}
        blocks[491] = {"corrects": 411}
        self.assertEqual(workitem.corrected_by(411, blocks), [412, 490], "a \"corrects:\" that is not a list names nothing")

    def test_a_completed_bug_is_corrected_only_by_a_new_bug(self):
        """A completed Bug (it has its completion record) is corrected by a new Bug, as a locked Feature is by a new
        Feature; a Task or a Feature naming it in "corrects:" is refused."""
        self.arrange(locked=False)
        self.add(issue(450, "Bug", BUG), record=True)
        self.assertEqual(self.problems(issue(451, "Bug", BUG + "corrects: [450]\n")), [])
        for item in (self.task_412("corrects: [450]\n"), self.feature_490("[450]")):
            with self.subTest(type=item.type):
                self.assertEqual(self.problems(item), [f"#{item.number}: #450 is a completed Bug; only a new Bug can "
                                                       "correct it. Open one with \"corrects: [450]\"."])


class SeparateTaskPullRequest(unittest.TestCase):
    """Section 4.2: a separate Task pull request's dated request and prior approval (requirement task-pr-exception).
    pullrequest is tested here: it has no test module of its own, and it works on workitem's Issue and Comment."""

    OPENED = "2026-12-22T09:00:00Z"

    def setUp(self):
        self.task = issue(411, "Task", TASK, parent=Relative(410, "Feature"))

    def approve(self, requested="2026-12-21T08:00:00Z", approved="2026-12-21T09:00:00Z"):
        self.task.comments = self.request_and_approval(900, requested, approved)

    def request_and_approval(self, request_id, requested, approved):
        """A request naming the Task's current parent, and the developer's approval of it."""
        text = pullrequest.task_pr_request(self.task, "The tab list format is needed by the session sync work first.")
        digest = workitem.fingerprint(pullrequest.TASK_REQUEST.match(text).group(1))
        return [Comment(request_id, DEVELOPER, text, requested),
                Comment(request_id + 1, DEVELOPER, f"/denice approve task-pr {request_id} sha256:{digest}", approved)]

    def check(self):
        return pullrequest.task_pr_approval(self.task, PEOPLE, self.OPENED)

    def test_request_then_approval_before_the_pull_request(self):
        self.approve()
        self.assertEqual(self.check(), [])

    def test_the_approval_comes_after_the_request(self):
        self.approve(requested="2026-12-21T10:00:00Z", approved="2026-12-21T09:00:00Z")
        self.assertEqual(self.check(), ["#411: the approval of a separate pull request is not later than the request it "
                                        "names. The developer approves a request after it is posted; post the request "
                                        "again and get it approved."])

    def test_the_request_names_the_tasks_current_parent(self):
        self.approve()
        self.task.parent = Relative(433, "Feature")
        self.assertEqual(self.check(), ["#411: the approved request names parent Feature #410, but #411's parent is now "
                                        "#433. Post a new request for this parent and get it approved before opening the "
                                        "pull request."])

    def test_a_new_approval_for_the_new_parent_counts(self):
        self.approve()
        self.task.parent = Relative(433, "Feature")
        self.task.comments += self.request_and_approval(902, "2026-12-21T10:00:00Z", "2026-12-21T11:00:00Z")
        self.assertEqual(self.check(), [])

    def test_with_both_approvals_failing_the_most_recent_one_s_problem_is_reported(self):
        """The first approval names the former parent and the re-approval for the new parent comes after the pull request
        opened: neither counts, and only the re-approval's problem is reported, never the older one's."""
        self.approve()
        self.task.parent = Relative(433, "Feature")
        self.task.comments += self.request_and_approval(902, "2026-12-22T08:00:00Z", "2026-12-22T10:00:00Z")
        self.assertEqual(self.check(), ["#411: the approval of a separate pull request was posted after the pull request "
                                        "opened. The developer approves the justification before the pull request is "
                                        "opened; close this one and open a new pull request."])

    def test_a_referenced_approval_counts_only_for_the_request_and_parent_it_names(self):
        """#315: an approval Denice.ai records with its reference counts only naming the exact request and the Task's
        parent as the comments before it give them. Made-up reviewer."""
        people = frozenset({"octo-reviewer"})
        text = pullrequest.task_pr_request(self.task, "The tab list format is needed by the session sync work first.")
        digest = workitem.fingerprint(pullrequest.TASK_REQUEST.match(text).group(1))
        request = Comment(6001, "octo-reviewer", text, "2026-12-21T08:00:00Z")
        self.task.comments = [request]
        first = f"/denice approve task-pr 6001 sha256:{digest}"
        recorded = workitem.reference(first, self.task, people, pullrequest.task_pr_reference)
        self.assertEqual(recorded, f"{first}\nref denice-aios/denice#411 revision sha256:{digest} parent #410")
        for name, body, counts in (("as recorded", recorded, True),
                                   ("another parent", recorded.replace("parent #410", "parent #433"), False),
                                   ("another Task", recorded.replace("#411", "#412"), False)):
            with self.subTest(name):
                self.task.comments = [request, Comment(6002, "octo-reviewer", body, "2026-12-21T09:00:00Z")]
                found = pullrequest.task_pr_approval(self.task, people, self.OPENED)
                self.assertEqual(found == [], counts, found)
        # The Task moved to another Feature after its reviewer saw the request: the recorded approval names nothing now.
        self.task.parent = Relative(433, "Feature")
        self.task.comments = [request, Comment(6002, "octo-reviewer", recorded, "2026-12-21T09:00:00Z")]
        self.assertTrue(any("has no approval" in problem
                            for problem in pullrequest.task_pr_approval(self.task, people, self.OPENED)))

    def test_an_approval_after_the_pull_request_opened(self):
        self.approve(approved="2026-12-22T10:00:00Z")
        self.assertEqual(self.check(), ["#411: the approval of a separate pull request was posted after the pull request "
                                        "opened. The developer approves the justification before the pull request is "
                                        "opened; close this one and open a new pull request."])


if __name__ == "__main__":
    unittest.main()
