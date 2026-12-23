using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using _1RM.Model;
using _1RM.Model.Protocol;
using _1RM.Model.Protocol.Base;
using Shawn.Utils.Wpf;
using Shawn.Utils.Wpf.FileSystem;
using Shawn.Utils.WpfResources.Theme.Styles;

namespace _1RM.View.Editor
{
    /// <summary>
    /// AddressPopupDialogView.xaml 的交互逻辑
    /// </summary>
    public partial class AddressPopupDialogView : WindowChromeBase
    {
        public AddressPopupDialogView()
        {
            InitializeComponent();
            //PreviewKeyUp += (sender, e) =>
            //{
            //    if (e.Key == Key.Escape)
            //    {
            //        BtnQuit.Command.Execute(null);
            //    }
            //};
        }
    }
}
