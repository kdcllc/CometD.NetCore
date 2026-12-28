using System;
using System.Diagnostics;
using System.Threading;

using Xunit;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>Polling waits for asynchronous conditions.</summary>
    public static class Eventually
    {
        /// <summary>Default time to wait before failing.</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

        /// <summary>Polls <paramref name="condition"/> every 10 ms; fails the test with <paramref name="message"/> on timeout.</summary>
        public static void True(Func<bool> condition, string message, TimeSpan? timeout = null)
        {
            var limit = timeout ?? DefaultTimeout;
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.Elapsed >= limit)
                {
                    Assert.Fail($"Timed out after {limit.TotalMilliseconds} ms: {message}");
                }

                Thread.Sleep(10);
            }
        }
    }
}
