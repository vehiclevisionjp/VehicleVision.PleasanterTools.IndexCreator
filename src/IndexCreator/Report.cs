using System.Text.Json;
using VehicleVision.PleasanterTools.Core.Cli;

namespace VehicleVision.PleasanterTools.IndexCreator;

/// <summary>
/// 1 回の実行の出力。<c>--json</c> のときは stdout を JSON の 1 行だけにし、文章の結果は実行ログにだけ残す。
/// </summary>
internal sealed class Report(CliOutput output, bool json)
{
    private readonly List<CliIssue> warnings = [];
    private readonly List<CliIssue> errors = [];
    private readonly List<(string Name, object Value)> fields = [];

    /// <summary><c>--json</c> でも結果の行を stderr に出すか（確認の質問の前に、対象を見せるため）。</summary>
    public bool ShowListing { get; set; }

    public void Result(string line)
    {
        if (!json)
        {
            output.Result(line);
        }
        else if (ShowListing)
        {
            output.Progress(line);
        }
        else
        {
            RuntimeLog.Info(line);
        }
    }

    public void Ok(string message)
    {
        if (json)
        {
            RuntimeLog.Info("[OK] " + message);
            return;
        }

        output.Ok(message);
    }

    public void Info(string message)
    {
        if (json)
        {
            RuntimeLog.Info("[INFO] " + message);
            return;
        }

        output.Info(message);
    }

    public void Warn(string code, string message)
    {
        warnings.Add(new(code, message));
        output.Warn(message);
    }

    public int Fail(int exitCode, string code, string message)
    {
        errors.Add(new(code, message));
        output.Error(message);
        return exitCode;
    }

    /// <summary><c>--json</c> の固有の項目を足す。同じ名前は置き換える。</summary>
    public void Field(string name, object value)
    {
        fields.RemoveAll(f => f.Name == name);
        fields.Add((name, value));
    }

    public void Complete(string command, int exitCode)
    {
        if (!json)
        {
            return;
        }

        output.WriteJson(command, exitCode == 0, exitCode, errors, warnings, writer =>
        {
            foreach (var (name, value) in fields)
            {
                writer.WritePropertyName(name);
                JsonSerializer.Serialize(writer, value);
            }
        });
    }
}
