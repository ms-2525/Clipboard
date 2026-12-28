using System;
using System.IO;
using Clip.Core;
using Microsoft.Data.Sqlite;

namespace Clip.Tests
{
    /// <summary>Isolated temp clip.db for store tests, with best-effort cleanup of the db and its WAL files.</summary>
    internal sealed class TempStore : IDisposable
    {
        readonly ClipboardStore _store;

        public string Path { get; }

        public TempStore(bool openStore = true)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "clip-tests-" + Guid.NewGuid().ToString("N") + ".db");
            if (openStore) _store = new ClipboardStore(Path);
        }

        /// <summary>The store opened for the test; null only when constructed with openStore: false.</summary>
        public ClipboardStore Store => _store;

        public void Dispose()
        {
            _store?.Dispose();
            // Windows keeps pooled SQLite handles on the db/WAL until the pool is cleared, so delete only after.
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(Path + suffix); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // best-effort temp cleanup
            }
        }
    }
}
