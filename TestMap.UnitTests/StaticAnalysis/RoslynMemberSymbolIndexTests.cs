using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Services.StaticAnalysis;
using Location = TestMap.Models.Code.Location;

namespace TestMap.UnitTests.StaticAnalysis;

/// <summary>
/// Overload resolution in <see cref="RoslynMemberSymbolIndex.TryResolve"/>. Pilot V9 found that a
/// zstring test calling Append(string) and Append(char, int) was mapped to Append(bool) and
/// Append(bool, StandardFormat): the persisted start line includes the [MethodImpl] attribute line,
/// so the path+line lookup missed, and the name + parameter-count fallback picked the overload with
/// the highest member id.
/// </summary>
public sealed class RoslynMemberSymbolIndexTests
{
    private const string BuilderPath = "src/Source/Builder.cs";
    private const string FormatPath = "src/Source/Builder.Format.cs";

    private const string BuilderSource = """
                                         using System.Runtime.CompilerServices;
                                         namespace Source;
                                         public partial class Builder
                                         {
                                             [MethodImpl(MethodImplOptions.AggressiveInlining)]
                                             public void Append(string value) { }

                                             [MethodImpl(MethodImplOptions.AggressiveInlining)]
                                             public void Append(char value, int repeatCount) { }
                                         }
                                         """;

    private const string FormatSource = """
                                        using System.Runtime.CompilerServices;
                                        namespace Source;
                                        public struct Format { }
                                        public partial class Builder
                                        {
                                            [MethodImpl(MethodImplOptions.AggressiveInlining)]
                                            public void Append(bool value) { }

                                            [MethodImpl(MethodImplOptions.AggressiveInlining)]
                                            public void Append(bool value, Format format) { }
                                        }
                                        """;

    private const string TestSource = """
                                      namespace Source.Tests;
                                      public class BuilderTests
                                      {
                                          public void AppendCharRepeat()
                                          {
                                              var builder = new Source.Builder();
                                              builder.Append("foo");
                                              builder.Append('x', 10);
                                          }
                                      }
                                      """;

    [Fact]
    [Trait("Category", "Unit")]
    public void TryResolve_AttributedOverloadsWithSameArity_ResolvesCalledOverload()
    {
        var (compilation, index) = CreateIndex(withSignatures: true);

        var resolved = ResolveTestInvocations(compilation, index);

        Assert.Equal(
            [
                "M:Source.Builder.Append(System.String)",
                "M:Source.Builder.Append(System.Char,System.Int32)"
            ],
            resolved.Select(row => row?.Signature));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void TryResolve_SignatureMatchesSeveralVersions_PrefersNewestRow()
    {
        var (compilation, index) = CreateIndex(withSignatures: true, attemptVersionOf: "M:Source.Builder.Append(System.String)");

        var resolved = ResolveTestInvocations(compilation, index);

        Assert.Equal(1000, resolved[0]!.MemberId);
        Assert.Equal("M:Source.Builder.Append(System.Char,System.Int32)", resolved[1]!.Signature);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void TryResolve_RowsWithoutDocumentationIds_KeepNameAndArityFallback()
    {
        var (compilation, index) = CreateIndex(withSignatures: false);

        var resolved = ResolveTestInvocations(compilation, index);

        Assert.All(resolved, row => Assert.NotNull(row));
        Assert.All(resolved, row => Assert.Equal("Append", row!.Name));
    }

    /// <summary>
    /// Pilot V10: gridify calls <c>AddMap(string, Expression)</c> through
    /// <c>IGridifyMapper&lt;T&gt;</c>, and dispatch expansion returned the implementation of every
    /// same-named interface overload instead of the one that was called.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void ResolveCandidateTargets_InterfaceCall_ExpandsOnlyTheCalledOverload()
    {
        const string source = """
                              using System;
                              namespace Source;
                              public interface IMapper<T>
                              {
                                  IMapper<T> AddMap(string name, Func<T, object> selector);
                                  IMapper<T> AddMap(string name, Func<T, int, object> selector);
                                  IMapper<T> AddMap(string name);
                              }
                              public class Mapper<T> : IMapper<T>
                              {
                                  public IMapper<T> AddMap(string name, Func<T, object> selector) => this;
                                  public IMapper<T> AddMap(string name, Func<T, int, object> selector) => this;
                                  public IMapper<T> AddMap(string name) => this;
                              }
                              """;
        const string test = """
                            namespace Source.Tests;
                            public class Item { public int Id { get; set; } }
                            public class MapperTests
                            {
                                public void AddMap_ThroughInterface()
                                {
                                    Source.IMapper<Item> mapper = new Source.Mapper<Item>();
                                    mapper.AddMap("id", x => x.Id);
                                }
                            }
                            """;
        var sourceTree = CSharpSyntaxTree.ParseText(source, path: "src/Source/Mapper.cs");
        var testTree = CSharpSyntaxTree.ParseText(test, path: "tests/Source.Tests/MapperTests.cs");
        var compilation = CSharpCompilation.Create(
            "Source",
            [sourceTree, testTree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var sourceModel = compilation.GetSemanticModel(sourceTree);
        var id = 1;
        var rows = sourceTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Select(method => CreateRow(
                id++,
                method,
                sourceTree.FilePath,
                method.GetLocation().GetLineSpan(),
                sourceModel.GetDeclaredSymbol(method)!.GetDocumentationCommentId()!))
            .ToList();
        var index = new RoslynMemberSymbolIndex(rows);
        var testModel = compilation.GetSemanticModel(testTree);
        var call = testTree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var symbol = Assert.IsAssignableFrom<IMethodSymbol>(testModel.GetSymbolInfo(call).Symbol);

        var targets = index.ResolveCandidateTargets(symbol, compilation)
            .Select(target => target.GetDocumentationCommentId())
            .ToList();

        Assert.Equal(
            [
                "M:Source.IMapper`1.AddMap(System.String,System.Func{`0,System.Object})",
                "M:Source.Mapper`1.AddMap(System.String,System.Func{`0,System.Object})"
            ],
            targets);
    }

    private static List<RoslynMemberSymbolRow?> ResolveTestInvocations(
        CSharpCompilation compilation,
        RoslynMemberSymbolIndex index)
    {
        var testTree = compilation.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("BuilderTests.cs"));
        var model = compilation.GetSemanticModel(testTree);
        return testTree.GetRoot()
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Select(invocation => model.GetSymbolInfo(invocation).Symbol)
            .Select(symbol => index.TryResolve(Assert.IsAssignableFrom<IMethodSymbol>(symbol)))
            .ToList();
    }

    private static (CSharpCompilation Compilation, RoslynMemberSymbolIndex Index) CreateIndex(
        bool withSignatures,
        string? attemptVersionOf = null)
    {
        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(BuilderSource, path: BuilderPath),
            CSharpSyntaxTree.ParseText(FormatSource, path: FormatPath),
            CSharpSyntaxTree.ParseText(TestSource, path: "tests/Source.Tests/BuilderTests.cs")
        };
        var compilation = CSharpCompilation.Create(
            "Source",
            trees,
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var rows = new List<RoslynMemberSymbolRow>();
        var id = 1;
        foreach (var tree in trees.Take(2))
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                var symbol = model.GetDeclaredSymbol(method)!;
                var signature = symbol.GetDocumentationCommentId()!;
                // Same span rule as AnalyzeProjectService.CreateLocation: the attribute line.
                var span = method.GetLocation().GetLineSpan();
                rows.Add(CreateRow(id++, method, tree.FilePath, span, withSignatures ? signature : ""));
                if (signature == attemptVersionOf)
                    rows.Add(CreateRow(1000, method, tree.FilePath, span, signature));
            }
        }

        return (compilation, new RoslynMemberSymbolIndex(rows));
    }

    private static RoslynMemberSymbolRow CreateRow(
        int id,
        MethodDeclarationSyntax method,
        string filePath,
        FileLinePositionSpan span,
        string signature)
    {
        return new RoslynMemberSymbolRow(
            id,
            method.Identifier.Text,
            "method",
            method.ToString(),
            ["public"],
            false,
            false,
            $"hash-{id}",
            "Builder",
            "Source",
            false,
            "class",
            filePath,
            "src/Source/Source.csproj",
            false,
            new Location(span.StartLinePosition.Line, span.StartLinePosition.Character,
                span.EndLinePosition.Line, span.EndLinePosition.Character),
            signature);
    }
}
