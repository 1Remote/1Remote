using System.Windows;
using System.Windows.Input;
using _1RM.Service.Locality;
using _1RM.View.Utils.MaskAndPop;
using Shawn.Utils.Wpf;

namespace _1RM.View.Editor
{
    public class AddressPopupDialogViewModel : PopupBase
    {
        public string Title { get; set; } = "";

        private string _address = "";
        public string Address
        {
            get => _address;
            set
            {
                if (SetAndNotifyIfChanged(ref _address, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        private string _port = "";
        public string Port
        {
            get => _port;
            set
            {
                if (SetAndNotifyIfChanged(ref _port, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public AddressPopupDialogViewModel()
        {
        }

        protected override void OnViewLoaded()
        {
            base.OnViewLoaded();
            if (View is AddressPopupDialogView v)
            {
                v.TbAddress.Focus();
                var text = v.TbAddress.Text ?? "";
                // For IPv4 addresses, select the portion that follows the final '.' (i.e. the fourth octet).
                if (System.Net.IPAddress.TryParse(text, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    int lastDot = text.LastIndexOf('.');
                    if (lastDot >= 0 && lastDot < text.Length - 1)
                    {
                        v.TbAddress.Select(lastDot + 1, text.Length - (lastDot + 1));
                        return;
                    }
                }
                // For non-IPv4 addresses (hostnames or empty), select all
                v.TbAddress.SelectAll();
            }
        }


        private RelayCommand? _cmdOK;
        public RelayCommand CmdOK
        {
            get
            {
                return _cmdOK ??= new RelayCommand((o) =>
                {
                    this.RequestClose(true);
                }, o => !string.IsNullOrWhiteSpace(Address) && int.TryParse(Port, out int p) && p is >= 1 and <= 65535);
            }
        }


        private RelayCommand? _cmdQuit;
        public RelayCommand CmdQuit
        {
            get
            {
                return _cmdQuit ??= new RelayCommand((o) =>
                {
                    this.RequestClose(false);
                });
            }
        }
    }
}
