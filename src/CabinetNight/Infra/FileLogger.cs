using System.Collections.Concurrent;
using System.Text;

namespace CabinetNight.Infra;

public sealed class FileLoggerProvider : ILoggerProvider
{
    readonly string _path;
    readonly object _gate = new();
    readonly ConcurrentDictionary<string, FileLogger> _loggers = new();
    const long MaxBytes = 5 * 1024 * 1024;

    public FileLoggerProvider(string logDir)
    {
        Directory.CreateDirectory(logDir);
        _path = Path.Combine(logDir, "cabinet-night.log");
    }

    public ILogger CreateLogger(string categoryName) => _loggers.GetOrAdd(categoryName, c => new FileLogger(this, c));

    internal void Write(string line)
    {
        lock (_gate)
        {
            try
            {
                var fi = new FileInfo(_path);
                if (fi.Exists && fi.Length > MaxBytes)
                    File.Move(_path, _path + ".1", overwrite: true);
                File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }

    public void Dispose() { }

    sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) =>
            logLevel >= (category.StartsWith("Microsoft") || category.StartsWith("System") ? LogLevel.Warning : LogLevel.Information);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var cat = category[(category.LastIndexOf('.') + 1)..];
            var msg = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{logLevel.ToString()[..4].ToUpperInvariant()}] {cat}: {formatter(state, exception)}";
            if (exception is not null) msg += Environment.NewLine + exception;
            owner.Write(msg);
        }
    }
}

public static class Log
{
    public static ILoggerFactory Factory { get; private set; } = LoggerFactory.Create(b => b.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace));

    public static void Configure(string dataDir)
    {
        var dir = Path.Combine(dataDir, "logs");
        Factory = LoggerFactory.Create(b =>
        {
            b.SetMinimumLevel(LogLevel.Information);
            b.AddFilter("Microsoft", LogLevel.Warning);
            b.AddFilter("System", LogLevel.Warning);
            b.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
            b.Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
            b.AddProvider(new FileLoggerProvider(dir));
        });
    }

    public static ILogger For<T>() => Factory.CreateLogger<T>();
    public static ILogger For(string name) => Factory.CreateLogger(name);
}
