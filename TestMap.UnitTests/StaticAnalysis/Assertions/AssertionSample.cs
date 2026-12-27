using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TestMap.UnitTests.StaticAnalysis.Assertions;

/// <summary>
/// A test method compiled against small copies of the assertion and mock libraries: the same namespaces, types
/// and method names, without their packages. xUnit is the real one, since this project uses it.
/// </summary>
internal sealed class AssertionSample
{
    private AssertionSample(SemanticModel model, SyntaxNode root)
    {
        Model = model;
        Root = root;
    }

    public SemanticModel Model { get; }
    public SyntaxNode Root { get; }

    public MethodDeclarationSyntax Test => Method("Test");

    public MethodDeclarationSyntax Method(string name)
    {
        return Root.DescendantNodes().OfType<MethodDeclarationSyntax>().First(m => m.Identifier.Text == name);
    }

    /// <summary>The calls of the test in the order they are written.</summary>
    public IReadOnlyList<(InvocationExpressionSyntax Syntax, ISymbol? Symbol)> Calls()
    {
        return Test.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .OrderBy(call => call.Span.End)
            .Select(call => (call, Resolve(call)))
            .ToList();
    }

    /// <param name="body">The statements of the test.</param>
    /// <param name="usings">The libraries it uses, as namespaces.</param>
    /// <param name="members">Other members of the test class.</param>
    /// <param name="types">Other types of the test project.</param>
    /// <param name="attributes">Attributes of the test.</param>
    /// <param name="withLibraries">False leaves the libraries out, so that no assertion binds.</param>
    public static AssertionSample Compile(
        string body,
        string usings = "Xunit",
        string members = "",
        string types = "",
        string attributes = "",
        bool withLibraries = true)
    {
        var imports = string.Join(
            Environment.NewLine,
            usings.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ns => $"using {ns};"));
        var source = $$"""
                       using System;
                       using System.Collections.Generic;
                       using System.Linq;
                       using System.Threading.Tasks;
                       {{imports}}

                       public class SampleTests
                       {
                           private readonly int number = 3;
                           private readonly string text = "abc";
                           private readonly bool flag = true;
                           private readonly object thing = new();
                           private readonly List<int> list = [1, 2, 3];

                           {{attributes}}
                           public void Test()
                           {
                               {{body}}
                           }

                           {{members}}
                       }

                       {{types}}
                       """;
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(source) };
        if (withLibraries) trees.Add(LibraryTree.Value);

        var compilation = CSharpCompilation.Create(
            "Samples",
            trees,
            withLibraries ? [.. SystemReferences.Value, XunitReference.Value] : SystemReferences.Value,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        if (withLibraries)
        {
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.True(errors.Count == 0, "The sample doesn't compile: " + string.Join(Environment.NewLine, errors));
        }

        return new AssertionSample(compilation.GetSemanticModel(trees[0]), trees[0].GetRoot());
    }

    // Read once: every sample needs them, and reading them takes longer than the rest.
    private static readonly Lazy<SyntaxTree> LibraryTree = new(() => CSharpSyntaxTree.ParseText(Libraries));

    private static readonly Lazy<MetadataReference> XunitReference =
        new(() => MetadataReference.CreateFromFile(typeof(Assert).Assembly.Location));

    private static readonly Lazy<IReadOnlyList<MetadataReference>> SystemReferences = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal))
        .Append(typeof(object).Assembly.Location)
        .Distinct()
        .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
        .ToList());

    private ISymbol? Resolve(InvocationExpressionSyntax call)
    {
        var info = Model.GetSymbolInfo(call);
        return info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
    }

    private const string Libraries = """
        using System;
        using System.Collections.Generic;
        using System.Linq.Expressions;
        using System.Threading.Tasks;

        namespace FluentAssertions
        {
            using Primitives;
            using Specialized;
            public static class AssertionExtensions
            {
                public static ObjectAssertions Should(this object? value) => new();
                public static ActionAssertions Should(this Action action) => new();
            }
            public class AndConstraint<T> { public T And => default!; public T Which => default!; }
            public static class FluentActions { public static Action Invoking(Action action) => action; }
        }
        namespace FluentAssertions.Primitives
        {
            public class ObjectAssertions
            {
                public AndConstraint<ObjectAssertions> Be(object? expected, string because = "") => new();
                public AndConstraint<ObjectAssertions> NotBeNull(string because = "") => new();
                public AndConstraint<ObjectAssertions> BeTrue(string because = "") => new();
                public AndConstraint<ObjectAssertions> HaveValue() => new();
                public AndConstraint<ObjectAssertions> HaveValue(decimal expected) => new();
                public AndConstraint<ObjectAssertions> HaveCount(int expected) => new();
                public AndConstraint<ObjectAssertions> Contain(object expected) => new();
                public AndConstraint<ObjectAssertions> BeOfType<T>() => new();
                public AndConstraint<ObjectAssertions> BeSealed() => new();
                public AndConstraint<ObjectAssertions> BeEquivalentTo(
                    object expected, Func<Options, Options>? config = null) => new();
                public DateTimeRangeAssertions BeLessThan(TimeSpan span) => new();
            }
            public class DateTimeRangeAssertions
            {
                public AndConstraint<ObjectAssertions> Before(DateTime target) => new();
            }
            public class Options { public Options Excluding(string member) => this; }
        }
        namespace FluentAssertions.Specialized
        {
            public class ActionAssertions
            {
                public ExceptionAssertions Throw<T>(string because = "") where T : Exception => new();
                public void NotThrow(string because = "") { }
            }
            public class ExceptionAssertions { public ExceptionAssertions WithMessage(string pattern) => this; }
        }
        namespace FluentAssertions.Extensions
        {
            public static class FluentTimeSpanExtensions
            {
                public static TimeSpan Seconds(this int value) => TimeSpan.FromSeconds(value);
            }
        }
        namespace FluentAssertions.Execution
        {
            public sealed class AssertionScope : IDisposable
            {
                public void AddReportable(string key, string value) { }
                public void Dispose() { }
            }
        }
        namespace AwesomeAssertions
        {
            public static class AssertionExtensions
            {
                public static Primitives.ObjectAssertions Should(this object? value) => new();
            }
        }
        namespace AwesomeAssertions.Primitives
        {
            public class ObjectAssertions { public void Be(object? expected, string because = "") { } }
        }
        namespace Shouldly
        {
            public static class ShouldBeTestExtensions
            {
                public static void ShouldBe<T>(this T actual, T expected, string? customMessage = null) { }
                public static void ShouldBeTrue(this bool actual) { }
                public static void ShouldNotBeNull(this object? actual) { }
                public static void ShouldContain(this string actual, string expected) { }
                public static void ShouldBeOfType<T>(this object? actual) { }
                public static void ShouldMatchApproved(this string actual) { }
                public static void ShouldSatisfyAllConditions(this object actual, params Action[] conditions) { }
            }
            public static class Should { public static T Throw<T>(Action action) where T : Exception => default!; }
        }
        namespace NUnit.Framework
        {
            using Constraints;
            public class Assert
            {
                public static void That(bool condition) { }
                public static void That(bool condition, string message) { }
                public static void That<T>(T actual, IResolveConstraint constraint, string? message = null) { }
                public static void AreEqual(object? expected, object? actual) { }
                public static void Greater(int left, int right) { }
                public static T Throws<T>(Action code) where T : Exception => default!;
                public static T Catch<T>(Action code) where T : Exception => default!;
                public static void DoesNotThrow(Action code) { }
                public static void Multiple(Action code) { }
                public static void Pass() { }
                public static void Ignore(string reason) { }
                public static void Fail(string message) { }
            }
            public class StringAssert { public static void Contains(string expected, string actual) { } }
            public class CollectionAssert { public static void AllItemsAreUnique(object items) { } }
            public abstract class Is
            {
                public static ConstraintExpression Not => new();
                public static Constraint Null => new();
                public static Constraint True => new();
                public static Constraint Empty => new();
                public static Constraint EqualTo(object? expected) => new();
                public static Constraint GreaterThan(object expected) => new();
                public static Constraint TypeOf<T>() => new();
                public static Constraint InstanceOf<T>() => new();
            }
            public abstract class Does { public static Constraint Contain(string text) => new(); }
            public abstract class Has
            {
                public static ConstraintExpression Count => new();
                public static ConstraintExpression Some => new();
                public static Constraint Member(object item) => new();
                public static ConstraintExpression Property(string name) => new();
            }
            public abstract class Throws
            {
                public static Constraint Nothing => new();
                public static Constraint TypeOf<T>() => new();
            }
        }
        namespace NUnit.Framework.Constraints
        {
            public interface IResolveConstraint { }
            public class Constraint : IResolveConstraint
            {
                public ConstraintExpression And => new();
                public Constraint Within(object amount) => this;
                public static Constraint operator &(Constraint left, Constraint right) => left;
            }
            public class ConstraintExpression : IResolveConstraint
            {
                public Constraint Null => new();
                public Constraint Empty => new();
                public Constraint EqualTo(object? expected) => new();
            }
        }
        namespace Microsoft.VisualStudio.TestTools.UnitTesting
        {
            public sealed class Assert
            {
                public static void AreEqual<T>(T expected, T actual, string? message = null) { }
                public static void IsTrue(bool condition) { }
                public static void IsNotNull(object? value) { }
                public static void IsInstanceOfType(object? value, Type type) { }
                public static T ThrowsException<T>(Action action) where T : Exception => default!;
                public static void HasCount(int expected, object items) { }
                public static void Inconclusive() { }
            }
            public sealed class StringAssert { public static void StartsWith(string value, string start) { } }
        }
        namespace Moq
        {
            public class Mock<T>
            {
                public T Object => default!;
                public void Setup(Expression<Action<T>> call) { }
                public void Verify(Expression<Action<T>> call) { }
                public void Verify() { }
                public void VerifyAll() { }
                public void VerifyNoOtherCalls() { }
                public void Verifiable() { }
            }
        }
        namespace NSubstitute
        {
            public static class SubstituteExtensions
            {
                public static T Received<T>(this T substitute) => substitute;
                public static T DidNotReceive<T>(this T substitute) => substitute;
                public static void ClearReceivedCalls<T>(this T substitute) { }
            }
            public static class Received { public static void InOrder(Action calls) { } }
        }
        namespace FakeItEasy
        {
            public static class A { public static Configuration.ICall CallTo(Expression<Action> call) => default!; }
        }
        namespace FakeItEasy.Configuration
        {
            public interface ICall { void MustHaveHappened(); void MustHaveHappenedOnceExactly(); void MustNotHaveHappened(); }
        }
        namespace VerifyXunit { public static class Verifier { public static Task Verify(object? target) => Task.CompletedTask; } }
        namespace Snapshooter.Xunit { public static class Snapshot { public static void Match(object result) { } } }
        """;
}
