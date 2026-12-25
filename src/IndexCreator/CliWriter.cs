using System.Text;
using System.Text.RegularExpressions;

namespace VehicleVision.PleasanterTools.IndexCreator;

/// <summary>
/// コンソールへ出す文字列を実行ログにも残す。ヘルプ・使い方の誤り・補完では、解析の中だけの操作名を元の名前へ戻す。
/// </summary>
internal sealed partial class CliWriter(TextWriter inner) : TextWriter
{
    private readonly StringBuilder line = new();

    /// <summary>操作名を戻すか。コマンドの実行中は、結果を書き換えないように切る。</summary>
    public static bool Unalias { get; set; } = true;

    public override Encoding Encoding => inner.Encoding;

    public override void Write(char value) => Write(value.ToString());

    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var text = Unalias ? Cli.Unalias(value) : value;
        inner.Write(text);
        foreach (var c in text)
        {
            if (c == '\n')
            {
                RuntimeLog.Info(AnsiPattern().Replace(line.ToString(), ""));
                line.Clear();
            }
            else if (c != '\r')
            {
                line.Append(c);
            }
        }
    }

    public override void WriteLine(string? value) => Write(value + NewLine);

    public override void Flush() => inner.Flush();

    [GeneratedRegex("\u001b\\[[0-9;]*m")]
    private static partial Regex AnsiPattern();
}
