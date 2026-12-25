using System.Globalization;
using System.Text;
using NLog;
using NLog.Config;
using NLog.Targets;
using VehicleVision.PleasanterTools.Core.Cli;

namespace VehicleVision.PleasanterTools.IndexCreator;

public static class RuntimeLog
{
    private static Logger? logger;
    public static string FileName(DateTime started) => "VehicleVision.PleasanterTools.IndexCreator_" + started.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".log";
    public static void Initialize()
    {
        var folder = Path.Combine(Environment.CurrentDirectory, "logs");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName(DateTime.Now));
        using (File.Open(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
        var config = new LoggingConfiguration();
        var target = new FileTarget("execution") { FileName = path, Layout = "${message}", Encoding = new UTF8Encoding(false), KeepFileOpen = false };
        config.AddRule(LogLevel.Info, LogLevel.Fatal, target);
        LogManager.ThrowExceptions = true;
        LogManager.Configuration = config;
        logger = LogManager.GetLogger("IndexCreator");
        logger.Info("IndexCreator execution started.");
    }
    /// <summary>実行中のコマンドの出力先。</summary>
    internal static CliOutput? Output { get; set; }

    public static void Info(string message)
    {
        // A log failure must not stop the console output that reports the result.
        try { logger?.Info(message); } catch (Exception) { }
    }
    /// <summary>適用の進行表示（stderr）。</summary>
    public static void Progress(string message)
    {
        if (Output is null)
        {
            Console.Error.WriteLine(message);
            return;
        }

        Output.Progress(message);
    }
    public static void Warn(string message)
    {
        if (Output is null)
        {
            Console.Error.WriteLine("[WARN] " + message);
            return;
        }

        Output.Warn(message);
    }
    public static void Shutdown()
    {
        LogManager.Shutdown();
        logger = null;
    }
}
