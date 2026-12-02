using System;
using System.Collections.Generic;
using System.Threading;
using Clip.Host;
using Xunit;

namespace Clip.Tests
{
    public class ReadQueueTests
    {
        static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        /// <summary>Holds the reader thread on a job so everything posted afterwards waits in its lane.</summary>
        static ManualResetEventSlim Block(ReadQueue q)
        {
            var started = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            q.Post("block", ReadLane.List, () => { started.Set(); release.Wait(Wait); });
            Assert.True(started.Wait(Wait));
            return release;
        }

        [Fact]
        public void Lower_lanes_run_first_and_a_lane_stays_first_come_first_served()
        {
            using var q = new ReadQueue();
            var ran = new List<string>();
            var done = new CountdownEvent(5);
            Action<string> job = name => ran.Add(name);
            var release = Block(q);
            q.Post("thumb", ReadLane.Blob, () => { job("thumb"); done.Signal(); });
            q.Post("search", ReadLane.Search, () => { job("search"); done.Signal(); });
            q.Post("body", ReadLane.Body, () => { job("body"); done.Signal(); });
            q.Post("tab1", ReadLane.List, () => { job("tab1"); done.Signal(); });
            q.Post("tab2", ReadLane.List, () => { job("tab2"); done.Signal(); });
            release.Set();
            Assert.True(done.Wait(Wait));
            Assert.Equal(new[] { "tab1", "tab2", "body", "search", "thumb" }, ran);
        }

        [Fact]
        public void A_waiting_job_with_the_same_key_is_replaced_and_answered_not_run()
        {
            using var q = new ReadQueue();
            var ran = new List<string>();
            var replaced = new List<string>();
            var done = new ManualResetEventSlim();
            var release = Block(q);
            q.Post("s1", ReadLane.Search, () => ran.Add("s1"), "search:main", () => replaced.Add("s1"));
            q.Post("other", ReadLane.Search, () => ran.Add("other"), "search:7", () => replaced.Add("other"));
            q.Post("s2", ReadLane.Search, () => { ran.Add("s2"); done.Set(); }, "search:main", () => replaced.Add("s2"));
            release.Set();
            Assert.True(done.Wait(Wait));
            Assert.Equal(new[] { "other", "s2" }, ran);
            Assert.Equal(new[] { "s1" }, replaced);
        }

        [Fact]
        public void A_failing_job_does_not_stop_the_reader()
        {
            using var q = new ReadQueue();
            var done = new ManualResetEventSlim();
            q.Post("boom", ReadLane.List, () => throw new InvalidOperationException("bad"));
            q.Post("after", ReadLane.List, () => done.Set());
            Assert.True(done.Wait(Wait));
        }
    }
}
