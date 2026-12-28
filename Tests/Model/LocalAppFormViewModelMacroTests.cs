using _1RM.Model.Protocol;
using _1RM.Model.Protocol.Base;
using _1RM.View.Editor.Forms;
using Xunit;

namespace Tests.Model
{
    /// <summary>
    /// CheckMacroRequirement() must also run when an existing argument's Value is
    /// edited, otherwise the matching connection input fields stay hidden until
    /// the argument list itself changes.
    /// </summary>
    public class LocalAppFormViewModelMacroTests
    {
        [Fact]
        public void EditingArgumentValue_WithHostMacro_RevealsHostField()
        {
            var localApp = new LocalApp();
            var arg = new AppArgument();
            localApp.ArgumentList.Add(arg);
            var vm = new LocalAppFormViewModel(localApp);
            Assert.False(vm.RequiredHostName);

            arg.Value = ProtocolBaseWithAddressPort.MACRO_HOST_NAME;

            Assert.True(vm.RequiredHostName,
                "typing the hostname macro into an argument must show the Hostname field at once");
        }

        [Fact]
        public void EditingArgumentValue_RemovingMacro_HidesHostField()
        {
            var localApp = new LocalApp();
            var arg = new AppArgument();
            arg.Value = ProtocolBaseWithAddressPort.MACRO_HOST_NAME;
            localApp.ArgumentList.Add(arg);
            var vm = new LocalAppFormViewModel(localApp);
            Assert.True(vm.RequiredHostName);

            arg.Value = "static text";

            Assert.False(vm.RequiredHostName,
                "removing the macro from the argument must hide the Hostname field again");
        }

        [Fact]
        public void AddingArgument_WithPortMacro_StillRevealsPortField()
        {
            var localApp = new LocalApp();
            var vm = new LocalAppFormViewModel(localApp);

            localApp.ArgumentList.Add(new AppArgument { Value = ProtocolBaseWithAddressPort.MACRO_PORT });

            Assert.True(vm.RequiredPort,
                "the pre-existing add-argument path must keep working");
        }
    }
}
