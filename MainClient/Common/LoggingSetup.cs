using Serilog;
using Serilog.Core;
using Serilog.Events;
using System;
using System.Configuration;
using System.IO;
using System.Threading;

namespace MainClient.Common
{
    internal static class LoggingSetup
    {
        internal static ILogger CreateLogger(string baseDirectory)
        {
            var configuredDirectory = ConfigurationManager.AppSettings["LogDirectory"];
            if (string.IsNullOrWhiteSpace(configuredDirectory)) configuredDirectory = "Logs";
            var directory = Path.IsPathRooted(configuredDirectory) ? configuredDirectory : Path.Combine(baseDirectory, configuredDirectory);
            LogEventLevel level;
            if (!Enum.TryParse(ConfigurationManager.AppSettings["LogMinimumLevel"], true, out level) || !Enum.IsDefined(typeof(LogEventLevel), level)) level = LogEventLevel.Debug;
            int retention;
            int? retainedFiles = int.TryParse(ConfigurationManager.AppSettings["LogRetainedFileCount"], out retention) && retention > 0 ? retention : (int?)null;
            return new LoggerConfiguration()
                .MinimumLevel.Is(level)
                .Enrich.With(new ThreadIdEnricher())
                .WriteTo.File(Path.Combine(directory, "log-.log"), rollingInterval: RollingInterval.Day,
                    shared: true, fileSizeLimitBytes: null, retainedFileCountLimit: retainedFiles,
                    outputTemplate: "记录时间：{Timestamp:yyyy-MM-dd HH:mm:ss} 等级:{Level:u3} 线程ID:[{ThreadId}] 操作信息：{Message:lj}{NewLine}{Exception}")
                .CreateLogger();
        }

        private sealed class ThreadIdEnricher : ILogEventEnricher
        {
            public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
            {
                logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("ThreadId", Thread.CurrentThread.ManagedThreadId));
            }
        }
    }
}
