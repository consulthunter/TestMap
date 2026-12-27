# Assertions

Which calls in a test TestMap counts as assertions, what kind of check each is, and how strong a test's checks
are together. The rules are in
`TestMap/Services/StaticAnalysis/Assertions/`: `AssertionPatternCatalog` recognizes a call, and
`AssertionKindRules` has the kind of every method, `AssertionInspector` looks at what an assertion is given, and
`AssertionStrengthAnalyzer` counts for a whole test. A method that is in no list is `unknown`, never a guess.

## Kinds

| Kind | The assertion checks | Examples |
|---|---|---|
| `existence` | that something exists, isn't null or isn't empty, or that code ran without an exception | `Assert.NotNull`, `Is.Not.Empty`, `BeNull`, `Assert.DoesNotThrow` |
| `boolean` | that a condition is true or false | `Assert.True`, `Assert.That(x)`, `BeTrue` |
| `value` | that a result equals a value, or compares with one | `Assert.Equal`, `Is.GreaterThan`, `HaveCount`, `ShouldBe` |
| `error` | that an error is raised, or what it says | `Assert.Throws`, `Throws.TypeOf`, `Throw`, `WithMessage` |
| `containment` | that a text or a collection contains something, matches, or is empty | `Assert.Contains`, `Does.StartWith`, `ContainSingle`, `Assert.All` |
| `type` | the type of a result | `Assert.IsType`, `Is.InstanceOf`, `BeAssignableTo` |
| `mock` | that a mock was called, or wasn't | Moq `Verify`, NSubstitute `Received`, FakeItEasy `MustHaveHappened` |
| `snapshot` | that a result matches a stored snapshot | Verify, Snapshooter, `ShouldMatchApproved` |
| `unknown` | something these lists don't know | a project's own assertion, `Assert.Raises`, `Assert.Fail` |

## What counts

- **One call is one assertion.** `x.Should().NotBeNull().And.Be(3)` holds two, and `Should()` itself is none. An
  NUnit constraint belongs to its `Assert.That`: `Assert.That(x, Is.Not.Null.And.EqualTo(3))` is one. When it
  checks several things, its kind is the first it has of value, error, containment, type, boolean, existence.
- **Groups don't count, what stands inside them does:** `Assert.Multiple`, `AssertionScope`,
  `ShouldSatisfyAllConditions`.
- **Calls that check nothing don't count:** `Assert.Pass`, `Assert.Ignore`, `Assert.Skip`,
  `Assert.Inconclusive`, setting up a mock, and the options of `BeEquivalentTo`.
- **Comparing with null, true or false** is `existence` or `boolean`, not `value`: `Assert.Equal(null, x)` checks
  no more than `Assert.Null(x)`.
- **FluentAssertions and AwesomeAssertions** follow the same rules. AwesomeAssertions has a name of its own from
  version 9. Until then its assembly and namespace are called FluentAssertions, so it is recorded as that.
- **A project's own assertions** count when their class has `Assert` in its name. Their kind is `unknown` until
  the config lists them, see [CONFIG.md](CONFIG.md#assertions-a-project-wrote-itself).
- **When a package is missing** and a call doesn't bind, the way it is written decides: `Assert.X(...)`,
  `x.Should().X(...)` and `x.ShouldX(...)`. Mock checks aren't recognized then.

## Strength

Every test gets a count of its assertions and one label. The labels are adapted from *All Smoke, No Alarm:
Oracle Signals in Agent-Authored Test Code* ([Banik, Chowdhury and Shamim, 2026](https://arxiv.org/pdf/2606.18168)).
The rules for C# are TestMap's own, so its numbers can't be set beside the paper's without saying so.

| Label | The test checks |
|---|---|
| `W1` | nothing |
| `W2` | only that something exists |
| `W3` | only that something is true or false |
| `W4` | only that a mock was called, or wasn't |
| `W5` | only that a stored snapshot matches |
| `S1` | a value |
| `S2` | an error, containment or a type |
| `S3` | two or more of value, error, containment and type |
| `Unknown` | something, but nothing TestMap knows the kind of |

The strongest kinds decide. An existence check beside a value check leaves the label at `S1`. When a test has
several weak kinds, the label is the first of boolean, existence, mock and snapshot. An unknown assertion could
be a strong one, so beside weak ones the label is `Unknown`, and beside a strong one it changes nothing.

### Looking inside an assertion

- **A condition counts as what it asks.** This holds for `Assert.True`, `Assert.That(x)`, `BeTrue` and the like:

  | The condition | counts as |
  |---|---|
  | `a == b`, `a > b`, `a.Equals(b)`, `a.SequenceEqual(b)`, `a is 3` | `value` |
  | `a == null`, `a is not null`, `HasValue`, `IsNullOrEmpty`, `list.Any()`, `File.Exists` | `existence` |
  | `Contains`, `StartsWith`, `IsMatch`, `All`, `list.Any(x => ...)` | `containment` |
  | `a is Foo`, `IsAssignableFrom` | `type` |
  | anything else, such as `result.Success` | `boolean` |

  With `&&` and `||`, the strongest side counts.
- **An assertion that can't fail** is counted as `always_true`, and the label ignores it. That is
  `Assert.True(true)` or a comparison of two literals, such as `Assert.Equal(1, 1)`. A constant with a name is
  not looked up, since it may come from the code under test.
- **`Assert.Fail()` in a `try`** that has a `catch` says that the code has to throw, so it is `error`. Anywhere
  else it is `unknown`. `Assert.True(false)` is the same.
- **`[ExpectedException]`** is one `error` check. NUnit's `ExpectedResult` is one `value` check, and other
  results that a test returns are `unknown`.

### Helper methods

Counting goes one step into the methods of the test code that a test calls. A helper that is called twice counts
twice, and `helper_count` says how many of the assertions came from helpers. What a helper calls in turn isn't
followed. A helper in another project of the solution counts only with assertions of a framework TestMap knows,
because that project may be the code under test. A class such as `MoneyAssert` counts by the assertions in its
methods, and as `unknown` when they hold none.

### Where the numbers are

- **The table `test_assertion_strengths`** has the count, the label and one column for each kind. The
  repository's own tests get a row when the repository is mined, and an attempt never rewrites it. The tests of
  an agent get theirs from the analysis after the attempt. A test that a model wrote has a row for every run of
  it (`generated_test_execution_id`), because two attempts may give their tests the same name.
- **The result file** has `assertion_count`, `assertion_strength`, `assertion_kinds` (such as
  `value=2;error=1`), `assertion_basis` and `assertion_strength_rules`. The row of an attempt adds up all its
  tests, and its label comes from that sum. So an attempt with one test for a value and one for an error is
  `S3`.
- **`assertion_basis`** says how a test was read. `Project` means as part of its project, where names lead to
  their packages and helpers. `Text` means from its code alone, because it was never applied or didn't compile.
  Then only the way a call is written tells what it is, mock checks aren't recognized, and only helpers in the
  same code are followed.
- **Empty cells** mean that there was no test to read, for example because the model's answer held none. They
  never mean zero.

The rules have a version, `strength-1`. Labels made with different versions can't be compared.

### What a label doesn't say

It says what kind of check a test makes. It doesn't say that the check is right, or that it touches the method
under test. The mutation score answers that better, so report both: strong labels with a low mutation score are
the interesting cases. Before you use the labels in a paper, label about 100 tests by hand and report how often
you agree with them.
