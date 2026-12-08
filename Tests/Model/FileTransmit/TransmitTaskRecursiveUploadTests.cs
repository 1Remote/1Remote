using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using _1RM.Model.Protocol.FileTransmit.Transmitters;
using _1RM.Model.Protocol.FileTransmit.Transmitters.TransmissionController;
using _1RM.View.Host.ProtocolHosts;
using Shawn.Utils.Interface;
using Xunit;

namespace Tests.Model.FileTransmit
{
    /// <summary>
    /// issue 1147: dropping a folder from the explorer must upload it with its
    /// directory structure, not flatten every file into the current remote folder.
    /// </summary>
    public class TransmitTaskRecursiveUploadTests
    {
        private sealed class StubLanguageService : ILanguageService
        {
            public void AddXamlLanguageResources(string code, string fullName) { }
            public string Translate(Enum e) => e.ToString();
            public string Translate(string key) => key;
            public string Translate(string key, params object[] parameters) => key;
        }

        private sealed class StubTransmitter : ITransmitter
        {
            public Task Conn() => Task.CompletedTask;
            public bool IsConnected() => true;
            public ITransmitter Clone() => this;
            public Task<RemoteItem?> Get(string path) => Task.FromResult<RemoteItem?>(null);
            public Task<List<RemoteItem>> ListDirectoryItems(string path) => Task.FromResult(new List<RemoteItem>());
            public Task<bool> Exists(string path) => Task.FromResult(false);
            public Task Delete(string path) => Task.CompletedTask;
            public Task Delete(RemoteItem item) => Task.CompletedTask;
            public Task CreateDirectory(string path) => Task.CompletedTask;
            public Task RenameFile(string path, string newPath) => Task.CompletedTask;
            public Task UploadFile(string localFilePath, string saveToRemotePath, Action<ulong> writeCallBack, CancellationToken cancellationToken) => Task.CompletedTask;
            public Task DownloadFile(string remoteFilePath, string saveToLocalPath, Action<ulong> readCallBack, CancellationToken cancellationToken) => Task.CompletedTask;
            public void Release() { }
        }

        private static string CreateLocalTree()
        {
            var root = Path.Combine(Path.GetTempPath(), "1rm_test_1147_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "sub", "deep"));
            Directory.CreateDirectory(Path.Combine(root, "empty"));
            File.WriteAllText(Path.Combine(root, "a.txt"), "a");
            File.WriteAllText(Path.Combine(root, "sub", "b.txt"), "b");
            File.WriteAllText(Path.Combine(root, "sub", "deep", "c.txt"), "c");
            return root;
        }

        [Fact]
        public void GetUploadablePathsKeepsFilesAndFoldersAsIs()
        {
            var dir = CreateLocalTree();
            try
            {
                var file = Path.Combine(dir, "a.txt");
                var missing = Path.Combine(dir, "not_exist.txt");
                var paths = VmFileTransmitHost.GetUploadablePaths(new[] { file, dir, missing });
                Assert.Equal(new[] { file, dir }, paths);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task UploadScanKeepsDirectoryStructure()
        {
            var root = CreateLocalTree();
            try
            {
                var top = new DirectoryInfo(root);
                var task = new TransmitTask(new StubLanguageService(), new StubTransmitter(), "conn", "/dest", null, new[] { top });

                // _trans is normally set in StartTransmitAsync, ScanTransmitItems asserts it in debug builds
                var transField = typeof(TransmitTask).GetField("_trans", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.True(transField != null, "field _trans not found");
                transField!.SetValue(task, new StubTransmitter());

                var scanMethod = typeof(TransmitTask).GetMethod("ScanTransmitItems", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.True(scanMethod != null, "method ScanTransmitItems not found");
                await (Task)scanMethod!.Invoke(task, null)!;

                // the dropped folder keeps its own name under the remote destination
                var topName = top.Name;
                var dirs = new HashSet<string> { $"/dest/{topName}", $"/dest/{topName}/sub", $"/dest/{topName}/empty", $"/dest/{topName}/sub/deep" };
                var files = new HashSet<string> { $"/dest/{topName}/a.txt", $"/dest/{topName}/sub/b.txt", $"/dest/{topName}/sub/deep/c.txt" };

                var items = task.Items;
                Assert.Equal(7, items.Count);
                foreach (var item in items)
                {
                    if (dirs.Contains(item.DstPath))
                    {
                        Assert.True(item.IsDirectory, $"{item.DstPath} must be a directory item");
                    }
                    else
                    {
                        Assert.True(files.Contains(item.DstPath), $"unexpected dst {item.DstPath}");
                        Assert.False(item.IsDirectory, $"{item.DstPath} must be a file item");
                    }
                }

                // parents must be queued before children so remote folders get created in order
                var dsts = items.Select(x => x.DstPath).ToList();
                foreach (var item in items)
                {
                    var parent = item.DstPath.Substring(0, item.DstPath.LastIndexOf('/'));
                    if (dirs.Contains(parent))
                        Assert.True(dsts.IndexOf(parent) < dsts.IndexOf(item.DstPath), $"{parent} must be queued before {item.DstPath}");
                }
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}
