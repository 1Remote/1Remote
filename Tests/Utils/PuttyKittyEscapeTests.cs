using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using _1RM.Model.ProtocolRunner.Default;
using _1RM.Utils.PuTTY.Model;
using Xunit;

namespace Tests.Utils
{
    /// <summary>
    /// Kitty session files percent-escape values but putty registry stores values raw,
    /// so the import must decode the keys putty reads without decoding.
    /// </summary>
    public class PuttyKittyEscapeTests
    {
        // the app name const is internal, debug builds use "1Remote_Debug" and tests only run in debug
        private const string SessionId = "1Remote_Debug_PuttyKittyEscapeTests";

        private static string WriteKittyFile(params string[] lines)
        {
            var path = Path.Combine(Path.GetTempPath(), $"1rm_test_{Guid.NewGuid():N}.ini");
            var sb = new StringBuilder();
            foreach (var line in lines)
                sb.AppendLine(line);
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            return path;
        }

        private static string GetOptionValue(PuttyConfig config, string key)
        {
            var opt = config.Options.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.Ordinal));
            Assert.True(opt != null, $"option {key} not found");
            return (string)opt!.Value;
        }

        [Fact]
        public void ApplyOverwriteSessionDecodesPortForwardings()
        {
            var path = WriteKittyFile(@"PortForwardings\L8888=10.0.0.1%3A80\");
            try
            {
                var config = new PuttyConfig(SessionId);
                config.ApplyOverwriteSession(path);
                Assert.Equal(@"L8888=10.0.0.1:80", GetOptionValue(config, "PortForwardings"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void ApplyOverwriteSessionDecodesLineCodePage()
        {
            var path = WriteKittyFile(@"LineCodePage\ISO-8859-1%3A1998%20(Latin-1,%20West%20Europe)\");
            try
            {
                var config = new PuttyConfig(SessionId);
                config.ApplyOverwriteSession(path);
                Assert.Equal("ISO-8859-1:1998 (Latin-1, West Europe)", GetOptionValue(config, "LineCodePage"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void ApplyOverwriteSessionKeepsInvalidSequences()
        {
            // %2Q has no hex pair and the trailing % is incomplete, both must stay literal
            var path = WriteKittyFile(@"PortForwardings\L8080=10.0.0.1%2Q%3A9999%\");
            try
            {
                var config = new PuttyConfig(SessionId);
                config.ApplyOverwriteSession(path);
                Assert.Equal(@"L8080=10.0.0.1%2Q:9999%", GetOptionValue(config, "PortForwardings"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void ApplyOverwriteSessionKeepsRawColonFromLegacyFile()
        {
            var path = WriteKittyFile(@"PortForwardings\L8888=10.0.0.1:80\");
            try
            {
                var config = new PuttyConfig(SessionId);
                config.ApplyOverwriteSession(path);
                Assert.Equal(@"L8888=10.0.0.1:80", GetOptionValue(config, "PortForwardings"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void ApplyOverwriteSessionLeavesOtherKeysUntouched()
        {
            // keys outside the whitelist may carry literal percent text and must stay verbatim
            var path = WriteKittyFile(@"RemoteCommand\cd /tmp%3A ls\");
            try
            {
                var config = new PuttyConfig(SessionId);
                config.ApplyOverwriteSession(path);
                Assert.Equal(@"cd /tmp%3A ls", GetOptionValue(config, "RemoteCommand"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void PuttyRunnerLineCodePageIsNotEscaped()
        {
            // skip the ctor, it loads theme pack uris which need a running wpf application
            var runner = (PuttyRunner)RuntimeHelpers.GetUninitializedObject(typeof(PuttyRunner));
            var field = typeof(PuttyRunner).GetField("_lineCodePage", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.True(field != null, "field _lineCodePage not found");
            field!.SetValue(runner, "ISO-8859-1:1998 (Latin-1, West Europe)");
            Assert.Equal("ISO-8859-1:1998 (Latin-1, West Europe)", runner.GetLineCodePage());
        }

        [Fact]
        public void PuttyConfigProxyTelnetCommandDefaultIsRaw()
        {
            var config = new PuttyConfig(SessionId);
            Assert.Equal("connect %host %port\\n", GetOptionValue(config, "ProxyTelnetCommand"));
        }
    }
}
