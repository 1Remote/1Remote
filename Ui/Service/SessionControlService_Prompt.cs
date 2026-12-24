using System.Collections.Concurrent;
using System.Threading.Tasks;
using _1RM.Model.Protocol.Base;
using _1RM.View.Editor;
using _1RM.View.Utils;
using Stylet;

namespace _1RM.Service
{
    public partial class SessionControlService
    {
        // Cache of the most recent input values for each session ID (retained while the app is running)
        private static readonly ConcurrentDictionary<string, (string Address, string Port)> _lastPromptAddressCache = new();

        private static async Task<(string Address, string Port)?> PromptForTargetAddressAsync(
            ProtocolBaseWithAddressPort protocol,
            Credential baseCredential)
        {
            // If a cache exists, use its value; otherwise, use the value from the profile (or assignCredential) as the initial value
            var initialAddress = baseCredential.Address;
            var initialPort = baseCredential.Port;

            if (!string.IsNullOrEmpty(protocol.Id) && _lastPromptAddressCache.TryGetValue(protocol.Id, out var cached))
            {
                if (!string.IsNullOrEmpty(cached.Address))
                    initialAddress = cached.Address;
                if (!string.IsNullOrEmpty(cached.Port))
                    initialPort = cached.Port;
            }

            // If the port is empty, use the protocol's default port
            if (string.IsNullOrWhiteSpace(initialPort))
            {
                initialPort = protocol.Port;
            }

            var dlg = new AddressPopupDialogViewModel
            {
                Title = $"[{protocol.ProtocolDisplayName}] {protocol.DisplayName}",
                Address = initialAddress ?? "",
                Port = initialPort ?? ""
            };

            Execute.OnUIThreadSync(() =>
            {
                MaskLayerController.ShowWindowWithMask(dlg);
            });

            if (await dlg.WaitDialogResult() == true)
            {
                var resultAddress = dlg.Address?.Trim() ?? "";
                var resultPort = dlg.Port?.Trim() ?? "";

                // Update the cache so that the values are preset the next time the same session is opened
                if (!string.IsNullOrEmpty(protocol.Id) && !string.IsNullOrEmpty(resultAddress))
                {
                    _lastPromptAddressCache[protocol.Id] = (resultAddress, resultPort);
                }

                return (resultAddress, resultPort);
            }

            return null;
        }
    }
}
