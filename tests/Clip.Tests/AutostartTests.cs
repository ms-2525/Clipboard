using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// The saveConfig rules behind the 5-14 s settings freeze: the Startup shortcut is written only when the
    /// request differs from disk, and the worker saves a private copy of the config, not the live one.
    /// </summary>
    public class AutostartTests
    {
        [Theory]
        [InlineData(true, true, false)]   // already on: no Startup-folder write (the old code rewrote it every save)
        [InlineData(false, false, false)] // already off: nothing to delete
        [InlineData(true, false, true)]   // switched on, or the shortcut was deleted by hand: write it
        [InlineData(false, true, true)]   // switched off: delete it
        public void NeedsWrite_OnlyWhenRequestDiffersFromDisk(bool requested, bool onDisk, bool expected)
        {
            Assert.Equal(expected, Autostart.NeedsWrite(requested, onDisk));
        }

        [Fact]
        public void NeedsWrite_PatchWithoutTheSwitch_NeverWrites()
        {
            Assert.False(Autostart.NeedsWrite(null, true));
            Assert.False(Autostart.NeedsWrite(null, false));
        }

        [Fact]
        public void ConfigSnapshot_RoundTripKeepsValuesAndIsIndependent()
        {
            var live = new Config { Hotkey = "Ctrl+Alt+K", MaxItems = 750, UiZoom = 80, Theme = "dark", TimeFormat = "12h" };
            live.Notification.Width = 512;
            live.Notification.Position = "top-left";

            var copy = JsonSerializer.Deserialize(JsonSerializer.Serialize(live, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config);
            live.MaxItems = 20;
            live.Notification.Width = 300;

            Assert.Equal("Ctrl+Alt+K", copy.Hotkey);
            Assert.Equal(750, copy.MaxItems);
            Assert.Equal(80, copy.UiZoom);
            Assert.Equal("dark", copy.Theme);
            Assert.Equal("12h", copy.TimeFormat);
            Assert.Equal(512, copy.Notification.Width);
            Assert.Equal("top-left", copy.Notification.Position);
            Assert.Equal(live.IgnoreFormats, copy.IgnoreFormats);
        }

        [Fact]
        public async Task Lane_RunsJobsOneAtATimeInQueueOrder_EvenWhenAnEarlierOneIsSlowOrThrows()
        {
            var lane = new AutostartLane(() => false, _ => true);
            var log = new List<string>();
            int running = 0, overlap = 0;
            void Job(string name, int sleepMs)
            {
                if (Interlocked.Increment(ref running) > 1) Interlocked.Increment(ref overlap);
                Thread.Sleep(sleepMs);
                lock (log) log.Add(name);
                Interlocked.Decrement(ref running);
            }

            var a = lane.Run(() => { Job("slow", 80); return 1; });
            var b = lane.Run<int>(() => throw new InvalidOperationException("boom"));
            var c = lane.Run(() => { Job("fast", 0); return 3; });
            await c;

            Assert.Equal(new[] { "slow", "fast" }, log);
            Assert.Equal(0, overlap);
            Assert.True(b.IsFaulted);
            Assert.Equal(1, await a);
        }

        [Fact]
        public async Task Known_IsNullUntilFirstRead_ThenFollowsReadsAndSuccessfulWritesOnly()
        {
            bool disk = false, writeWorks = true;
            var lane = new AutostartLane(() => disk, enable => { if (writeWorks) disk = enable; return writeWorks; });
            Assert.Null(lane.Known);

            Assert.False(await lane.ReadAsync());
            Assert.False(lane.Known);

            Assert.True(await lane.WriteAsync(true));
            Assert.True(lane.Known);

            writeWorks = false;
            Assert.False(await lane.WriteAsync(false));
            Assert.True(lane.Known); // a failed write must not claim the new value

            disk = false; // deleted by hand
            Assert.False(await lane.ReadAsync());
            Assert.False(lane.Known);
        }

        [Fact]
        public async Task SyncAsync_WithoutASwitchRequest_UsesKnownWithoutAComRead()
        {
            int reads = 0;
            var lane = new AutostartLane(() => { reads++; return true; }, _ => true);
            Assert.Equal((true, true, false), await lane.SyncAsync(null)); // unknown: one fresh read
            Assert.Equal(1, reads);
            Assert.Equal((true, true, false), await lane.SyncAsync(null)); // known: shell COM not called again
            Assert.Equal(1, reads);
            Assert.Equal((true, false, true), await lane.SyncAsync(false)); // a real switch change reads/writes fresh
            Assert.Equal(2, reads);
            Assert.Equal((false, false, false), await lane.SyncAsync(null));
            Assert.Equal(2, reads);
        }

        [Fact]
        public async Task SyncAsync_ReadsFresh_WritesOnlyWhenDifferent_AndReportsTheOutcome()
        {
            bool disk = true;
            int writes = 0;
            var lane = new AutostartLane(() => disk, enable => { writes++; disk = enable; return true; });

            Assert.Equal((true, true, false), await lane.SyncAsync(true));   // already on: no write
            Assert.Equal((true, true, false), await lane.SyncAsync(null));   // no switch in the patch
            Assert.Equal((true, false, true), await lane.SyncAsync(false));  // switched off: written
            Assert.Equal(1, writes);
            Assert.False(lane.Known);

            var failing = new AutostartLane(() => false, _ => false);
            Assert.Equal((false, false, true), await failing.SyncAsync(true)); // write failed: stays at the disk value
            Assert.False(failing.Known);
        }
    }
}
