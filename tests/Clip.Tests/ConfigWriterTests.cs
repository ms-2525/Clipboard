using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public sealed class ConfigWriterTests
    {
        static Config Marked(int n) => new Config { MaxItems = n };

        [Fact]
        public async Task Piled_up_requests_write_only_the_newest_and_never_an_older_one_after_it()
        {
            var written = new List<int>();
            var started = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var writer = new ConfigWriter(c =>
            {
                lock (written) written.Add(c.MaxItems);
                started.Set();
                release.Wait();
            });

            var first = writer.Enqueue(Marked(1));
            Assert.True(started.Wait(5000));          // 1 is being written (blocked)
            var second = writer.Enqueue(Marked(2));   // arrive meanwhile
            var third = writer.Enqueue(Marked(3));
            release.Set();

            await Task.WhenAll(first, second, third).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new[] { 1, 3 }, written);    // 2 was superseded; 3 landed last
        }

        [Fact]
        public async Task Idle_completes_only_after_the_queued_write_ran()
        {
            var release = new ManualResetEventSlim();
            bool wrote = false;
            var writer = new ConfigWriter(c => { release.Wait(); wrote = true; });
            Assert.True(writer.Idle.IsCompleted);   // nothing queued yet
            var write = writer.Enqueue(Marked(1));
            Assert.False(writer.Idle.IsCompleted);  // the write is still blocked
            release.Set();
            await writer.Idle.WaitAsync(TimeSpan.FromSeconds(5));
            await write.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(wrote);
        }

        [Fact]
        public async Task A_failed_write_faults_its_requests_and_the_next_request_still_writes()
        {
            var written = new List<int>();
            bool fail = true;
            var writer = new ConfigWriter(c =>
            {
                if (fail) throw new InvalidOperationException("locked");
                written.Add(c.MaxItems);
            });

            var bad = writer.Enqueue(Marked(1));
            await Assert.ThrowsAsync<InvalidOperationException>(() => bad.WaitAsync(TimeSpan.FromSeconds(5)));

            fail = false;
            await writer.Enqueue(Marked(2)).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new[] { 2 }, written);
        }

        [Fact]
        public void Snapshot_is_a_private_copy_that_carries_the_given_theme_choice()
        {
            var live = new Config { Theme = "dark", MaxItems = 50 };
            var snap = live.Snapshot("system");
            live.MaxItems = 99;
            Assert.Equal("system", snap.Theme);
            Assert.Equal(50, snap.MaxItems);
            Assert.Equal("dark", live.Theme);
        }
    }
}
