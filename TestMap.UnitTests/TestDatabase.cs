namespace TestMap.UnitTests;

internal static class TestDatabase
{
    /// <summary>
    /// For tests that aren't about links: a row can name another one that the test doesn't make. The links have their own
    /// tests, in <see cref="Persistence.LayoutLinkTests"/>.
    /// </summary>
    public const string WithoutParents = "Data Source=:memory:;Foreign Keys=False";
}
