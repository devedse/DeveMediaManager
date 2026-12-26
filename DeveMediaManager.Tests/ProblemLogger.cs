using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace DeveMediaManager.Tests;

/// <summary>Keeps every warning and error that the app logs. What goes wrong at a service is no such thing: that goes to the activity.</summary>
internal sealed class ProblemLogger(ConcurrentQueue<string> problems) : ILoggerProvider
{
    /// <summary>Complains that the server of the tests can't limit the size of a request. The real one can.</summary>
    private const string OnlyInTests = "Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware";

    /// <summary>Complains about every transaction that is cancelled, and that is what happens to a sync when the app stops.</summary>
    private const string Transactions = "Microsoft.EntityFrameworkCore.Database.Transaction";

    public bool IsStopping { get; set; }

    public ILogger CreateLogger(string categoryName) => categoryName == OnlyInTests ? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance : new Logger(categoryName, this);

    public void Dispose()
    {
    }

    private void Add(string problem) => problems.Enqueue(problem);

    private sealed class Logger(string category, ProblemLogger owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel) && !(owner.IsStopping && category == Transactions)) owner.Add($"{logLevel} {category}: {formatter(state, exception)} {exception}");
        }
    }
}
