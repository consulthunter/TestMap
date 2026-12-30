# Design docs

Plans, and the reasons behind what is built. How to use TestMap is in [Docs](../), not here.

Every page but this one has a status line under its title:

```text
Status: <state> · last checked <date> at <commit> · left: <what is not done>
```

| State | Meaning |
|---|---|
| **reference** | describes something that is built; correct it when the code changes |
| **live plan** | work that is under way or still wanted; `left` names it |
| **parked** | not started, and not scheduled |
| **archived** | finished, and kept for its reasons, not kept up to date. It moves to `archive/` |

A pull request that finishes a step of a plan updates that plan's status line.

## Reference

| Page | About |
|---|---|
| [Decisions](decisions.md) | why targets, measurements and the study rules are the way they are |
| [Links from tests to methods, checked](links-checked.md) | 140 links judged by reading the code, and what was wrong |

## Live plans

The page has the reasons and the design. The issue has the steps, one sub-issue for each, and says how far they
are.

| Page | Issue | About |
|---|---|---|
| [TestMap 4](plan-testmap-4.md) | [#35](https://github.com/consulthunter/testmap/issues/35) | saved images, runs that pause, and rules you can check |

## Older designs

Until December 2026 each feature had a specification of its own, and a research constitution stood above them all.
What still holds has moved: how to read the numbers to [measurements](../components/measurements.md), the target
files to [targets](../components/targets.md) and [their format](../reference/target-files.md), and the reasons to
[decisions](decisions.md). The originals are in version 3.1.0:
[specifications](https://github.com/consulthunter/testmap/tree/v3.1.0/specs) and
[constitution](https://github.com/consulthunter/testmap/blob/v3.1.0/.specify/memory/constitution.md) (version
1.0.0, July 16, 2026). Cite them there.
