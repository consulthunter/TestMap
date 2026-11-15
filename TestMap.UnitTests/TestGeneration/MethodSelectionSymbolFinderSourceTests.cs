using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.UnitTests.TestGeneration;

/// <summary>
/// The SymbolFinder fallback in <see cref="MethodSelectionService"/> resolves the candidate's
/// declaration before finding references to it. The V9 overload check found it took the first
/// same-named declaration in the file: zstring declares the Utf16 and Utf8 builders' AppendJoin
/// overloads in one file, so a test of the Utf16 builder became the existing test of a Utf8
/// overload that it never executes (baseline coverage 0).
/// </summary>
public sealed class MethodSelectionSymbolFinderSourceTests
{
    private const string Source = """
                                  using System;
                                  using System.Collections.Generic;
                                  namespace Source;
                                  public partial struct Utf16Builder
                                  {
                                      public void AppendJoin<T>(string separator, IEnumerable<T> values) { }
                                      public void AppendJoin<T>(string separator, ReadOnlySpan<T> values) { }
                                  }
                                  public partial struct Utf8Builder
                                  {
                                      public void AppendJoin<T>(string separator, IEnumerable<T> values) { }
                                      public void AppendJoin<T>(string separator, ReadOnlySpan<T> values) { }
                                  }
                                  """;

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("M:Source.Utf8Builder.AppendJoin``1(System.String,System.ReadOnlySpan{``0})")]
    [InlineData("M:Source.Utf16Builder.AppendJoin``1(System.String,System.Collections.Generic.IEnumerable{``0})")]
    [InlineData("M:Source.Utf8Builder.AppendJoin``1(System.String,System.Collections.Generic.IEnumerable{``0})")]
    public async Task FindSourceMemberSymbolAsync_WithDocumentationId_ResolvesThatOverload(string documentationId)
    {
        var symbol = await MethodSelectionService.FindSourceMemberSymbolAsync(
            CreateDocument(), "AppendJoin", documentationId, CancellationToken.None);

        Assert.NotNull(symbol);
        Assert.Equal(documentationId, symbol.GetDocumentationCommentId());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task FindSourceMemberSymbolAsync_UnknownDocumentationId_ReturnsNull()
    {
        var symbol = await MethodSelectionService.FindSourceMemberSymbolAsync(
            CreateDocument(), "AppendJoin", "M:Source.Utf8Builder.AppendJoin(System.Char)", CancellationToken.None);

        Assert.Null(symbol);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task FindSourceMemberSymbolAsync_WithoutDocumentationId_KeepsFirstDeclaration()
    {
        var symbol = await MethodSelectionService.FindSourceMemberSymbolAsync(
            CreateDocument(), "AppendJoin", "", CancellationToken.None);

        Assert.Equal("Utf16Builder", symbol?.ContainingType.Name);
    }

    private static Document CreateDocument()
    {
        var workspace = new AdhocWorkspace();
        var project = workspace.AddProject(ProjectInfo.Create(
                ProjectId.CreateNewId(),
                VersionStamp.Create(),
                "Source",
                "Source",
                LanguageNames.CSharp)
            .WithMetadataReferences([MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]));
        return workspace.AddDocument(project.Id, "Builder.AppendJoin.cs", SourceText.From(Source));
    }
}
