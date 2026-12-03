using System;
using System.Collections.Generic;
using _1RM.Model.Protocol;
using _1RM.Model.Protocol.Base;
using _1RM.Service.DataSource.DAO;
using _1RM.Service.DataSource.DAO.Dapper;
using _1RM.Service.DataSource.Model;
using _1RM.Utils;
using Stylet;
using Xunit;

namespace Tests.Service
{
    /// <summary>
    /// After a local UpdateServer the seen version must equal exactly the version stored
    /// in the db (no extra full reload), and a cache miss must force the next check to
    /// reload (the old code let a later record overwrite that intent).
    /// </summary>
    public class DataSourceUpdateServerVersionTests
    {
        private sealed class SameThreadDispatcher : IDispatcher
        {
            public void Post(Action action) => action();
            public void Send(Action action) => action();
            public bool IsCurrent => true;
        }

        private sealed class FakeVersionDatabase : IDatabase
        {
            // simulates the db stored UpdateTimestamp_<table> value; 0 = row missing
            public long DataVersion { get; set; }
            public Func<List<ProtocolBase>> ServersProvider { get; set; } = () => new List<ProtocolBase>();
            public int GetServersCallCount { get; private set; }
            public long? LastUpdateServerVersion { get; private set; }

            private static Result Unused() => throw new NotSupportedException("not used by this test");

            public FakeVersionDatabase() : base("fake-version-db", DatabaseType.Sqlite) { }

            public override ResultSelects<ProtocolBase> GetServers()
            {
                GetServersCallCount++;
                return ResultSelects<ProtocolBase>.Success(ServersProvider());
            }

            public override ResultSelects<Credential> GetCredentials(bool closeInEnd = true)
                => ResultSelects<Credential>.Success(new List<Credential>());

            public override ResultLong GetTableUpdateTimestamp(string tableName, bool closeInEnd = true)
                => ResultLong.Success(tableName == ListPinsRevision ? 0 : DataVersion);

            public override Result SetTableUpdateTimestamp(string tableName, long time = -1, bool closeInEnd = true)
            {
                if (time > 0) DataVersion = time;
                return Result.Success();
            }

            public override Result UpdateServer(IEnumerable<ProtocolBase> servers, long dataVersion)
            {
                LastUpdateServerVersion = dataVersion;
                return SetTableUpdateTimestamp(TableServer.TABLE_NAME, dataVersion);
            }

            public override void CloseConnection() { /* no-op */ }
            public override Result OpenNewConnection(string newConnectionString) => Result.Success();
            public override bool IsConnected() => true;
            public override Result InitTables() => Unused();
            public override Result TableExists(string tableName) => Unused();
            public override Result AddServer(ref ProtocolBase protocolBase) => Unused();
            public override Result AddServer(IEnumerable<ProtocolBase> protocolBases) => Unused();
            public override Result UpdateServer(ProtocolBase server, long dataVersion) => Unused();
            public override Result DeleteServer(IEnumerable<string> ids) => Unused();
            public override Result SetServerPins(IEnumerable<string> ids, bool pinned) => Unused();
            public override Result AddCredential(ref Credential credential) => Unused();
            public override Result UpdateCredential(Credential credential, List<ProtocolBaseWithAddressPortUserPwd>? relatedProtocols = null) => Unused();
            public override Result DeleteCredential(IEnumerable<string> names, List<ProtocolBaseWithAddressPortUserPwd>? relatedProtocols = null) => Unused();
            public override ResultString GetConfig(string key, bool closeInEnd = true) => throw new NotSupportedException("not used by this test");
            public override Result SetConfig(string key, string? value, bool closeInEnd = true) => Unused();
        }

        private sealed class TestVersionDataSource : DataSourceBase
        {
            public readonly FakeVersionDatabase Db = new FakeVersionDatabase();
            public override IDatabase GetDataBase() => Db;
            public override string GetConnectionString(int connectTimeOutSeconds = 5) => "";
            public override DatabaseType DatabaseType => DatabaseType.Sqlite;
            public override string Description => "unit test source";
        }

        private static void WithDispatcher(Action test)
        {
            var original = Execute.Dispatcher;
            Execute.Dispatcher = new SameThreadDispatcher();
            try
            {
                test();
            }
            finally
            {
                Execute.Dispatcher = original;
            }
        }

        private static SSH MakeServer(string id)
        {
            var s = new SSH { Address = "192.0.2.1", Port = "22", UserName = "root" };
            s.Id = id;
            return s;
        }

        [Fact]
        public void UpdateServer_HitCache_NoExtraReloadNeeded()
        {
            WithDispatcher(() =>
            {
                var source = new TestVersionDataSource();
                source.Database_OpenConnection();
                var server = MakeServer("s1");
                source.Db.ServersProvider = () => new List<ProtocolBase> { MakeServer("s1") };
                source.GetServers(force: true); // cache now contains the same server id
                int readsBefore = source.Db.GetServersCallCount;

                var result = source.Database_UpdateServer(new List<ProtocolBase> { server });

                Assert.True(result.IsSuccess);
                Assert.NotNull(source.Db.LastUpdateServerVersion);
                Assert.Equal(source.Db.DataVersion, source.Db.LastUpdateServerVersion);
                Assert.False(source.NeedRead(TableServer.TABLE_NAME),
                    "the seen version must equal the stored one, so no full reload is required");
                Assert.Equal(readsBefore, source.Db.GetServersCallCount);
            });
        }

        [Fact]
        public void UpdateServer_MissCache_MustReloadNextCheck()
        {
            WithDispatcher(() =>
            {
                var source = new TestVersionDataSource();
                source.Database_OpenConnection();
                source.GetServers(force: true); // cache stays empty, the updated id is not in it
                var server = MakeServer("ghost");

                var result = source.Database_UpdateServer(new List<ProtocolBase> { server });

                Assert.True(result.IsSuccess);
                Assert.True(source.NeedRead(TableServer.TABLE_NAME),
                    "a cache miss must mark the table dirty for the next check");
            });
        }

        [Fact]
        public void UpdateServer_FreeSqlite_StoresGivenDataVersion()
        {
            UnSafeStringEncipher.Init("unit-test-salt");
            var dbPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "1rm-test-" + Guid.NewGuid().ToString("N") + ".db");
            var db = new DapperDatabaseFree("test-db", DatabaseType.Sqlite);
            try
            {
                var open = db.OpenNewConnection(DbExtensions.GetSqliteConnectionString(dbPath));
                Assert.True(open.IsSuccess);
                Assert.True(db.InitTables().IsSuccess);

                var server = new SSH { Address = "192.0.2.1", Port = "22", UserName = "root" };
                Assert.True(db.AddServer(new List<ProtocolBase> { server }).IsSuccess);

                long version = 123450000;
                Assert.True(db.UpdateServer(new List<ProtocolBase> { server }, version).IsSuccess);
                var stored = db.GetTableUpdateTimestamp(TableServer.TABLE_NAME);
                Assert.True(stored.IsSuccess);
                Assert.Equal(version, stored.Result);
            }
            finally
            {
                try { db.CloseConnection(); } catch { /* ignore */ }
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { System.IO.File.Delete(dbPath); } catch { /* ignore */ }
            }
        }
    }
}
