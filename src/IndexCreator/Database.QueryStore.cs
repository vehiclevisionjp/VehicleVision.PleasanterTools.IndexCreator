using System.Buffers.Binary;
using System.Globalization;

namespace VehicleVision.PleasanterTools.IndexCreator;

public sealed record QueryStoreCandidate(long QueryId, ulong QueryHash, long PlanId, long Executions, double AverageReads, double AverageCpuMilliseconds)
{
    public string Describe() => FormattableString.Invariant(
        $"Query {QueryId}  0x{QueryHash:X16}  plan {PlanId}  executions {Executions}  pages/run {AverageReads:F1}  CPU ms/run {AverageCpuMilliseconds:F2}");

    public string ReviewSql() => string.Create(CultureInfo.InvariantCulture, $"""
        -- {Describe()}
        -- Compare rows, order, reads and CPU with representative parameters.
        -- Apply only in the database where this review was generated.
        /*

        IF NOT EXISTS (SELECT 1 FROM sys.database_query_store_options WHERE actual_state_desc = 'READ_WRITE')
            THROW 51000, 'Query Store must be writable.', 1;
        IF NOT EXISTS (
            SELECT 1 FROM sys.query_store_query q
            JOIN sys.query_store_plan p ON p.query_id = q.query_id
            WHERE q.query_id = {QueryId} AND q.query_hash = 0x{QueryHash:X16} AND p.plan_id = {PlanId})
            THROW 51000, 'The reviewed query or plan has changed.', 1;
        IF EXISTS (SELECT 1 FROM sys.query_store_query_hints WHERE query_id = {QueryId})
            OR EXISTS (SELECT 1 FROM sys.query_store_plan WHERE query_id = {QueryId} AND is_forced_plan = 1)
            THROW 51000, 'An existing hint or forced plan must be reviewed first.', 1;
        EXEC sys.sp_query_store_set_hints @query_id = {QueryId},
            @query_hints = N'OPTION(USE HINT(''DISABLE_OPTIMIZER_ROWGOAL''))';
        */
        -- Rollback: review and run separately for the hint applied above.
        /*
        IF EXISTS (
            SELECT 1 FROM sys.query_store_query q
            JOIN sys.query_store_query_hints h ON h.query_id = q.query_id
            WHERE q.query_id = {QueryId} AND q.query_hash = 0x{QueryHash:X16}
                AND h.query_hint_text = N'OPTION(USE HINT(''DISABLE_OPTIMIZER_ROWGOAL''))')
            EXEC sys.sp_query_store_clear_hints @query_id = {QueryId};
        */
        """);
}

public sealed partial class Database
{
    private async Task<string> ReadQueryStoreState(CancellationToken ct)
    {
        if (config.Dbms != Dbms.SQLServer)
        {
            throw new UserError("Query Store review requires SQL Server 2022 or later, or Azure SQL.");
        }

        await using var support = Command("""
            SELECT CASE WHEN TRY_CONVERT(int, SERVERPROPERTY('ProductMajorVersion')) >= 16
                OR TRY_CONVERT(int, SERVERPROPERTY('EngineEdition')) IN (5, 8) THEN 1 ELSE 0 END;
            """);
        if (await support.ExecuteScalarAsync(ct) is not 1)
        {
            throw new UserError("Query Store review requires SQL Server 2022 or later, or Azure SQL.");
        }

        await using var state = Command("SELECT actual_state_desc FROM sys.database_query_store_options;");
        var mode = await state.ExecuteScalarAsync(ct) as string;
        if (mode is not ("READ_WRITE" or "READ_ONLY"))
        {
            throw new UserError("Query Store is not available for review. Check its current state.");
        }

        return mode;
    }

    public async Task<(string State, IReadOnlyList<QueryStoreCandidate> Candidates)> ReadQueryStore(CancellationToken ct)
    {
        var mode = await ReadQueryStoreState(ct);
        // 同じ計画・区間のメモリと永続化済みの統計を、実行回数で重み付けして集計する。
        await using var command = Command("""
            WITH Runtime AS (
                SELECT TOP (128) p.query_id, p.plan_id,
                    SUM(r.count_executions) AS executions,
                    SUM(r.avg_logical_io_reads * r.count_executions) AS pages,
                    SUM(r.avg_cpu_time * r.count_executions) AS cpu_us
                FROM sys.query_store_runtime_stats AS r
                JOIN sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = r.runtime_stats_interval_id
                JOIN sys.query_store_plan AS p ON p.plan_id = r.plan_id
                WHERE r.execution_type = 0
                    AND i.start_time >= DATEADD(hour, -24, SYSUTCDATETIME())
                    AND NOT EXISTS (SELECT 1 FROM sys.query_store_query_hints AS h WHERE h.query_id = p.query_id)
                    AND NOT EXISTS (
                        SELECT 1 FROM sys.query_store_plan AS f WHERE f.query_id = p.query_id AND f.is_forced_plan = 1)
                GROUP BY p.query_id, p.plan_id
                HAVING SUM(r.count_executions) >= 3
                    AND SUM(r.avg_logical_io_reads * r.count_executions) >= 1000.0 * SUM(r.count_executions)
                ORDER BY pages DESC, p.query_id, p.plan_id
            ), Ranked AS (
                SELECT r.*, q.query_hash,
                    ROW_NUMBER() OVER (PARTITION BY r.query_id ORDER BY r.pages DESC, r.plan_id) AS position
                FROM Runtime AS r
                JOIN sys.query_store_query AS q ON q.query_id = r.query_id
                JOIN sys.query_store_plan AS p ON p.plan_id = r.plan_id
                CROSS APPLY (VALUES (TRY_CONVERT(xml, p.query_plan))) AS x(showplan)
                WHERE x.showplan.exist('declare default element namespace "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
                    //StmtSimple[@StatementType="SELECT"]//RelOp[@EstimateRowsWithoutRowGoal]') = 1
            )
            SELECT TOP (20) query_id, query_hash, plan_id, executions,
                pages / executions AS avg_pages, cpu_us / executions / 1000 AS avg_cpu_ms
            FROM Ranked
            WHERE position = 1
            ORDER BY pages DESC, query_id;
            """);
        command.CommandTimeout = config.Timeout == 0 ? 30 : config.Timeout;
        var candidates = new List<QueryStoreCandidate>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            candidates.Add(new(reader.GetInt64(0), BinaryPrimitives.ReadUInt64BigEndian(reader.GetFieldValue<byte[]>(1)),
                reader.GetInt64(2), reader.GetInt64(3), reader.GetDouble(4), reader.GetDouble(5)));
        }

        return (mode, candidates);
    }
}
