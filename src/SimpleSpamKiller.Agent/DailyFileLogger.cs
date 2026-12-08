using System.Globalization;
using Microsoft.Extensions.Logging;

namespace SimpleSpamKiller.Agent;

/// <summary>
/// Dziennik agenta: konsola (na Pi trafia do journalctl) i plik dzienny <c>logs/simplespamkiller-RRRRMMDD.log</c>; pliki
/// starsze niż <see cref="RetentionDays"/> dni są kasowane przy zmianie dnia. Nigdy nie wypisuje haseł – nie dostaje ich.
/// </summary>
internal sealed class DailyFileLogger(string? directory, LogLevel minimumLevel, TimeProvider time) : ILogger, IDisposable
{
    public const int RetentionDays = 30;
    public const string FilePrefix = "simplespamkiller-";

    private readonly Lock _lock = new();
    private StreamWriter? _writer;
    private DateOnly _day;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= minimumLevel && logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;
        var now = time.GetLocalNow();
        var line = $"{now:yyyy-MM-dd HH:mm:ss} {Level(logLevel)} {formatter(state, exception)}";
        if (exception is not null)
            line += $" ({exception.GetType().Name}: {exception.Message})";

        lock (_lock)
        {
            Console.WriteLine(line);
            if (directory is null)
                return;
            try
            {
                WriterFor(DateOnly.FromDateTime(now.DateTime)).WriteLine(line);
            }
            catch (IOException e)
            {
                Console.Error.WriteLine($"Nie da się pisać dziennika w {directory}: {e.Message}");
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private StreamWriter WriterFor(DateOnly day)
    {
        if (_writer is not null && _day == day)
            return _writer;

        _writer?.Dispose();
        Directory.CreateDirectory(directory!);
        var path = Path.Combine(directory!, $"{FilePrefix}{day:yyyyMMdd}.log");
        _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        _day = day;
        DeleteOld(day);
        return _writer;
    }

    private void DeleteOld(DateOnly today)
    {
        foreach (var file in Directory.EnumerateFiles(directory!, $"{FilePrefix}*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file)[FilePrefix.Length..];
            if (DateOnly.TryParseExact(name, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && day < today.AddDays(-RetentionDays))
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                    // Spróbuje następnego dnia.
                }
            }
        }
    }

    private static string Level(LogLevel level) => level switch
    {
        LogLevel.Trace or LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "OST",
        _ => "BŁĄD",
    };
}
