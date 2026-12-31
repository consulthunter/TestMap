using N;
using Xunit;

namespace N.Tests;

public sealed class OnePrice : IPrice
{
    public decimal Of(int amount) => amount * 10m;
}

public abstract class WidgetTestBase
{
    protected static Widget WithNames(params string[] names)
    {
        var widget = new Widget(new OnePrice());
        widget.Add(names);
        return widget;
    }

    protected static void HasCount(int expected, Widget widget)
    {
        Assert.Equal(expected, widget.Count);
    }
}

public sealed class WidgetTests : WidgetTestBase
{
    [Fact]
    public void Add_TrimsTheName()
    {
        var widget = new Widget(new OnePrice());

        widget.Add(" a ");

        Assert.Equal("a", widget.Read(x => x[0]));
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(50, 10)]
    public void Total_TakesTheDiscountOff(int discount, int expected)
    {
        Assert.Equal(expected, WithNames("a", "b").Total(discount));
    }

    [Fact]
    public void Total_WithAWrongDiscount_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WithNames("a").Total(101));
    }

    [Fact]
    public void Dispose_ClosesIt()
    {
        var widget = WithNames("a");
        widget.Dispose();
        if (widget.Count > 0) Assert.True(widget.IsClosed);
        HasCount(1, widget);
    }

    [Fact]
    public async Task WithoutAnAssertion()
    {
        await Task.Delay(1);
        Thread.Sleep(1);
        WithNames("a", "b");
    }
}
