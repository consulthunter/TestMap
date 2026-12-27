# Feature Specification: Assertion Count and Strength

**Feature Branch**: `feature/assertion-strength`

**Created**: 2026-12-27

**Status**: Implemented, labels not yet compared with labels by hand

**Input**: Issue #42 of the TestMap 4 plan (#35): "A count and a label take the place of assertion lineage."

**Replaces**: [005-non-trivial-assertions](../005-non-trivial-assertions/spec.md)

## Purpose

Generated tests that pass may check little. The label tells how strong the kind of check is, so that a study can
ask whether generated tests check less than the ones people wrote, and whether models and agents differ. It
replaces the tracing of each assertion back to the method under test, which was experimental and whose question
the mutation score answers better.

The exact rules are in [Docs/ASSERTIONS.md](../../Docs/ASSERTIONS.md). This page has what the measurement needs
to be used in a study.

## User Scenarios

1. **Label the generated tests.** Given an attempt with a test, when it is recorded, then its rows have a count,
   a label, a count for each kind and the version of the rules.
2. **Label a test that failed.** Given a model's test that doesn't compile, when it is recorded, then it is read
   from its text, and `assertion_basis` says so.
3. **Label the repository's own tests.** Given a mined repository, then each of its tests has a row, which no
   attempt changes.
4. **Keep versions apart.** Given a result file of version 3, when version 4's `Analysis` reads it, then it stops
   and names the version to use. Given a results path that holds such a file, then a run stops before it starts.

## Requirements

- **FR-001**: The unit of analysis MUST be one test method. A row at attempt grain MUST be the sum over the
  attempt's tests, and its label MUST follow from that sum by the same rule.
- **FR-002**: Every test method that TestMap finds is eligible: the repository's own, the ones an agent added or
  changed, and every test a model returned with a method name, whether it compiled or not.
- **FR-003**: The scope MUST be the test method, its attributes and one step into the helper methods it calls.
- **FR-004**: An assertion whose kind isn't known MUST be counted as unknown and never guessed. It MUST NOT lower
  a strong label or hide behind a weak one.
- **FR-005**: An assertion that can't fail MUST be counted apart and MUST NOT affect the label.
- **FR-006**: A test that can't be read MUST have empty values, never zero. The attempt's failure columns say why
  there was no test.
- **FR-007**: Every row MUST carry the version of the rules. A change that can change a count or a label MUST get
  a new version, and labels of different versions MUST NOT be compared.
- **FR-008**: An attempt MUST NOT rewrite the row of one of the repository's own tests. A model's test MUST have a
  row for each run, because attempts that name their test alike share a member.
- **FR-009**: The result file MUST have a new schema version (5.0) and no second file for assertions.
- **FR-010**: `Analysis` MUST refuse result files of schema 3.0 and 4.0 with a message that says which version
  reads them.

## Consequences for the comparison of the lanes

- Both lanes use the same rules, the same recognition and the same place in the run: the tests are read while the
  attempt's code is in place.
- An agent's test is always read as part of its project. A model's test that doesn't compile is read as text.
  Mock checks and helpers outside the code are missed there, so such a label can only be too weak or unknown.
  Compare failed attempts by `assertion_basis`, or leave them out.
- An agent often writes several tests in one attempt, and the label of an attempt is the strongest it earned. Use
  the rows of single tests to compare how tests are written, and the attempt's row to compare what an attempt
  delivers.
- There is no baseline to pair with. The label describes a test and isn't a change from before.
- A repository with assertions of its own needs a list in the config
  ([CONFIG.md](../../Docs/CONFIG.md#assertions-a-project-wrote-itself)), or many of its labels are `Unknown`.
  Fix the list before a study starts, because it applies to every lane.

## Results of version 3

They keep their tracing columns and are analyzed with version 3. Their tests can be labelled later from copies of
the databases, which hold the code of every generated test. That isn't part of this feature.

## Success Criteria

- **SC-001**: Every generated test with a method name has a count and a label.
- **SC-002**: The samples in `AssertionStrengthTests` and `AssertionKindTests` get the labels written beside them.
- **SC-003**: No tracing table, column or result file is left.
- **SC-004**: About 100 tests labelled by hand agree with the labels often enough for a paper. *Still to do.*
