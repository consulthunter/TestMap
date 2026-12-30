using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef;

namespace TestMap.IntegrationTests.Persistence;

/// <summary>
/// Integration tests that verify the EF Core migrations against a real file-based
/// SQLite database. Each test creates a unique temp file and deletes it on completion.
/// These tests are the acceptance criteria for "migrations as source of truth":
/// <c>MigrateAsync</c> on a blank database must produce a correct, complete schema.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Execution", "LocalOnly")]
public sealed class MigrationSchemaTests
{
    /// <summary>
    /// A new database has exactly the tables of the model, so a table that is taken out of the code can't stay
    /// behind in the migrations.
    /// </summary>
    [Fact]
    public async Task MigrateAsync_OnBlankDatabase_CreatesTheTablesOfTheModel()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            var expected = db.Model.GetEntityTypes().Select(x => x.GetTableName()!).Distinct();
            Assert.Equal(
                expected.Order(StringComparer.Ordinal),
                (await GetTableNamesAsync(db)).Where(x => !x.StartsWith("__EF")).Order(StringComparer.Ordinal));
            Assert.False(db.Database.HasPendingModelChanges());
        });
    }

    /// <summary>
    /// Running MigrateAsync a second time on an already-migrated database does not throw.
    /// </summary>
    [Fact]
    public async Task MigrateAsync_CalledTwice_IsIdempotent()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();
            var ex = await Record.ExceptionAsync(() => db.Database.MigrateAsync());

            Assert.Null(ex);
        });
    }

    [Fact]
    public async Task MigrateAsync_CreatesCoverageIntegrityColumnsAndIndexes()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            var reportColumns = await GetColumnNamesAsync(db, "coverage_reports");
            var objectColumns = await GetColumnNamesAsync(db, "object_coverages");
            var memberColumns = await GetColumnNamesAsync(db, "member_coverages");

            Assert.Contains("run_id", reportColumns);
            Assert.Contains("collection_status", reportColumns);
            Assert.Contains("measurement_policy_version", reportColumns);
            Assert.Contains("raw_member_count", reportColumns);
            Assert.Contains("source_ordinal", objectColumns);
            Assert.Contains("attribution_status", objectColumns);
            Assert.Contains("line_counts_available", objectColumns);
            Assert.Contains("object_coverage_id", memberColumns);
            Assert.Contains("signature", memberColumns);
            Assert.Contains("branch_counts_available", memberColumns);

            var indexes = await GetIndexNamesAsync(db);
            Assert.Contains("IX_coverage_reports_run_id", indexes);
            Assert.Contains("IX_object_coverages_coverage_report_id_source_ordinal", indexes);
            Assert.Contains("IX_member_coverages_object_coverage_id_source_ordinal", indexes);
        });
    }

    /// <summary>What is looked up for each method or report has an index, and SQLite uses it.</summary>
    [Theory]
    [InlineData("invocations", "member_id = 1", "IX_invocations_member_id")]
    [InlineData("invocations", "invoked_member_id = 1", "IX_invocations_invoked_member_id_member_id")]
    [InlineData("member_coverages", "member_id = 1", "IX_member_coverages_member_id_coverage_report_id")]
    [InlineData("member_coverages", "coverage_report_id = 1", "IX_member_coverages_coverage_report_id")]
    [InlineData("mutants", "member_id = 1", "IX_mutants_member_id")]
    [InlineData("mutant_results", "mutant_id = 1", "IX_mutant_results_mutant_id_mutation_testing_report_id")]
    [InlineData("mutant_results", "mutation_testing_report_id = 1", "IX_mutant_results_mutation_testing_report_id")]
    [InlineData("mutant_tests", "test_member_id = 1", "IX_mutant_tests_test_member_id")]
    [InlineData("coverage_gaps", "member_coverage_id = 1", "IX_coverage_gaps_member_coverage_id_line_number_gap_kind")]
    [InlineData("test_results", "method_id = 1", "IX_test_results_method_id_test_run_id")]
    [InlineData("members", "name = 'A'", "IX_members_name")]
    [InlineData("objects", "file_id = 1", "IX_objects_file_id")]
    [InlineData("files", "csharp_project_id = 1", "IX_files_csharp_project_id")]
    [InlineData("candidate_inventory", "selection_strategy = 'A'", "IX_candidate_inventory_selection_strategy_")]
    [InlineData("source_test_mappings", "source_member_id = 1", "IX_source_test_mappings_source_member_id_")]
    [InlineData("source_test_mapping_trace_steps", "source_test_mapping_id = 1", "IX_source_test_mapping_trace_steps_source_test_mapping_id_step_index")]
    [InlineData("test_smells", "member_id = 1", "IX_test_smells_member_id_")]
    [InlineData("tool_attempts", "experiment_run_id = 1", "IX_tool_attempts_experiment_run_id_tool_id")]
    public async Task MigrateAsync_IndexesWhatIsLookedUp(string table, string condition, string index)
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            var connection = db.Database.GetDbConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"EXPLAIN QUERY PLAN SELECT * FROM {table} WHERE {condition}";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Contains($"USING INDEX {index}", reader.GetString(3));
        });
    }

    /// <summary>An index whose columns are the first ones of a longer index only costs time and space.</summary>
    [Fact]
    public async Task MigrateAsync_HasNoIndexThatALongerOneReplaces()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            foreach (var table in db.Model.GetEntityTypes())
            {
                var indexes = table.GetIndexes().ToList();
                foreach (var index in indexes.Where(x => !x.IsUnique))
                    Assert.DoesNotContain(indexes, other =>
                        other != index && other.Properties.Count > index.Properties.Count &&
                        other.GetFilter() == null &&
                        other.Properties.Take(index.Properties.Count).SequenceEqual(index.Properties));
            }
        });
    }

    [Fact]
    public async Task MigrateAsync_CreatesAnalysisOriginsReportRolesAndCoverageScope()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            var memberColumns = await GetColumnNamesAsync(db, "members");
            Assert.Contains("signature", memberColumns);
            Assert.Contains("origin_kind", memberColumns);
            Assert.Contains("origin_attempt_id", memberColumns);

            Assert.Contains("report_role", await GetColumnNamesAsync(db, "test_runs"));
            Assert.Contains("report_role", await GetColumnNamesAsync(db, "mutation_testing_reports"));

            var coverageColumns = await GetColumnNamesAsync(db, "coverage_reports");
            Assert.Contains("report_role", coverageColumns);
            Assert.Contains("scope_kind", coverageColumns);
            Assert.Contains("source_project_id", coverageColumns);
            Assert.Contains("test_project_id", coverageColumns);
            Assert.Contains("target_framework", coverageColumns);

            Assert.Contains("coverage_before", await GetColumnNamesAsync(db, "generated_test_executions"));
        });
    }

    [Fact]
    public async Task MigrateAsync_CreatesEvaluationTimingColumnsToBothAttemptTables()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            var generationColumns = await GetColumnNamesAsync(db, "generation_attempts");
            var toolColumns = await GetColumnNamesAsync(db, "tool_attempts");

            foreach (var column in new[]
                     {
                         "generation_duration_seconds",
                         "validation_duration_seconds",
                         "total_attempt_duration_seconds"
                     })
            {
                Assert.Contains(column, generationColumns);
                Assert.Contains(column, toolColumns);
            }
        });
    }

    [Fact]
    public async Task MigrateAsync_CreatesToolAttemptLogPathColumns()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            var columns = await GetColumnNamesAsync(db, "tool_attempts");

            Assert.Contains("stdout_log_path", columns);
            Assert.Contains("stderr_log_path", columns);
            Assert.Contains("jsonl_log_path", columns);
        });
    }

    [Fact]
    public async Task MigrateAsync_CreatesGenerationAttemptModifiedFileColumns()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            var columns = await GetColumnNamesAsync(db, "generation_attempts");

            Assert.Contains("modified_file_path", columns);
            Assert.Contains("modified_file_contents", columns);
        });
    }

    [Fact]
    public async Task MigrateAsync_CreatesTokenUsageColumnsAndNullableGenerationTotals()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            var stepColumns = await GetColumnNamesAsync(db, "generation_steps");
            var generationColumns = await GetColumnNamesAsync(db, "generation_attempts");
            var toolColumns = await GetColumnNamesAsync(db, "tool_attempts");

            Assert.Contains("usage_status", stepColumns);
            Assert.Contains("usage_source", stepColumns);
            Assert.Contains("usage_policy_version", stepColumns);
            Assert.Contains("input_tokens", generationColumns);
            Assert.Contains("output_tokens", generationColumns);
            Assert.Contains("usage_status", generationColumns);
            Assert.Contains("usage_source", generationColumns);
            Assert.Contains("usage_policy_version", generationColumns);
            Assert.Contains("usage_status", toolColumns);
            Assert.Contains("usage_policy_version", toolColumns);

            Assert.False(await IsColumnRequiredAsync(db, "generation_steps", "tokens_used"));
            Assert.False(await IsColumnRequiredAsync(db, "generation_attempts", "total_tokens_used"));
        });
    }

    /// <summary>
    /// After migration the database has no pending migrations — the schema is fully up to date.
    /// </summary>
    [Fact]
    public async Task MigrateAsync_LeavesNoPendingMigrations()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            await db.Database.MigrateAsync();

            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();

            Assert.Empty(pending);
        });
    }

    /// <summary>
    /// TestMapDatabaseInitializer.InitializeAsync produces the same result as calling
    /// MigrateAsync directly, including the projects table being present.
    /// </summary>
    [Fact]
    public async Task DatabaseInitializer_InitializeAsync_ProducesCompleteSchema()
    {
        await WithTempDatabaseAsync(async (db, _) =>
        {
            var initializer = new TestMapDatabaseInitializer();
            await initializer.InitializeAsync(db);

            var tables = await GetTableNamesAsync(db);

            Assert.Contains("projects", tables);
            Assert.Contains("candidate_inventory", tables);
            Assert.Contains("generation_attempts", tables);
            Assert.Empty(await db.Projects.ToListAsync());
        });
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static async Task WithTempDatabaseAsync(Func<TestMapDbContext, string, Task> test)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"testmap_migration_{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<TestMapDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            await using var db = new TestMapDbContext(options);
            await test(db, dbPath);
        }
        finally
        {
            // Clear the SQLite connection pool so the file handle is released before deletion.
            SqliteConnection.ClearAllPools();

            if (File.Exists(dbPath)) File.Delete(dbPath);
            var walPath = dbPath + "-wal";
            var shmPath = dbPath + "-shm";
            if (File.Exists(walPath)) File.Delete(walPath);
            if (File.Exists(shmPath)) File.Delete(shmPath);
        }
    }

    private static async Task<IReadOnlyList<string>> GetTableNamesAsync(TestMapDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT name FROM sqlite_master
            WHERE type = 'table'
              AND name NOT LIKE 'sqlite_%'
              AND name != '__EFMigrationsHistory'
            ORDER BY name;
            """;

        var tables = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            tables.Add(reader.GetString(0));

        return tables;
    }

    private static async Task<IReadOnlyList<string>> GetColumnNamesAsync(
        TestMapDbContext db,
        string tableName)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName.Replace("\"", "\"\"")}\");";

        var columns = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            columns.Add(reader.GetString(1));

        return columns;
    }

    private static async Task<IReadOnlyList<string>> GetIndexNamesAsync(TestMapDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' ORDER BY name;";
        var indexes = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) indexes.Add(reader.GetString(0));
        return indexes;
    }

    private static async Task<bool> IsColumnRequiredAsync(
        TestMapDbContext db,
        string tableName,
        string columnName)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName.Replace("\"", "\"\"")}\");";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return reader.GetInt32(3) == 1;
        }

        throw new InvalidOperationException($"Column '{columnName}' was not found in '{tableName}'.");
    }
}
