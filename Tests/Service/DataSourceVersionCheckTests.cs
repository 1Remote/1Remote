using System;
using System.Collections.Generic;
using _1RM.Model.Protocol;
using _1RM.Model.Protocol.Base;
using _1RM.Service.DataSource.DAO;
using _1RM.Service.DataSource.DAO.Dapper;
using _1RM.Service.DataSource.Model;
using Stylet;
using Xunit;

namespace Tests.Service
{
    /// <summary>
    /// The refresh check must compare the stored data version with the version seen at
    /// the last read (equality), not the local read time. Clock comparison silently
    /// drops external changes on synced databases. Read-side cases; write-side cases
    /// live in DataSourceUpdateServerVersionTests.
    /// </summary>
    public class DataSourceVersionCheckTests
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
            public long PinRevision { get; set; }
            public Func<List<ProtocolBase>> ServersProvider { get; set; } = () => new List<ProtocolBase>();
            public int GetServersCallCount { get; private set; }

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
                => ResultLong.Success(tableName == ListPinsRevision ? PinRevision : DataVersion);

            public override Result SetTableUpdateTimestamp(string tableName, long time = -1, bool closeInEnd = true)
            {
                if (time > 0) DataVersion = time;
                return Result.Success();
            }

            public override void CloseConnection() { /* no-op */ }
            public override Result OpenNewConnection(string newConnectionString) => Result.Success();
            public override bool IsConnected() => true;
            public override Result InitTables() => Unused();
            public override Result TableExists(string tableName) => Unused();
            public override Result AddServer(ref ProtocolBase protocolBase) => Unused();
            public override Result AddServer(IEnumerable<ProtocolBase> protocolBases) => Unused();
            public override Result UpdateServer(ProtocolBase server, long dataVersion) => Unused();
            public override Result UpdateServer(IEnumerable<ProtocolBase> servers, long dataVersion) => Unused();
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

        private static void WarmUpAndRead(TestVersionDataSource source)
        {
            source.Database_OpenConnection();
            Assert.Equal(EnumDatabaseStatus.OK, source.Status);
            source.GetServers(force: true);
        }

        [Fact]
        public void NeedRead_DetectsPinChangeDuringServerReadWithUnchangedDataVersion()
        {
            WithDispatcher(() =>
            {
                var source = new TestVersionDataSource();
                WarmUpAndRead(source);
                Assert.False(source.NeedRead(TableServer.TABLE_NAME));

                source.Db.ServersProvider = () =>
                {
                    source.Db.PinRevision++;
                    return new List<ProtocolBase>();
                };
                source.GetServers(force: true);
                Assert.True(source.NeedRead(TableServer.TABLE_NAME));

                source.Db.ServersProvider = () => new List<ProtocolBase>();
                source.GetServers();
                Assert.False(source.NeedRead(TableServer.TABLE_NAME));
            });
        }

        [Fact]
        public void NeedRead_True_WhenDbVersionWentDown()
        {
            WithDispatcher(() =>
            {
                var source = new TestVersionDataSource();
                source.Db.DataVersion = 100;
                WarmUpAndRead(source);

                source.Db.DataVersion = 50; // late-arriving older file / clock rollback
                Assert.True(source.NeedRead(TableServer.TABLE_NAME),
                    "a smaller db version still differs from the seen version and must trigger a reload");
            });
        }

        [Fact]
        public void NeedRead_False_WhenVersionUnchanged()
        {
            WithDispatcher(() =>
            {
                var source = new TestVersionDataSource();
                source.Db.DataVersion = 100;
                WarmUpAndRead(source);

                source.Db.DataVersion = 100;
                Assert.False(source.NeedRead(TableServer.TABLE_NAME));
            });
        }

        [Fact]
        public void NeedRead_True_WhenVersionIncreased()
        {
            WithDispatcher(() =>
            {
                var source = new TestVersionDataSource();
                source.Db.DataVersion = 100;
                WarmUpAndRead(source);

                source.Db.DataVersion = 105;
                Assert.True(source.NeedRead(TableServer.TABLE_NAME));
            });
        }

        [Fact]
        public void NeedRead_True_BeforeAnyRead()
        {
            var source = new TestVersionDataSource();
            source.Database_OpenConnection();
            Assert.True(source.NeedRead(TableServer.TABLE_NAME));
        }

        // note: the "version query fails -> NeedRead true" fallback cannot be unit-tested:
        // the OK->lost Status transition calls IoC.TryGet<ConfigurationService>, and a unit
        // test has no container; the fallback code path is unchanged from the old logic.

        [Fact]
        public void NeedRead_False_AfterFreshEmptyDbRead_NoPollLoop()
        {
            // a fresh db has no version row, the query returns 0; recording 0 must NOT
            // behave like the old "reset to 0 = must read" marker, or empty dbs loop forever
            WithDispatcher(() =>
            {
                var source = new TestVersionDataSource();
                Assert.Equal(0, source.Db.DataVersion);
                WarmUpAndRead(source);

                Assert.False(source.NeedRead(TableServer.TABLE_NAME));
            });
        }
    }
}
