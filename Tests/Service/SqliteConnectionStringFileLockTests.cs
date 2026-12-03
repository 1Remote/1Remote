using System;
using System.Data.SQLite;
using System.IO;
using _1RM.Service.DataSource.DAO;
using _1RM.Service.DataSource.DAO.Dapper;
using _1RM.Utils;
using Shawn.Utils;
using Xunit;

namespace Tests.Service
{
    /// <summary>
    /// The sqlite connection string must not use connection pooling: a pooled handle keeps the db file
    /// locked after Close (until some GC), so sync tools like Nutstore can never replace the file while 1Remote runs.
    /// </summary>
    public class SqliteConnectionStringFileLockTests
    {
        private static string NewDbPath()
        {
            return Path.Combine(Path.GetTempPath(), "1rm-test-" + Guid.NewGuid().ToString("N") + ".db");
        }

        /// <summary>
        /// try to take the db file exclusively, like a sync client replacing the file would
        /// </summary>
        private static void AssertFileReleasable(string dbPath, string stage)
        {
            try
            {
                using (File.Open(dbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            }
            catch (IOException e)
            {
                Assert.Fail($"db file still locked after {stage}: {e.Message}");
            }
        }

        [Fact]
        public void AfterCloseOperation_DbFileMustBeReleasable()
        {
            string dbPath = NewDbPath();
            try
            {
                string cs = DbExtensions.GetSqliteConnectionString(dbPath);
                using (var conn = new SQLiteConnection(cs))
                {
                    conn.Open();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "CREATE TABLE IF NOT EXISTS t (k TEXT)";
                        cmd.ExecuteNonQuery();
                    }
                    conn.Close();
                }

                // a sync client must be able to take the file exclusively right after we closed
                AssertFileReleasable(dbPath, "close");
            }
            finally
            {
                try { SQLiteConnection.ClearAllPools(); } catch { /* ignore */ }
                try { File.Delete(dbPath); } catch { /* ignore */ }
            }
        }

        [Fact]
        public void AfterEveryDaoOperation_DbFileMustStayReleasable()
        {
            string dbPath = NewDbPath();
            var db = new DapperDatabaseFree("test-db", DatabaseType.Sqlite);
            try
            {
                UnSafeStringEncipher.Init("unit-test-salt");
                Assert.True(db.OpenNewConnection(DbExtensions.GetSqliteConnectionString(dbPath)).IsSuccess);
                Assert.True(db.InitTables().IsSuccess);
                AssertFileReleasable(dbPath, "InitTables");

                // simulate the periodic poll: repeated version reads must not hold the file
                for (int i = 0; i < 3; i++)
                {
                    Assert.True(db.GetTableUpdateTimestamp(TableServer.TABLE_NAME).IsSuccess);
                    AssertFileReleasable(dbPath, "poll read " + i);
                }

                // reads and writes through the app layer must release the file too
                Assert.True(db.SetConfig("file_lock_test_key", "v").IsSuccess);
                AssertFileReleasable(dbPath, "SetConfig");
                Assert.True(db.GetConfig("file_lock_test_key").IsSuccess);
                AssertFileReleasable(dbPath, "GetConfig");
            }
            finally
            {
                try { db.CloseConnection(); } catch { /* ignore */ }
                try { SQLiteConnection.ClearAllPools(); } catch { /* ignore */ }
                try { File.Delete(dbPath); } catch { /* ignore */ }
            }
        }
    }
}
