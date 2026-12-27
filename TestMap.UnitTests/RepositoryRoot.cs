namespace TestMap.UnitTests;

/// <summary>Finds the checkout the tests were built in, for tests that read a file of the repository.</summary>
internal static class RepositoryRoot
{
    public static string Path { get; } = Find();

    private static string Find()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(System.IO.Path.Combine(directory.FullName, "TestMap.slnx")))
            directory = directory.Parent;
        return directory?.FullName
               ?? throw new InvalidOperationException("TestMap.slnx isn't above the folder of the tests.");
    }
}
