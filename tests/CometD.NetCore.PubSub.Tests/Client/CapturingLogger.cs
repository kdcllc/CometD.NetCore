using System;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace CometD.NetCore.PubSub.Tests.Client
{
    internal sealed class CapturingLogger : ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new ConcurrentQueue<string>();

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            Lines.Enqueue($"{formatter(state, exception)} {exception}");
        }
    }
}
