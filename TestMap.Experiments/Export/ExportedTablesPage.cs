using System.Text;

namespace TestMap.Experiments.Export;

/// <summary>
/// Writes Docs/reference/tables.md from <see cref="ExportedTables"/>. A unit test fails when the page in the repository is
/// another one, and writes it when TESTMAP_UPDATE_DOCS is set to 1.
/// </summary>
public static class ExportedTablesPage
{
    public const string FilePath = "Docs/reference/tables.md";

    private const string Intro = """
                                 # Exported tables

                                 `testmap export tables` writes a study as plain files, to calculate with it in Python, R or a spreadsheet:

                                 ```text
                                 testmap export tables --config <the study's config> --output <a new folder>
                                 ```

                                 This page is written from the code. Don't edit it. Change the text in `ExportedTables`, then run the unit tests
                                 with `TESTMAP_UPDATE_DOCS=1`, which writes it again.

                                 **Don't publish the folder.** It has the code of the repositories, prompts, answers and logs, and a log can hold a key.

                                 ## What is in it

                                 | | |
                                 |---|---|
                                 | `export.json` | the version, the repositories, and each file with its number of rows, its checksum and the types of its columns |
                                 | `tables/` | a file for each table on this page, with the rows of all repositories |
                                 | `results/` | the result files of the experiments, and `project-validation.csv` ([what their numbers mean](../components/measurements.md)) |
                                 | `files/` | the folders of the agents' attempts, and the logs of the runs that measured an attempt |

                                 It takes every `analysis.db` in the output folder of the config. Nothing is changed there. While an experiment is going, or
                                 after it was stopped, the command refuses. With `--unfinished` it exports what is there so far.

                                 ## How to read it

                                 - **The files are CSV** in UTF-8, with a header. A cell can have several lines, and is then in quotes.
                                 - **`repository`** is the first column of every table: owner, name and commit, as in `owner/name@commit`. **An id is
                                   only unique together with it.**
                                 - **An empty cell** means that the value isn't known or has no meaning, never 0. In a column that is always known it
                                   is a text without characters, and the type says so.
                                 - **Yes and no** are 1 and 0. Times are in UTC.
                                 - **Paths** start at the top of the repository. Those to logs and folders start at the top of the export.

                                 The same numbers come out of these tables as out of the databases: `Analysis/` reads an exported folder wherever it
                                 reads databases or result files, and refuses a version that it doesn't know.
                                 """;

    private const string Versioning = """
                                      ## Version

                                      `export.json` has the version in `version`. It goes up when a table or a column goes, gets another name or type, or means
                                      something else. A new table or column doesn't change it, so don't rely on the order of the columns. The result files
                                      have a version of their own, `results_schema_version`.
                                      """;

    public static string Write()
    {
        var page = new StringBuilder();
        page.Append(Intro).Append("\n\n").Append(Versioning).Append($"\n\nThis is version {ExportedTables.Version}.\n\n## Tables\n\n");
        page.AppendJoin(", ", ExportedTables.All.Select(x => $"[{x.Name}](#{x.Name})")).Append('\n');
        foreach (var table in ExportedTables.All)
        {
            page.Append($"\n### {table.Name}\n\n{table.Text}\n\n| Column | Type | What it says |\n|---|---|---|\n");
            foreach (var column in table.Columns)
            {
                var type = ExportedColumnTypes.Of(table, column);
                page.Append($"| `{column.Name}` | {(type.Name == "boolean" ? "yes or no" : type.Name)}")
                    .Append($"{(type.CanBeUnknown ? "" : ", always known")} | {column.Text} |\n");
            }
        }

        page.Append("""

                    ## What isn't exported

                    The [database](database.md) has more. A new table or column of it has to be added to this page or to this list, or a test
                    fails.

                    | | Why not |
                    |---|---|

                    """);
        foreach (var (table, reason) in ExportedTables.LeftOut) page.Append($"| `{table}` | {reason} |\n");
        foreach (var table in ExportedTables.All)
        foreach (var group in (table.LeftOut ?? new Dictionary<string, string>()).GroupBy(x => x.Value))
            page.Append($"| `{table.Name}`: ").AppendJoin(", ", group.Select(x => $"`{x.Key}`")).Append($" | {group.Key} |\n");
        return page.ToString().Replace("\r\n", "\n");
    }
}
