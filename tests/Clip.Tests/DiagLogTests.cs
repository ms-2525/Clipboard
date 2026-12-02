using System.IO;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public sealed class DiagLogTests
    {
        [Fact]
        public void Rotate_KeepsThreeFiles_DropsOldest_StartsFresh()
        {
            string dir = Path.Combine(Path.GetTempPath(), "clip-diag-" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "diag.log"), "newest");
                File.WriteAllText(Path.Combine(dir, "diag.1.log"), "middle");
                File.WriteAllText(Path.Combine(dir, "diag.2.log"), "oldest");

                DiagLog.Rotate(dir);

                Assert.False(File.Exists(Path.Combine(dir, "diag.log")));
                Assert.Equal("newest", File.ReadAllText(Path.Combine(dir, "diag.1.log")));
                Assert.Equal("middle", File.ReadAllText(Path.Combine(dir, "diag.2.log")));
                Assert.Equal(2, Directory.GetFiles(dir).Length);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
