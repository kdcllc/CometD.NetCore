using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;

using CometD.NetCore.Common;

using Xunit;

namespace CometD.NetCore.Tests.Internal
{
    public class ThreadSafeListConcurrencyTests
    {
        [Fact]
        public void EnumerateWhileOthersAddAndRemove_SnapshotsAreConsistent()
        {
            const int Writers = 4;
            const int Readers = 4;
            const int PerWriter = 500;
            var list = Create();
            var errors = new ConcurrentQueue<Exception>();
            var everAdded = new ConcurrentDictionary<int, bool>();
            var writersDone = 0;
            using var barrier = new Barrier(Writers + Readers);
            var sw = Stopwatch.StartNew();

            var writers = Enumerable.Range(0, Writers).Select(w => new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    for (var i = 0; i < PerWriter; i++)
                    {
                        var value = (w * PerWriter) + i;
                        everAdded[value] = true;
                        list.Add(value);
                        if (i % 2 == 0)
                        {
                            Assert.True(list.Remove(value));
                        }
                    }
                }
                catch (Exception e)
                {
                    errors.Enqueue(e);
                }
                finally
                {
                    Interlocked.Increment(ref writersDone);
                }
            })).ToList();

            var readers = Enumerable.Range(0, Readers).Select(_ => new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    while (Volatile.Read(ref writersDone) < Writers)
                    {
                        var seen = new List<int>();
                        foreach (var item in list)
                        {
                            seen.Add(item);
                            list.Add(-1);   // re-entrant mutation while enumerating must not throw
                            list.Remove(-1);
                        }

                        Assert.True(seen.Count <= Writers * PerWriter, "snapshot larger than the max possible size");
                        Assert.All(seen.Where(v => v >= 0), v => Assert.True(everAdded.ContainsKey(v), "item never added"));
                        Assert.Equal(seen.Count, seen.Distinct().Count(v => v >= 0) + seen.Count(v => v < 0));
                    }
                }
                catch (Exception e)
                {
                    errors.Enqueue(e);
                }
            })).ToList();

            var all = writers.Concat(readers).ToList();
            all.ForEach(t => t.Start());
            Assert.All(all, t => Assert.True(t.Join(TimeSpan.FromSeconds(4)), "worker did not finish in time"));

            Assert.Empty(errors);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "took " + sw.Elapsed);
            var expected = Enumerable.Range(0, Writers).SelectMany(w => Enumerable.Range(0, PerWriter).Where(i => i % 2 == 1).Select(i => (w * PerWriter) + i));
            Assert.Equal(expected.OrderBy(x => x), list.ToArray().OrderBy(x => x));
            Assert.Equal(Writers * (PerWriter / 2), list.Count);
        }

        private static IList<int> Create()
        {
            var type = typeof(DictionaryMessage).Assembly
                .GetType("System.Collections.Generic.ThreadSafeList`1", true)
                .MakeGenericType(typeof(int));
            return (IList<int>)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic, null, null, null);
        }
    }
}
