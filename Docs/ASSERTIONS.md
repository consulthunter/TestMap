# Assertions

Which calls in a test TestMap counts as assertions, and what kind of check each is. The rules are in
`TestMap/Services/StaticAnalysis/Assertions/`: `AssertionPatternCatalog` recognizes a call, and
`AssertionKindRules` has the kind of every method. A method that is in no list is `unknown`, never a guess.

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
