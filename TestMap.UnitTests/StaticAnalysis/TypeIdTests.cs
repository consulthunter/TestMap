using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Services.StaticAnalysis;

namespace TestMap.UnitTests.StaticAnalysis;

public sealed class TypeIdTests
{
    private const string Code = """
        class Root { enum Kind { A } }
        namespace Shop . Sales
        {
            namespace @event { record struct Point<T1, T2>(T1 X, T2 Y); }
            class Order<T> { interface IPart { } class Line<TValue> { public void Target() { } } }
            class Order { record Line; class @class { } }
        }
        """;

    /// <summary>The id that is read from the text alone is the one that the compiler gives.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Of_EveryKindOfType_IsTheIdOfTheCompiler()
    {
        var tree = CSharpSyntaxTree.ParseText(Code);
        var model = CSharpCompilation.Create("x", [tree]).GetSemanticModel(tree);
        var types = tree.GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>().ToList();

        Assert.Equal(9, types.Count);
        Assert.Equal(types.Select(x => model.GetDeclaredSymbol(x)!.GetDocumentationCommentId()), types.Select(TypeId.Of));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("T:Shop.Order`1.Line`2", "Shop.Order.Line", "Shop.Order`1.Line`2")]
    [InlineData("T:Root", "Root", "Root")]
    [InlineData("", "Shop.Line", "Shop.Line")]
    public void FullName_HasTheOuterTypes(string id, string name, string metadataName)
    {
        Assert.Equal(name, TypeId.FullName(id, "Shop", "Line"));
        Assert.Equal(metadataName, TypeId.MetadataName(id, "Shop", "Line"));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("T:Shop.Sales.Order", 5)]
    [InlineData("T:Shop.Sales.Order`1", 4)]
    [InlineData("T:Moved.Order", 4)]
    [InlineData("", 4)]
    public void Find_TypesThatShareAName_TakesTheOneWithTheId(string id, int line)
    {
        var found = TypeId.Find<ClassDeclarationSyntax>(CSharpSyntaxTree.ParseText(Code).GetRoot(), id, "Order");

        Assert.Equal(line, found!.GetLocation().GetLineSpan().StartLinePosition.Line);
    }
}
