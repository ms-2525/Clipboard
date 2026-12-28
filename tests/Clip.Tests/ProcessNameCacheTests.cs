using System.Collections.Generic;
using System.Threading.Tasks;
using Clip.Interop;
using Xunit;

namespace Clip.Tests
{
    public class ProcessNameCacheTests
    {
        public ProcessNameCacheTests() => ProcessNameCache.Clear();

        [Fact]
        public void Remember_ReplacesANameWithoutGrowing()
        {
            ProcessNameCache.Remember(7, "old");
            ProcessNameCache.Remember(7, "new");

            Assert.True(ProcessNameCache.TryGet(7, out var name));
            Assert.Equal("new", name);
            Assert.Equal(1, ProcessNameCache.Count);
        }

        [Fact]
        public void Remember_DropsTheOldestNameOnceTheCapIsFull()
        {
            ProcessNameCache.Remember(1, "first");
            for (uint pid = 2; pid <= ProcessNameCache.Cap + 1; pid++)
                ProcessNameCache.Remember(pid, "p" + pid);

            Assert.False(ProcessNameCache.TryGet(1, out _));
            Assert.True(ProcessNameCache.TryGet(2, out var kept));
            Assert.Equal("p2", kept);
            Assert.Equal(ProcessNameCache.Cap, ProcessNameCache.Count);
        }

        [Fact]
        public async Task ParallelRememberTryGetClear_DoesNotThrowAndStaysWithinCap()
        {
            var tasks = new List<Task>();
            for (uint worker = 0; worker < 4; worker++)
            {
                uint w = worker;
                tasks.Add(Task.Run(() =>
                {
                    for (int i = 0; i < 500; i++)
                    {
                        uint pid = 10_000 + w * 1_000 + (uint)(i % 200);
                        ProcessNameCache.Remember(pid, "p" + pid);
                        ProcessNameCache.TryGet(pid, out _);
                        if (i % 50 == 0) ProcessNameCache.Clear();
                        Assert.True(ProcessNameCache.Count <= ProcessNameCache.Cap);
                    }
                }));
            }
            await Task.WhenAll(tasks);
        }
    }
}
