using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Services
{
    /// <summary>In place of the app's log.</summary>
    internal static class Log
    {
        public static void Info(string message) { }
        public static void Error(string message, Exception? ex = null) { }
    }
}

namespace InternetRadio.Tests
{
    /// <summary>The app's files: one that can't be read isn't lost, and isn't saved over.</summary>
    public sealed class JsonStoreTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("readyradio-tests-").FullName;
        private readonly string _file;

        public JsonStoreTests() => _file = Path.Combine(_folder, "library.json");

        public void Dispose() => Directory.Delete(_folder, true);

        private string[] Aside => Directory.GetFiles(_folder, "library.json.unreadable-*");

        [Fact]
        public void What_is_saved_is_read_back()
        {
            JsonStore.Save(_file, new List<string> { "one", "two" });
            Assert.Equal(["one", "two"], JsonStore.Load<List<string>>(_file)!);
            Assert.False(File.Exists(_file + ".tmp"));
        }

        [Fact]
        public void No_file_is_not_a_problem()
        {
            Assert.Null(JsonStore.Load<List<string>>(_file));
            Assert.DoesNotContain(JsonStore.Problems, p => p.Path == _file);
        }

        [Theory]
        [InlineData("")]
        [InlineData("[\"one\", \"tw")]
        [InlineData("null")]
        [InlineData("\0\0\0\0\0\0\0\0")]
        public void A_damaged_file_comes_back_from_its_backup(string damaged)
        {
            JsonStore.Save(_file, new List<string> { "one", "two" });
            JsonStore.Load<List<string>>(_file);
            File.WriteAllText(_file, damaged);

            Assert.Equal(["one", "two"], JsonStore.Load<List<string>>(_file)!);
            Assert.Equal(damaged, File.ReadAllText(Assert.Single(Aside)));
            Assert.Contains((_file, true), JsonStore.Problems);
            // In place again, for the next start
            Assert.Equal(["one", "two"], JsonStore.Load<List<string>>(_file)!);
        }

        [Fact]
        public void A_damaged_file_with_no_backup_is_kept()
        {
            File.WriteAllText(_file, "{ not json");
            Assert.Null(JsonStore.Load<List<string>>(_file));
            JsonStore.Save(_file, new List<string>());
            Assert.Equal("{ not json", File.ReadAllText(Assert.Single(Aside)));
            Assert.Contains((_file, false), JsonStore.Problems);
        }

        [Fact]
        public void A_file_in_use_for_a_moment_is_waited_for()
        {
            JsonStore.Save(_file, new List<string> { "one" });
            var user = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.None);
            Task.Delay(300).ContinueWith(_ => user.Dispose());
            Assert.Equal(["one"], JsonStore.Load<List<string>>(_file)!);
            Assert.Empty(Aside);
        }

        [Fact]
        public void A_file_in_use_all_along_is_never_written_over()
        {
            JsonStore.Save(_file, new List<string> { "one" });
            File.Delete(_file + JsonStore.BackupSuffix);
            using (new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.Null(JsonStore.Load<List<string>>(_file));
                Assert.Throws<IOException>(() => JsonStore.Save(_file, new List<string>()));
            }
            Assert.Contains("one", File.ReadAllText(_file));
            JsonStore.Save(_file, new List<string>());
            Assert.Contains("one", File.ReadAllText(Assert.Single(Aside)));
            Assert.Empty(JsonStore.Load<List<string>>(_file)!);
        }
    }
}
