using System.Buffers.Binary;

namespace VehicleVision.PleasanterTools.IndexCreator;

public sealed record QueryStoreCpuCandidate(long QueryId, ulong QueryHash, long PlanId, long Executions, double Reads,
    double CpuMilliseconds, bool HasRowGoal, bool OptimizationTimedOut)
{
    public string Describe() => FormattableString.Invariant(
        $"Query {QueryId}  0x{QueryHash:X16}  leading CPU plan {PlanId}  executions {Executions}  total pages {Reads:F0}  total CPU ms {CpuMilliseconds:F2}  row goal {HasRowGoal}  optimization timeout {OptimizationTimedOut}");
}

public sealed partial class Database
{
    public async Task<(string State, IReadOnlyList<QueryStoreCpuCandidate> Candidates)> ReadQueryStoreCpu(CancellationToken ct)
    {
        var mode = await ReadQueryStoreState(ct);
        // 最もCPU時間を使った計画を代表とし、統計はクエリの全計画で合算する。
        await using var command = Command("""
            WITH PlanRuntime AS (
                SELECT p.query_id, p.plan_id,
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
            ), Ranked AS (
                SELECT query_id, plan_id,
                    SUM(executions) OVER (PARTITION BY query_id) AS executions,
                    SUM(pages) OVER (PARTITION BY query_id) AS pages,
                    SUM(cpu_us) OVER (PARTITION BY query_id) AS cpu_us,
                    ROW_NUMBER() OVER (PARTITION BY query_id ORDER BY cpu_us DESC, plan_id) AS position
                FROM PlanRuntime
            ), Shortlist AS (
                SELECT TOP (128) query_id, plan_id, executions, pages, cpu_us
                FROM Ranked
                WHERE position = 1 AND executions >= 3
                ORDER BY cpu_us DESC, query_id
            )
            SELECT TOP (20) s.query_id, q.query_hash, s.plan_id, s.executions, s.pages, s.cpu_us / 1000.0,
                CAST(x.showplan.exist('declare default element namespace "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
                    //StmtSimple[@StatementType="SELECT"]//RelOp[@EstimateRowsWithoutRowGoal]') AS bit),
                CAST(x.showplan.exist('declare default element namespace "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
                    //StmtSimple[@StatementType="SELECT" and @StatementOptmEarlyAbortReason="TimeOut"]') AS bit)
            FROM Shortlist AS s
            JOIN sys.query_store_query AS q ON q.query_id = s.query_id
            JOIN sys.query_store_plan AS p ON p.plan_id = s.plan_id
            CROSS APPLY (VALUES (TRY_CONVERT(xml, p.query_plan))) AS x(showplan)
            WHERE x.showplan.exist('declare default element namespace "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
                //StmtSimple[@StatementType="SELECT"]') = 1
            ORDER BY s.cpu_us DESC, s.query_id;
            """);
        command.CommandTimeout = config.Timeout == 0 ? 30 : config.Timeout;
        var candidates = new List<QueryStoreCpuCandidate>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            candidates.Add(new(reader.GetInt64(0), BinaryPrimitives.ReadUInt64BigEndian(reader.GetFieldValue<byte[]>(1)),
                reader.GetInt64(2), reader.GetInt64(3), reader.GetDouble(4), reader.GetDouble(5), reader.GetBoolean(6), reader.GetBoolean(7)));
        }

        return (mode, candidates);
    }
}
