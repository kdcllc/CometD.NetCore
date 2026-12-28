using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;

using CometD.NetCore.Common;

using Xunit;

namespace CometD.NetCore.Tests.Internal
{
    public class ThreadSafeListTests
    {
        [Fact]
        public void AddInsertIndexAndCount()
        {
            var list = Create();

            list.Add(1);
            list.Add(3);
            list.Insert(1, 2);

            Assert.False(list.IsReadOnly);
            Assert.Equal(3, list.Count);
            Assert.Equal(new[] { 1, 2, 3 }, list.ToArray());
            Assert.Equal(1, list.IndexOf(2));
            Assert.Equal(-1, list.IndexOf(9));
            Assert.True(list.Contains(3));
            Assert.False(list.Contains(9));
        }

        [Fact]
        public void IndexerRemoveAndClear()
        {
            var list = Create(1, 2, 3);

            list[0] = 10;

            Assert.Equal(10, list[0]);
            Assert.True(list.Remove(2));
            Assert.False(list.Remove(2));
            list.RemoveAt(0);
            Assert.Equal(new[] { 3 }, list.ToArray());
            list.Clear();
            Assert.Empty(list);
        }

        [Fact]
        public void CopyTo_WritesAtOffset()
        {
            var target = new int[4];

            Create(1, 2).CopyTo(target, 1);

            Assert.Equal(new[] { 0, 1, 2, 0 }, target);
        }

        [Fact]
        public void NonGenericEnumeration_YieldsItemsInOrder()
        {
            var seen = new List<object>();

            foreach (var item in (IEnumerable)Create(1, 2))
            {
                seen.Add(item);
            }

            Assert.Equal(new object[] { 1, 2 }, seen);
        }

        [Fact]
        public void InvalidIndex_ThrowsAndReleasesLock()
        {
            var list = Create();

            Assert.Throws<ArgumentOutOfRangeException>(() => list[0]);
            Assert.Throws<ArgumentOutOfRangeException>(() => list[0] = 1);
            Assert.Throws<ArgumentOutOfRangeException>(() => list.Insert(5, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => list.RemoveAt(0));
            Assert.Throws<ArgumentNullException>(() => list.CopyTo(null, 0));

            list.Add(1);
            Assert.Single(list);
        }

        [Fact]
        public void AccessDuringEnumeration_OnSameThread_Throws()
        {
            var list = Create(1);

            foreach (var item in list)
            {
                // CHARACTERIZATION: suspected bug — the enumerator holds a non-recursive read lock, so re-entrant use throws
                Assert.Throws<LockRecursionException>(() => list.Count);
                Assert.Throws<LockRecursionException>(() => list.Add(item));
            }

            list.Add(2);
            Assert.Equal(2, list.Count);
        }

        [Fact]
        public void ConcurrentAddRemoveEnumerate_KeepsConsistentCount()
        {
            const int Workers = 6;
            const int PerWorker = 200;
            var list = Create();
            var errors = new ConcurrentQueue<Exception>();
            using var barrier = new Barrier(Workers);
            var threads = Enumerable.Range(0, Workers).Select(w => new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    for (var i = 0; i < PerWorker; i++)
                    {
                        var value = (w * PerWorker) + i;
                        list.Add(value);
                        if (i % 2 == 0 && !list.Remove(value))
                        {
                            throw new InvalidOperationException("own item missing");
                        }

                        if (i % 20 == 0)
                        {
                            foreach (var item in list)
                            {
                                GC.KeepAlive(item);
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    errors.Enqueue(e);
                }
            })).ToList();

            threads.ForEach(t => t.Start());
            var finished = threads.All(t => t.Join(TimeSpan.FromSeconds(5)));

            Assert.True(finished, "workers did not finish");
            Assert.Empty(errors);
            Assert.Equal(Workers * PerWorker / 2, list.Count);
            Assert.Equal(list.Count, list.ToArray().Distinct().Count());
        }

        private static IList<int> Create(params int[] items)
        {
            var type = typeof(DictionaryMessage).Assembly
                .GetType("System.Collections.Generic.ThreadSafeList`1", true)
                .MakeGenericType(typeof(int));
            var list = (IList<int>)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic, null, null, null);
            foreach (var item in items)
            {
                list.Add(item);
            }

            return list;
        }
    }
}
