using System.Collections.Generic;
using _1RM.Model.Protocol;
using _1RM.Model.Protocol.Base;
using Dapper;
using Newtonsoft.Json;

namespace _1RM.Service.DataSource.DAO.Dapper
{
    /// <summary>
    /// DapperDb no occupation version
    /// </summary>
    public sealed class DapperDatabaseFree : DapperDatabase
    {
        public DapperDatabaseFree(string databaseName, DatabaseType databaseType) : base(databaseName, databaseType)
        {
        }

        /// <inheritdoc />
        public override Result InitTables()
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.InitTables();
                CloseConnection();
                return ret;
            }
        }

        /// <inheritdoc />
        public override ResultSelects<ProtocolBase> GetServers()
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.GetServers();
                CloseConnection();
                return ret;
            }
        }

        /// <inheritdoc />
        public override Result AddServer(ref ProtocolBase protocolBase)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.AddServer(ref protocolBase);
                CloseConnection();
                return ret;
            }
        }

        /// <inheritdoc />
        public override Result AddServer(IEnumerable<ProtocolBase> protocolBases)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.AddServer(protocolBases);
                CloseConnection();
                return ret;
            }
        }

        /// <inheritdoc />
        public override Result UpdateServer(ProtocolBase server, long dataVersion)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.UpdateServer(server, dataVersion);
                CloseConnection();
                return ret;
            }
        }

        /// <inheritdoc />
        public override Result UpdateServer(IEnumerable<ProtocolBase> servers, long dataVersion)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.UpdateServer(servers, dataVersion);
                CloseConnection();
                return ret;
            }
        }



        /// <inheritdoc />
        public override Result SetServerPins(IEnumerable<string> ids, bool pinned)
        {
            lock (this)
            {
                try { return base.SetServerPins(ids, pinned); }
                finally { CloseConnection(); }
            }
        }

        public override Result DeleteServer(IEnumerable<string> ids)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.DeleteServer(ids);
                CloseConnection();
                return ret;
            }
        }


        /// <inheritdoc />
        public override ResultString GetConfig(string key, bool closeInEnd = true)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.GetConfig(key);
                if (closeInEnd)
                    CloseConnection();
                return ret;
            }
        }

        /// <inheritdoc />
        public override Result SetConfig(string key, string? value, bool closeInEnd = true)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.SetConfig(key, value);
                if (closeInEnd)
                    CloseConnection();
                return ret;
            }
        }


        public override Result SetTableUpdateTimestamp(string dataType, long time = -1, bool closeInEnd = true)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.SetTableUpdateTimestamp(dataType, time);
                if (closeInEnd)
                    CloseConnection();
                return ret;
            }
        }

        public override ResultLong GetTableUpdateTimestamp(string tableName, bool closeInEnd = true)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.GetTableUpdateTimestamp(tableName);
                if (closeInEnd)
                    CloseConnection();
                return ret;
            }
        }



        public override ResultSelects<Credential> GetCredentials(bool closeInEnd = true)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.GetCredentials();
                if (closeInEnd)
                    CloseConnection();
                return ret;
            }
        }

        public override Result AddCredential(ref Credential credential)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.AddCredential(ref credential);
                CloseConnection();
                return ret;
            }
        }


        public override Result UpdateCredential(Credential credential, List<ProtocolBaseWithAddressPortUserPwd>? relatedProtocols = null)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.UpdateCredential(credential, relatedProtocols);
                CloseConnection();
                return ret;
            }
        }

        //public override Result UpdateCredential(IEnumerable<Credential> credentials)
        //{
        //    lock (this)
        //    {
        //        OpenConnection();
        //        var ret = base.UpdateCredential(credentials);
        //        CloseConnection();
        //        return ret;
        //    }
        //}

        public override Result DeleteCredential(IEnumerable<string> names, List<ProtocolBaseWithAddressPortUserPwd>? relatedProtocols = null)
        {
            lock (this)
            {
                OpenConnection();
                var ret = base.DeleteCredential(names);
                CloseConnection();
                return ret;
            }
        }
    }
}