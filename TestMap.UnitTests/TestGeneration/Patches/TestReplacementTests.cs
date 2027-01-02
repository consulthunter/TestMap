using TestMap.Generation;
using TestMap.Generation.Editing;
using TestMap.Generation.Execution;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Generation;

namespace TestMap.UnitTests.TestGeneration.Patches;

/// <summary>A changed test takes the place of the old one, and not one other letter of the file changes.</summary>
[Trait("Category", "Unit")]
public sealed class TestReplacementTests : IDisposable
{
    private const string Before = """
                                  // A file with a style of its own.
                                  using Xunit;

                                  namespace App.Tests
                                  {
                                      public class ProgramTests
                                      {
                                          private int  _odd =  1 ;

                                          /// <summary>Says something.</summary>
                                          [Fact]
                                          public void Old()
                                          {
                                              Assert.Equal(1,_odd);
                                          }

                                          [Theory, InlineData(1)]
                                          public void Old(int x) { Assert.Equal(x, _odd); }
                                      }
                                  }

                                  """;

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("testmap-replace-");

    public void Dispose()
    {
        _folder.Delete(true);
    }

    [Fact]
    public void TheRestOfTheFile_StaysAsItIs()
    {
        var after = Replace(Before, new BasicExtensionPatch
        {
            TestMethod = "[Fact]\npublic void Old()\n{\n    Assert.Equal(1, One());\n}",
            HelperMethodsToAdd = ["private static int One()\n{\n    return 1;\n}"],
            UsingsToAdd = ["System.Linq", "using Xunit;"]
        });

        var expected = Before
            .Replace("using Xunit;", "using Xunit;\nusing System.Linq;")
            .Replace("            Assert.Equal(1,_odd);\n        }",
                "            Assert.Equal(1, One());\n        }\n\n" +
                "        private static int One()\n        {\n            return 1;\n        }");
        Assert.Equal(expected, after);
    }

    /// <summary>The text of a string isn't code, so it isn't indented.</summary>
    [Fact]
    public void AStringOverSeveralLines_KeepsItsText()
    {
        var after = Replace(Before, new BasicExtensionPatch
        {
            TestMethod = "[Fact]\npublic void Old()\n{\n    var text = @\"a\n  b\nc\";\n    Assert.NotNull(text);\n}"
        });

        Assert.Contains("            var text = @\"a\n  b\nc\";\n            Assert.NotNull(text);\n", after);
    }

    [Fact]
    public void AnOwnComment_TakesThePlaceOfTheOldOne()
    {
        var after = Replace(Before, new BasicExtensionPatch
        {
            TestMethod = "/// <summary>Says another thing.</summary>\n[Fact]\npublic void Old() { }"
        });

        Assert.Contains("        /// <summary>Says another thing.</summary>\n        [Fact]\n        public void Old() { }\n", after);
        Assert.DoesNotContain("Says something.", after);
    }

    /// <summary>Both tests are called the same, and the one that was chosen starts at this line.</summary>
    [Fact]
    public void OfTwoOverloads_TheChosenOneIsReplaced()
    {
        var line = Before.Split('\n').ToList().FindIndex(x => x.Contains("[Theory"));

        var after = Replace(Before, new BasicExtensionPatch
        {
            TestMethod = "[Theory, InlineData(2)]\npublic void Old(int x) { Assert.True(x > 0); }"
        }, line);

        Assert.Equal(
            Before.Replace("[Theory, InlineData(1)]\n        public void Old(int x) { Assert.Equal(x, _odd); }",
                "[Theory, InlineData(2)]\n        public void Old(int x) { Assert.True(x > 0); }"),
            after);
    }

    [Fact]
    public void WindowsLineEndsAndTheMark_Stay()
    {
        var file = Path.Combine(_folder.FullName, "tests", "ProgramTests.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Before.Replace("\n", "\r\n"), new System.Text.UTF8Encoding(true));

        var replaced = TestReplacement.Apply(Candidate(null), "Old", new BasicExtensionPatch
        {
            TestMethod = "[Fact]\npublic void Old()\n{\n    Assert.True(true);\n}"
        });

        Assert.Null(replaced.Problem);
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(file).Take(3));
        var text = File.ReadAllText(file);
        Assert.Equal(text.Count(x => x == '\n'), text.Split("\r\n").Length - 1);
    }

    [Theory]
    [InlineData("public void New() { }", "", "", "RenamedTest")]
    [InlineData("public void Old() { } public void B() { }", "", "", "MalformedTestMethod")]
    [InlineData("public void Old() { Assert.True( }", "", "", "MalformedTestMethod")]
    [InlineData("I can't do that.", "", "", "MalformedTestMethod")]
    [InlineData("public void Old() { }", "int _odd;", "", "DuplicateHelper")]
    [InlineData("public void Old() { }", "return 1;", "", "MalformedHelper")]
    [InlineData("public void Old() { }", "", "System; class X { }", "MalformedUsing")]
    public async Task WhatDoesNotFit_LeavesTheFileAlone_AndSaysWhy(string test, string helper, string use, string outcome)
    {
        var file = Write(Before);
        var answer = System.Text.Json.JsonSerializer.Serialize(new
        {
            testMethod = test, testMethodName = "Old",
            helperMethodsToAdd = helper.Length > 0 ? new[] { helper } : [],
            usingsToAdd = use.Length > 0 ? new[] { use } : []
        });

        var result = await new ReplaceTestActionExecutor().ExecuteAsync(Candidate(null), $"```json\n{answer}\n```", "Old");

        Assert.Equal((false, outcome), (result.Success, result.PatchApplicationOutcome));
        Assert.NotEmpty(result.ErrorMessage!);
        Assert.Equal(Before, File.ReadAllText(file));
    }

    /// <summary>Some models give back only the method.</summary>
    [Fact]
    public async Task ABareMethod_IsAnAnswerToo()
    {
        var file = Write(Before);

        var result = await new ReplaceTestActionExecutor().ExecuteAsync(Candidate(null), "[Fact] public void Old() { }", "Old");

        Assert.Equal((true, "Success", file), (result.Success, result.PatchApplicationOutcome, result.AppliedFilePath));
        Assert.Contains("        [Fact] public void Old() { }\n", File.ReadAllText(file));
        Assert.Equal(TestActionExecutorMode.ReplaceTest, new ReplaceTestActionExecutor().Mode);
    }

    private string Replace(string before, BasicExtensionPatch patch, int? line = null)
    {
        var file = Write(before);
        var replaced = TestReplacement.Apply(Candidate(line), "Old", patch);
        Assert.Null(replaced.Problem);
        return File.ReadAllText(file);
    }

    private string Write(string text)
    {
        var file = Path.Combine(_folder.FullName, "tests", "ProgramTests.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    private CandidateMethodContext Candidate(int? line)
    {
        return TestCandidate.In(_folder.FullName, line: line);
    }
}
