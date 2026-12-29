using Microsoft.CodeAnalysis;
using TestMap.Services.TestGeneration.Context;

namespace TestMap.UnitTests.TestGeneration;

public sealed class ConstructorSignatureServiceTests
{
    private const string Source = """
        namespace Demo;

        public interface IClock { }

        public enum Mode { Slow, Fast }

        public sealed record Money(decimal Amount, string Currency = "EUR");

        public abstract class Shape { protected Shape(int sides) { } }

        public sealed class Sealed { private Sealed() { } }

        public sealed class Options { public required string Name { get; init; } }

        public sealed class OrderService
        {
            private OrderService(string secret) { }
            internal OrderService(IClock clock, Options? options = null) { }
            public OrderService(IClock clock) { }

            public static OrderService Create(IClock clock) => new(clock);
            private static OrderService Hidden() => new("x");

            public int Submit(Money price, List<Shape> shapes, Sealed[] parts, Mode mode, string note, System.DateTime at)
            {
                return 0;
            }

            public int Submit(int count)
            {
                return count;
            }

            public static int Count(int count)
            {
                return count;
            }
        }

        public static class Helpers
        {
            public static int Of(Money money)
            {
                return 0;
            }
        }
        """;

    [Fact]
    [Trait("Category", "Unit")]
    public async Task DescribeAsync_ListsTheRealSignaturesOfTheTypesATestNeeds()
    {
        var text = await DescribeAsync("Submit", "public int Submit(Money price");

        Assert.Equal(
            """
            OrderService (class):
            - public OrderService(IClock clock)
            - internal OrderService(IClock clock, Options? options = null)
            - public static OrderService Create(IClock clock)
            Money (record):
            - public Money(decimal Amount, string Currency = "EUR")
            Shape (abstract class):
            - protected Shape(int sides)
            Sealed (class): every constructor is private
            IClock (interface): has no constructor
            Options (class):
            - public Options()
            - required members: Name
            """.ReplaceLineEndings(),
            text);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task DescribeAsync_FindsTheOverloadByItsLines()
    {
        var text = await DescribeAsync("Submit", "public int Submit(int count)");

        Assert.DoesNotContain("Money", text);
        Assert.Contains("- public OrderService(IClock clock)", text);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task DescribeAsync_StaticMethod_LeavesItsOwnTypeOut()
    {
        Assert.Equal(
            $"Money (record):{Environment.NewLine}- public Money(decimal Amount, string Currency = \"EUR\")",
            await DescribeAsync("Of", "public static int Of(Money money)"));
        Assert.StartsWith("None listed:", await DescribeAsync("Count", "public static int Count(int count)"));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("public class Order { public Order(int id, [FromServices] IClock clock) { } }",
        "Order (class):|- public Order(int id, IClock clock)")]
    [InlineData("public class Order { }", "Order (class):|- public Order()")]
    [InlineData("public class Order(IClock clock) { }", "Order (class):|- public Order(IClock clock)")]
    [InlineData("public readonly record struct Order(int Id);", "Order (record struct):|- public Order(int Id)")]
    [InlineData("public class Order { private Order() { } }", "Order (class): every constructor is private")]
    [InlineData("public partial class Order { }", "Order (class): no constructor in this part of the type")]
    [InlineData("public interface IOrder { }", "IOrder (interface): has no constructor")]
    [InlineData("", "None listed: the type's source couldn't be read.")]
    public async Task DescribeAsync_ProjectNotLoaded_ReadsTheSourceOfTheType(string type, string expected)
    {
        var text = await new ConstructorSignatureService().DescribeAsync(
            null, "Submit", 0, 0, "public int Submit(int count) { return count; }", type);

        Assert.Equal(expected.Split('|'), text.Split(Environment.NewLine));
    }

    private static async Task<string> DescribeAsync(string methodName, string declaration)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Demo", LanguageNames.CSharp)
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        var document = project.AddDocument("Demo.cs", "using System.Collections.Generic;\n#nullable enable\n" + Source);
        var text = await document.GetTextAsync();
        var line = text.Lines.Single(x => x.ToString().Contains(declaration, StringComparison.Ordinal)).LineNumber;

        return await new ConstructorSignatureService().DescribeAsync(
            document, methodName, line, line + 3, string.Empty, string.Empty);
    }
}
