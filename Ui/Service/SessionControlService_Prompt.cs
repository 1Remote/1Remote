using System.Collections.Concurrent;
using System.Threading.Tasks;
using _1RM.Model.Protocol;
using _1RM.Model.Protocol.Base;
using _1RM.Utils;
using _1RM.View.Editor;
using _1RM.View.Utils;
using Stylet;

namespace _1RM.Service
{
    public partial class SessionControlService
    {
        // セッションIDごとの直近入力値キャッシュ（アプリ起動中保持）
        private static readonly ConcurrentDictionary<string, (string Address, string Port)> _lastPromptAddressCache = new();

        private static async Task<(string Address, string Port)?> PromptForTargetAddressAsync(
            ProtocolBaseWithAddressPort protocol,
            Credential baseCredential)
        {
            // キャッシュがあれば前回値、なければプロファイル（または assignCredential）の値を初期値にする
            var initialAddress = baseCredential.Address;
            var initialPort = baseCredential.Port;

            if (!string.IsNullOrEmpty(protocol.Id) && _lastPromptAddressCache.TryGetValue(protocol.Id, out var cached))
            {
                if (!string.IsNullOrEmpty(cached.Address))
                    initialAddress = cached.Address;
                if (!string.IsNullOrEmpty(cached.Port))
                    initialPort = cached.Port;
            }

            // ポートが空の場合はプロトコルのデフォルトポートを補完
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

                // 次回同じセッションを開いたときにプリセットされるようキャッシュを更新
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
