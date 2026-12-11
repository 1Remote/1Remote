using _1RM.Model;
using _1RM.Model.Protocol;
using _1RM.Service.Locality;
using _1RM.Utils;
using _1RM.Utils.RdpFile;
using _1RM.Utils.WindowsApi;
using MSTSCLib;
using Shawn.Utils;
using Shawn.Utils.Wpf;
using Shawn.Utils.WpfResources.Theme.Styles;
using Stylet;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using Color = System.Drawing.Color;
using Timer = System.Timers.Timer;

namespace _1RM.View.Host.ProtocolHosts
{
    internal static class AxMsRdpClient9NotSafeForScriptingExAdd
    {
        public static void SetExtendedProperty(this AxHost axHost, string propertyName, object value)
        {
            try
            {
                ((IMsRdpExtendedSettings)axHost.GetOcx()).set_Property(propertyName, ref value);
            }
            catch (Exception e)
            {
                SimpleLogHelper.Error(e);
            }
        }
    }

    internal class AxMsRdpClient9NotSafeForScriptingEx : AxMSTSCLib.AxMsRdpClient9NotSafeForScripting
    {
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            // Falsifying the response to WM_GETOBJECT to resolve issue #1053 that the RDP client to crash when using the word capture feature
            if (m.Msg == Win32Api.WM_GETOBJECT)
            {
                m.Result = (IntPtr)(-1); // Setting it to IntPtr.Zero (or 0) did not resolve the issue.
                               // Setting it experimentally to 1 or -1 solved the problem, though I cannot explain why.
                return;
            }
            // Fix for the missing focus issue on the rdp client component
            if (m.Msg == Win32Api.WM_MOUSEACTIVATE)
            {
                if (!this.ContainsFocus)
                {
                    SimpleLogHelper.Debug("AxMsRdpClient9NotSafeForScriptingEx.WndProc: Focus");
                    this.Focus();
                }
            }
            base.WndProc(ref m);
        }
    }


    public sealed partial class AxMsRdpClient09Host : HostBase, IDisposable
    {
        private AxMsRdpClient9NotSafeForScriptingEx? _rdpClient = null;
        //private readonly DataSourceBase? _dataSource;
        private readonly RDP _rdpSettings;
        /// <summary>
        /// system scale factor, 100 = 100%, 200 = 200%, refreshed at init and before every resolution send
        /// 系统主屏缩放比，100 = 100%、200 = 200%，init 时和每次发分辨率前刷新
        /// </summary>
        private uint _primaryScaleFactor = 100;
        /// <summary>
        /// the ocx control reported Connected in the current init round, InitRdp clears it; resizes are gated on it
        /// 本轮 init 里 OCX 控件报过 Connected（InitRdp 清零），是允许 resize 的门槛
        /// </summary>
        private bool _rdpClientConnected = false;
        /// <summary>
        /// the ocx ever reported Connected in this instance, never reset; auto reconnect is gated on it
        /// OCX 控件自本实例创建以来报过 Connected（比登录完成更早的时刻），永不重置；自动重连的资格门槛
        /// </summary>
        private bool _everConnected = false;

        /// <summary>
        /// set while the control is busy with its own auto reconnect (its "Reconnecting" screen)
        /// 控件正在走它自己的自动重连流程（显示 Reconnecting 画面）时为 true
        /// </summary>
        private volatile bool _controlAutoReconnectInProgress = false;
        /// <summary>
        /// set when the user cancelled that screen: stop unless another address answers
        /// 用户取消了那个 Reconnecting 画面：除非换地址能连上，否则就此停止
        /// </summary>
        private volatile bool _stopIfNoAddressFound = false;
        /// <summary>
        /// set by Dispose(): no reconnect may start afterwards
        /// Dispose() 已调用，之后不许再发起任何重连
        /// </summary>
        private volatile bool _isDisposed = false;

        /// <summary>
        /// the login watch timer: after login it checks every 300ms whether the session size caught up, at most one minute
        /// 登录后的看护定时器：登录完成起每 300ms 检查会话尺寸是否跟上，最多跑 1 分钟
        /// </summary>
        private readonly System.Timers.Timer _loginResizeTimer;
        /// <summary>
        /// when login completed, the base of the watch one-minute deadline; MinValue means not watching
        /// 登录完成时刻，看护 1 分钟死线的基准；MinValue 表示看护不在跑
        /// </summary>
        private DateTime _lastLoginTime = DateTime.MinValue;

        /// <summary>
        /// guards the dispose sequence of the rdp control
        /// 保护 rdp 控件销毁流程的锁
        /// </summary>
        private readonly object _rdpClientDisposeLock = new object();

        /// <summary>
        /// mstscax deadlocks when a connected control is torn down directly, so Dispose() disconnects first and the control is released from OnDisconnected
        /// 直接析构连着的 mstscax 控件会三方死锁，所以 Dispose() 先断开，控件等 OnDisconnected 再释放
        /// </summary>
        private const int DISPOSE_DISCONNECT_WAIT_MS = 3000;
        /// <summary>
        /// Dispose() was called, the control is released only after the disconnect arrives
        /// Dispose() 已调用，等断开事件到了才释放控件
        /// </summary>
        private volatile bool _disposeWaitingDisconnect = false;
        /// <summary>
        /// forces the release if the disconnect event never arrives
        /// 断开事件迟迟不来时由它兜底强制释放
        /// </summary>
        private readonly Timer _disposeFallbackTimer = new Timer(DISPOSE_DISCONNECT_WAIT_MS) { Enabled = false, AutoReset = false };


        public static AxMsRdpClient09Host Create(RDP rdp, double width = 0, double height = 0)
        {
            AxMsRdpClient09Host? view = null;
            Execute.OnUIThreadSync(() =>
            {
                view = new AxMsRdpClient09Host(rdp, width, height);
            });
            return view!;
        }

        private AxMsRdpClient09Host(RDP rdp, double width = 0, double height = 0) : base(rdp, true)
        {
            InitializeComponent();


            MenuItems.Add(new System.Windows.Controls.Separator());
            MenuItems.Add(new System.Windows.Controls.MenuItem()
            {
                Header = "Ctrl + Alt + Del",
                Command = new RelayCommand((o) =>
                {
                    if (_rdpClient != null)
                    {
                        _rdpClient.Focus();
                        new MsRdpClientNonScriptableWrapper(_rdpClient.GetOcx()).SendKeys(
                            new int[] { 0x1d, 0x38, 0x53, 0x53, 0x38, 0x1d },
                            new bool[] { false, false, false, true, true, true, });
                    }
                }, o => HasConnected)
            });

            GridMessageBox.Visibility = Visibility.Collapsed;
            GridLoading.Visibility = Visibility.Visible;

            _rdpSettings = rdp;

            _loginResizeTimer = new Timer(300) { Enabled = false, AutoReset = false };
            _loginResizeTimer.Elapsed += (sender, args) =>
            {
                try
                {
                    var aligned = true;
                    Execute.OnUIThreadSync(() =>
                    {
                        // read the layout state and the control size on the ui thread, they are not thread safe
                        if (ShouldSkipResizeForUnarrangedControl(RdpHost.ActualWidth, RdpHost.ActualHeight))
                        {
                            aligned = false;
                            return;
                        }
                        var nw = (uint)(_rdpClient?.Width ?? 0);
                        var nh = (uint)(_rdpClient?.Height ?? 0);
                        // a fullscreen session talks in raw screen pixels, the window trim does not apply there
                        var expectedH = ExpectedSessionHeight(_rdpClient?.FullScreen == true, nw, nh, _primaryScaleFactor, ColorAndBrushHelper.ColorIsTransparent(_rdpSettings.ColorHex));
                        var msSinceSent = (DateTime.Now - _lastUpdateSessionDisplayTime).TotalMilliseconds;
                        switch (DecideLoginTick(_sessionSizeW, _sessionSizeH, _isUpdateSessionDisplayAnswered, nw, expectedH, _forcedDisplayChangesAfterLogin, _nudgedDisplayChangesAfterLogin, msSinceSent, _pingPongCount, _primaryScaleFactor, _hasSeenSessionSizeReport, _hasFailedPendingSend, _retriedDisplayChangesAfterLogin))
                        {
                            case nameof(LoginTickAction.Force):
                                // the session can silently drop a display change right after login, resend unconditionally
                                _forcedDisplayChangesAfterLogin--;
                                SetRdpResolution(nw, expectedH, true);
                                aligned = false;
                                break;
                            case nameof(LoginTickAction.Nudge):
                                // sent but the session has not applied it yet: nudge it again once per second
                                _nudgedDisplayChangesAfterLogin--;
                                SetRdpResolution(nw, expectedH, true);
                                aligned = false;
                                break;
                            case nameof(LoginTickAction.Retry):
                                // a previous send was refused; the same change goes out again until it is accepted
                                _retriedDisplayChangesAfterLogin--;
                                SetRdpResolution(nw, expectedH, true);
                                aligned = false;
                                break;
                            case nameof(LoginTickAction.Wait):
                                aligned = false;
                                break;
                            case nameof(LoginTickAction.ClampStop):
                                // the session keeps clamping our request, adopt its size and stop the login watch
                                SimpleLogHelper.DebugWarning(@"RDP Host: the session clamps the display change, stop the login watch");
                                aligned = true;
                                break;
                            case nameof(LoginTickAction.Aligned):
                                aligned = true;
                                break;
                            default:
                                aligned = false;
                                break;
                        }
                    });
                    if (aligned == false)
                    {
                        SimpleLogHelper.DebugInfo(@"_loginResizeTimer: the session size is not synced yet, keep watching");
                        ReSizeRdpToControlSize();
                    }
                    else
                    {
                        _lastLoginTime = DateTime.MinValue;
                    }
                }
                finally
                {
                    // no Stop() and no Interval change at tick entry: with AutoReset=false the framework
                    // already disabled itself, and setting Interval here would reschedule the dead callback
                    try
                    {
                        if (DateTime.Now < _lastLoginTime.AddMinutes(1))
                        {
                            _loginResizeTimer.Interval = 300;
                            _loginResizeTimer.Start();
                        }
                        else
                        {
                            SimpleLogHelper.DebugWarning($@"_loginResizeTimer stop");
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                        // the host disposed the timer while this tick was in flight, nothing to restart
                    }
                }
            };

            // the control never reported the disconnect: release it anyway instead of leaking a connected session
            _disposeFallbackTimer.Elapsed += (_, _) => Execute.OnUIThread(() =>
            {
                if (_disposeWaitingDisconnect == false) return;
                SimpleLogHelper.Debug($"RDP Host: no OnDisconnected within {DISPOSE_DISCONNECT_WAIT_MS}ms, dispose the control anyway");
                Status = ProtocolHostStatus.Disconnected;
                Dispose();
            });

            InitRdp(width, height);
            // the dpi change subscription lives in CreateRdpClient (idempotent -=/+= pair),
            // which InitRdp has just run, so adding it here again would double-subscribe
        }

        ~AxMsRdpClient09Host()
        {
            SimpleLogHelper.Debug($"Release {this.GetType().Name}({this.GetHashCode()})");
            Dispose();
        }

        public void Dispose()
        {
            // only reconnects are blocked here, this method still releases the control
            _isDisposed = true;
            // unconditional and idempotent: after the timers are disposed, any late SizeChanged
            // or Elapsed must not touch them again (the 3s fallback path skips the normal teardown)
            ParentWindowResize_StopWatch();
            if (_rdpClient != null && (Status == ProtocolHostStatus.Connecting || Status == ProtocolHostStatus.Connected))
            {
                // a second Disconnect() on the disconnecting control fails, and must not end in a direct dispose either
                if (_disposeWaitingDisconnect) return;
                try
                {
                    _disposeWaitingDisconnect = true;
                    _resizeEndTimer?.Stop();
                    _loginResizeTimer?.Stop();
                    SimpleLogHelper.Debug($"RDP Host: disconnect the live session before dispose, wait up to {DISPOSE_DISCONNECT_WAIT_MS}ms for OnDisconnected");
                    Execute.OnUIThreadSync(() => _rdpClient?.Disconnect());
                    _disposeFallbackTimer.Start();
                    return;
                }
                catch (Exception e)
                {
                    // the disconnect could not be sent (no UI thread left, or the control refused it): dispose right here like before
                    SimpleLogHelper.Error(e);
                }
            }
            _disposeFallbackTimer.Stop();
            SimpleLogHelper.Debug($"Disposing {this.GetType().Name}({this.GetHashCode()})");
            _resizeEndTimer?.Dispose();
            _loginResizeTimer?.Dispose();
            RdpClientDispose();
            SimpleLogHelper.Debug($"Dispose done {this.GetType().Name}({this.GetHashCode()})");
        }

        private void OnScreenResolutionChanged()
        {
            lock (_rdpClientDisposeLock)
            {
                // 全屏模式下客户端机器发生了屏幕分辨率改变，则将RDP还原到窗口模式（仿照 MSTSC 的逻辑）
                if (_rdpClient?.FullScreen == true)
                {
                    Execute.OnUIThread(() =>
                    {
                        _rdpClient?.FullScreen = false;
                    });
                }
            }
        }

        /// <summary>
        /// init server connection info: user name\ psw \ port \ LoadBalanceInfo...
        /// </summary>
        private void RdpInitServerInfo()
        {
            #region server info
            Debug.Assert(_rdpClient != null); if (_rdpClient == null) return;
            // server connection info: user name\ psw \ port ...
            _rdpClient.Server = _rdpSettings.Address;
            _rdpClient.Domain = _rdpSettings.Domain;
            _rdpClient.UserName = _rdpSettings.UserName;
            _rdpClient.AdvancedSettings2.RDPPort = _rdpSettings.GetPort();


            if (string.IsNullOrWhiteSpace(_rdpSettings.LoadBalanceInfo) == false)
            {
                var loadBalanceInfo = _rdpSettings.LoadBalanceInfo;
                if (loadBalanceInfo.Length % 2 == 1)
                    loadBalanceInfo += " ";
                loadBalanceInfo += "\r\n";
                var bytes = Encoding.UTF8.GetBytes(loadBalanceInfo);
                _rdpClient.AdvancedSettings2.LoadBalanceInfo = Encoding.Unicode.GetString(bytes);
            }



            var secured = (MSTSCLib.IMsTscNonScriptable)_rdpClient.GetOcx();
            secured.ClearTextPassword = UnSafeStringEncipher.DecryptOrReturnOriginalString(_rdpSettings.Password);
            _rdpClient.FullScreenTitle = _rdpSettings.DisplayName + " - " + _rdpSettings.SubTitle;

            #endregion server info
        }

        private void RdpInitStatic()
        {
            Debug.Assert(_rdpClient != null); if (_rdpClient == null) return;
            SimpleLogHelper.Debug("RDP Host: init Static");
            _rdpClient.AdvancedSettings2.EncryptionEnabled = 1;
            _rdpClient.AdvancedSettings5.EnableAutoReconnect = true;
            // setting PublicMode to false allows the saving of credentials, which prevents
            _rdpClient.AdvancedSettings6.PublicMode = false;
            _rdpClient.AdvancedSettings5.EnableWindowsKey = 1;
            _rdpClient.AdvancedSettings5.GrabFocusOnConnect = true;
            _rdpClient.AdvancedSettings2.keepAliveInterval = 1000 * 60 * 1; // 1000 = 1000 ms
            _rdpClient.AdvancedSettings2.overallConnectionTimeout = 600; // The new time, in seconds. The maximum value is 600, which represents 10 minutes.

            // enable CredSSP, will use CredSsp if the client supports.
            _rdpClient.AdvancedSettings9.EnableCredSspSupport = true;

            //- 0: If server authentication fails, connect to the computer without warning (Connect and don't warn me)
            //- 1: If server authentication fails, don't establish a connection (Don't connect)
            //- 2: If server authentication fails, show a warning and allow me to connect or refuse the connection (Warn me)
            //- 3: No authentication requirement specified.
            _rdpClient.AdvancedSettings9.AuthenticationLevel = 0;

            // ref: https://docs.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings6-connecttoadministerserver
            _rdpClient.AdvancedSettings7.ConnectToAdministerServer = _rdpSettings.IsAdministrativePurposes == true;
        }

        private void CreateRdpClient()
        {
            lock (_rdpClientDisposeLock)
            {
                _controlAutoReconnectInProgress = false;
                _rdpClient = new AxMsRdpClient9NotSafeForScriptingEx();

                SimpleLogHelper.Debug("RDP Host: init new AxMsRdpClient9NotSafeForScriptingEx()");

                ((System.ComponentModel.ISupportInitialize)(_rdpClient)).BeginInit();
                _rdpClient.Dock = DockStyle.Fill;
                _rdpClient.Enabled = true;
                _rdpClient.BackColor = Color.Black;
                // set call back
                _rdpClient.OnRequestGoFullScreen += (sender, args) =>
                {
                    SimpleLogHelper.Debug("RDP Host:  OnRequestGoFullScreen");
                    OnGoToFullScreenRequested();
                };
                _rdpClient.OnRequestLeaveFullScreen += (sender, args) =>
                {
                    SimpleLogHelper.Debug("RDP Host:  OnRequestLeaveFullScreen");
                    OnConnectionBarRestoreWindowCall();
                };
                _rdpClient.OnRequestContainerMinimize += (sender, args) =>
                {
                    SimpleLogHelper.Debug("RDP Host:  OnRequestContainerMinimize");
                    if (ParentWindow is FullScreenWindowView)
                    {
                        ParentWindow.WindowState = WindowState.Minimized;
                    }
                };
                _rdpClient.OnDisconnected += OnRdpClientDisconnected;
                _rdpClient.OnConfirmClose += (sender, args) =>
                {
                    // invoke in the full screen mode.
                    SimpleLogHelper.Debug("RDP Host:  RdpOnConfirmClose");
                    base.OnClosed?.Invoke(base.ConnectionId);
                };
                _rdpClient.OnConnected += OnRdpClientConnected;
                _rdpClient.OnLoginComplete += OnRdpClientLoginComplete;
                // the only signal that the session really applied a display change, a clean call does not imply it
                _rdpClient.OnRemoteDesktopSizeChange += OnRdpClientRemoteDesktopSizeChange;
                // the control reconnects by itself and shows its own screen
                // reason 1 afterwards means the user cancelled that screen
                _rdpClient.OnAutoReconnecting += OnRdpClientAutoReconnecting;
                _rdpClient.OnAutoReconnected += OnRdpClientAutoReconnected;
                ((System.ComponentModel.ISupportInitialize)(_rdpClient)).EndInit();
                RdpHost.Child = _rdpClient;

                // RdpClientDispose unsubscribes on every teardown, so a reconnect loses the dpi change
                // response forever; the -=/+= pair keeps exactly one subscription alive after it
                GlobalEventHelper.OnScreenResolutionChanged -= OnScreenResolutionChanged;
                GlobalEventHelper.OnScreenResolutionChanged += OnScreenResolutionChanged;

                SimpleLogHelper.Debug("RDP Host: init CreateControl();");
                _rdpClient.CreateControl();
            }
        }

        private void RdpInitConnBar()
        {
            Debug.Assert(_rdpClient != null); if (_rdpClient == null) return;
            SimpleLogHelper.Debug("RDP Host: init conn bar");
            _rdpClient.AdvancedSettings6.DisplayConnectionBar = _rdpSettings.IsFullScreenWithConnectionBar == true;
            if (_rdpClient.AdvancedSettings6.DisplayConnectionBar)
            {
                _rdpClient.AdvancedSettings6.ConnectionBarShowPinButton = true;
                _rdpClient.AdvancedSettings6.PinConnectionBar = _rdpSettings.IsPinTheConnectionBarByDefault == true;
                _rdpClient.AdvancedSettings6.ConnectionBarShowMinimizeButton = true;
                _rdpClient.AdvancedSettings6.ConnectionBarShowRestoreButton = true;
            }
            _rdpClient.AdvancedSettings6.BitmapVirtualCache32BppSize = 48;
        }

        public void NotifyRedirectDeviceChange(int msg, IntPtr wParam, IntPtr lParam)
        {
            const int WM_DEVICECHANGE = 0x0219;

            /* from https://docs.microsoft.com/en-us/windows/win32/termserv/imsrdpclientnonscriptable-notifyredirectdevicechange
             *      https://learn.microsoft.com/en-us/windows/win32/devio/wm-devicechange
             * wParam case when msg == WM_DEVICECHANGE:
             * DBT_DEVNODES_CHANGED     0x0007      A device has been added to or removed from the system. param = 0
             * DBT_DEVICEARRIVAL        0x8000      A device or piece of media has been inserted and is now available. param = A pointer to a structure identifying the device inserted. 
             */
            SimpleLogHelper.Debug($"RDP: NotifyRedirectDeviceChange Receive(0x{msg:X}, 0x{wParam:X}, 0x{lParam:X})");
            if (msg == WM_DEVICECHANGE
                && _rdpClient != null
                && ((IMsRdpClientNonScriptable3)_rdpClient.GetOcx()).RedirectDynamicDevices)
            {
                new MsRdpClientNonScriptableWrapper(_rdpClient.GetOcx()).NotifyRedirectDeviceChange(wParam, lParam);
            }
        }

        private void RdpInitRedirect()
        {
            Debug.Assert(_rdpClient != null); if (_rdpClient == null) return;
            SimpleLogHelper.Debug("RDP Host: init Redirect");


            #region Redirect

            // open the dynamic drive channel only when drives or the device plugin is wanted, so a pre-rdp10 ocx, which cannot suppress drives per-drive, still honors the drives-off setting
            ((IMsRdpClientNonScriptable3)_rdpClient.GetOcx()).RedirectDynamicDrives = _rdpSettings.EnableDiskDrives == true || _rdpSettings.EnableRedirectDrivesPlugIn == true; // Specifies or retrieves whether dynamically attached Plug and Play (PnP) drives that are enumerated while in a session are available for redirection. https://docs.microsoft.com/en-us/windows/win32/termserv/imsrdpclientnonscriptable3-redirectdynamicdrives

            if (_rdpSettings.EnableDiskDrives == true || _rdpSettings.EnableRedirectDrivesPlugIn == true)
            {
                _rdpClient.AdvancedSettings9.RedirectDrives = true;
                // you must redirect disk drive if you want to redirect usb disk
                if (_rdpSettings.EnableRedirectDrivesPlugIn == true)
                {
                    ((IMsRdpClientNonScriptable3)_rdpClient.GetOcx()).RedirectDynamicDevices = true; // Specifies whether dynamically attached PnP devices that are enumerated while in a session are available for redirection. https://docs.microsoft.com/en-us/windows/win32/termserv/imsrdpclientnonscriptable3-redirectdynamicdevices
                    RedirectDevice();
                }
            }

            // disable local disk
            if (_rdpSettings.EnableDiskDrives == false)
            {
                // the drive collection exists on the rdp10 ocx only, hard-casting killed the whole init on older clients like server 2012 r2
                var ocx = _rdpClient.GetOcx() as MSTSCLib.IMsRdpClientNonScriptable7;
                if (ocx == null)
                    SimpleLogHelper.Debug("RDP Host: no IMsRdpClientNonScriptable7 on this ocx, skip the per-drive suppression");
                else
                {
                    ocx.DriveCollection.RescanDrives(false);
                    for (int i = 0; i < ocx.DriveCollection.DriveCount; i++)
                    {
                        ocx.DriveCollection.DriveByIndex[(uint)i].RedirectionState = false;
                    }
                }
            }


            _rdpClient.AdvancedSettings9.RedirectClipboard = _rdpSettings.EnableClipboard == true;
            _rdpClient.AdvancedSettings9.RedirectPrinters = _rdpSettings.EnablePrinters == true;
            _rdpClient.AdvancedSettings9.RedirectPOSDevices = _rdpSettings.EnablePorts == true;
            _rdpClient.AdvancedSettings9.RedirectSmartCards = _rdpSettings.EnableSmartCardsAndWinHello == true;


            if (_rdpSettings.EnableKeyCombinations == true)
            {
                // - 0 Apply key combinations only locally at the client computer.
                // - 1 Apply key combinations at the remote server.
                // - 2 Apply key combinations to the remote server only when the client is running in full-screen mode. This is the default value.
                _rdpClient.SecuredSettings3.KeyboardHookMode = 1;
            }
            else
            {
                _rdpClient.SecuredSettings3.KeyboardHookMode = 0;
            }

            if (_rdpSettings.AudioRedirectionMode == EAudioRedirectionMode.RedirectToLocal)
            {
                // - 0 (Audio redirection is enabled and the option for redirection is "Bring to this computer". This is the default mode.)
                // - 1 (Audio redirection is enabled and the option is "Leave at remote computer". The "Leave at remote computer" option is supported only when connecting remotely to a host computer that is running Windows Vista. If the connection is to a host computer that is running Windows Server 2008, the option "Leave at remote computer" is changed to "Do not play".)
                // - 2 (Audio redirection is enabled and the mode is "Do not play".)
                _rdpClient.SecuredSettings3.AudioRedirectionMode = 0;

                // Only set AudioQuality Moode when AudioRedirectionMode == RedirectToLocal
                if (_rdpSettings.AudioQualityMode == EAudioQualityMode.Dynamic)
                {
                    // - 0 Dynamic audio quality. This is the default audio quality setting. The server dynamically adjusts audio output quality in response to network conditions and the client and server capabilities.
                    // - 1 Medium audio quality. The server uses a fixed but compressed format for audio output.
                    // - 2 High audio quality. The server provides audio output in uncompressed PCM format with lower processing overhead for latency.
                    _rdpClient.AdvancedSettings8.AudioQualityMode = 0;
                }
                else if (_rdpSettings.AudioQualityMode == EAudioQualityMode.Medium)
                {
                    // - 1 Medium audio quality. The server uses a fixed but compressed format for audio output.
                    _rdpClient.AdvancedSettings8.AudioQualityMode = 1;
                }
                else if (_rdpSettings.AudioQualityMode == EAudioQualityMode.High)
                {
                    // - 2 High audio quality. The server provides audio output in uncompressed PCM format with lower processing overhead for latency.
                    _rdpClient.AdvancedSettings8.AudioQualityMode = 2;
                }

            }
            else if (_rdpSettings.AudioRedirectionMode == EAudioRedirectionMode.LeaveOnRemote)
            {
                // - 1 (Audio redirection is enabled and the option is "Leave at remote computer". The "Leave at remote computer" option is supported only when connecting remotely to a host computer that is running Windows Vista. If the connection is to a host computer that is running Windows Server 2008, the option "Leave at remote computer" is changed to "Do not play".)
                _rdpClient.SecuredSettings3.AudioRedirectionMode = 1;
            }
            else if (_rdpSettings.AudioRedirectionMode == EAudioRedirectionMode.Disabled)
            {
                // - 2 Disable sound redirection; do not play sounds at the server.
                _rdpClient.SecuredSettings3.AudioRedirectionMode = 2;
            }

            if (_rdpSettings.EnableAudioCapture == true)
            {
                // indicates whether the default audio input device is redirected from the client to the remote session
                _rdpClient.AdvancedSettings8.AudioCaptureRedirectionMode = true;
            }
            else
            {
                _rdpClient.AdvancedSettings8.AudioCaptureRedirectionMode = false;
            }
            #endregion Redirect
        }


        public void RedirectDevice()
        {
            var ocx = _rdpClient?.GetOcx() as MSTSCLib.IMsRdpClientNonScriptable7;
            if (ocx == null)
                return;

            // Collect FriendlyNames of cameras redirected via the RDPECCAM channel so that
            // the same physical device is not also claimed by the USB DeviceCollection channel,
            // which would cause a server-side double-redirect conflict. ref: https://github.com/1Remote/1Remote/issues/1071
            var cameraFriendlyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // redirect camera
            {
                ocx.CameraRedirConfigCollection.RedirectByDefault = false;
                if (_rdpSettings.EnableRedirectCameras == true)
                {
                    ocx.CameraRedirConfigCollection.Rescan(); // enumerates connected camera devices
                    for (int i = 0; i < ocx.CameraRedirConfigCollection.Count; i++)
                    {
                        var camera = ocx.CameraRedirConfigCollection.ByIndex[(uint) i];
                        camera.Redirected = true;
                        cameraFriendlyNames.Add(ocx.CameraRedirConfigCollection.ByIndex[(uint)i].FriendlyName ?? "");
                        SimpleLogHelper.Debug($"Redirect camera: {camera.FriendlyName}");
                    }
                }
            }
            // redirect device
            {
                ocx.DeviceCollection.RescanDevices(false);
                for (uint i = 0; i < ocx.DeviceCollection.DeviceCount; i++)
                {
                    var d = ocx.DeviceCollection.DeviceByIndex[i];
                    if (!string.IsNullOrEmpty(d.FriendlyName) && cameraFriendlyNames.Contains(d.FriendlyName))
                    {
                        // Skip cameras already handled by `redirect camera` to avoid double-redirect conflict
                        SimpleLogHelper.Debug($"Redirect device: skip {d.FriendlyName}({d.DeviceDescription}) for being already redirected as camera");
                        continue;
                    }

                    SimpleLogHelper.Debug($"Redirect device: {d.FriendlyName}({d.DeviceDescription})");
                    d.RedirectionState = true;
                }
            }
        }


        private void RdpInitDisplay(double width = 0, double height = 0, bool isReconnecting = false)
        {
            Debug.Assert(_rdpClient != null); if (_rdpClient == null) return;
            #region Display

            _primaryScaleFactor = ScreenInfoEx.GetPrimaryScreenScaleFactor();
            SimpleLogHelper.Debug($"RDP Host: init Display with ScaleFactor = {_primaryScaleFactor}, W = {width}, H = {height}, isReconnecting = {isReconnecting}");

            if (this._rdpSettings.IsScaleFactorFollowSystem == false && this._rdpSettings.ScaleFactorCustomValue != null)
            {
                _rdpClient.SetExtendedProperty("DesktopScaleFactor", this._rdpSettings.ScaleFactorCustomValue ?? _primaryScaleFactor);
            }
            else
            {
                _rdpClient.SetExtendedProperty("DesktopScaleFactor", _primaryScaleFactor);
            }
            _rdpClient.SetExtendedProperty("DeviceScaleFactor", (uint)100);
            if (_rdpSettings.RdpWindowResizeMode == ERdpWindowResizeMode.Stretch || _rdpSettings.RdpWindowResizeMode == ERdpWindowResizeMode.StretchFullScreen)
                _rdpClient.AdvancedSettings2.SmartSizing = true;
            // to enhance user experience, i let the form handled full screen
            _rdpClient.AdvancedSettings6.ContainerHandledFullScreen = 1;

            // pre-set the rdp width & height
            switch (_rdpSettings.RdpWindowResizeMode)
            {
                case ERdpWindowResizeMode.Stretch:
                case ERdpWindowResizeMode.Fixed:
                    _rdpClient.DesktopWidth = (int)(_rdpSettings.RdpWidth ?? 800);
                    _rdpClient.DesktopHeight = (int)(_rdpSettings.RdpHeight ?? 600);
                    break;
                case ERdpWindowResizeMode.FixedFullScreen:
                case ERdpWindowResizeMode.StretchFullScreen:
                    {
                        var size = GetScreenSizeIfRdpIsFullScreen();
                        _rdpClient.DesktopWidth = size.Width;
                        _rdpClient.DesktopHeight = size.Height;
                        break;
                    }
                case ERdpWindowResizeMode.AutoResize:
                case null:
                default:
                    {
                        // default case, set rdp size to tab window size.
                        if (width < 100)
                            width = 800;
                        if (height < 100)
                            height = 600;


                        //if (isReconnecting == true)
                        //{
                        //    // if isReconnecting == true, then width is DesktopWidth, ScaleFactor should be 100
                        //    _rdpClient.DesktopWidth = (int)(width);
                        //    _rdpClient.DesktopHeight = (int)(height);
                        //}
                        //else
                        {
                            // if isReconnecting == false, then width is Tab width, true width = Tab width * ScaleFactor
                            if (_rdpSettings.IsThisTimeConnWithFullScreen())
                            {
                                var size = GetScreenSizeIfRdpIsFullScreen();
                                _rdpClient.DesktopWidth = size.Width;
                                _rdpClient.DesktopHeight = size.Height;
                                SimpleLogHelper.DebugInfo($"RDP Host: init Display set FullScreen DesktopWidth = {_rdpClient.DesktopWidth},  DesktopHeight = {_rdpClient.DesktopHeight}");
                            }
                            else
                            {
                                // round half-up matches the wpf host pixel rounding (DoubleUtil.DoubleToInt),
                                // keeping the init size identical to the control one instead of off by one
                                _rdpClient.DesktopWidth = (int)Math.Round(width * (_primaryScaleFactor / 100.0), MidpointRounding.AwayFromZero);
                                _rdpClient.DesktopHeight = (int)Math.Round(height * (_primaryScaleFactor / 100.0), MidpointRounding.AwayFromZero);
                                SimpleLogHelper.DebugInfo(@$"RDP Host: init Display set DesktopWidth = {width} * {(_primaryScaleFactor / 100.0):F3} = {_rdpClient.DesktopWidth},  DesktopHeight = {height} * {(_primaryScaleFactor / 100.0):F3} = {_rdpClient.DesktopHeight},     RdpControl.Width = {_rdpClient.Width}, RdpControl.Height = {_rdpClient.Height}");
                                // the #537 size compensation, the same rule every runtime send applies (ApplyScaleCompensation)
                                _rdpClient.DesktopHeight = (int)ApplyScaleCompensation((uint)_rdpClient.DesktopWidth, (uint)_rdpClient.DesktopHeight, _primaryScaleFactor, ColorAndBrushHelper.ColorIsTransparent(_rdpSettings.ColorHex));
                                SimpleLogHelper.DebugInfo($"RDP Host: init Display set DesktopWidth = {_rdpClient.DesktopWidth},  DesktopHeight = {_rdpClient.DesktopHeight}");
                            }
                        }

                        break;
                    }
            }



            switch (_rdpSettings.RdpFullScreenFlag)
            {
                case ERdpFullScreenFlag.Disable:
                    base.CanFullScreen = false;
                    break;

                case ERdpFullScreenFlag.EnableFullAllScreens:
                    base.CanFullScreen = true;
                    ((IMsRdpClientNonScriptable5)_rdpClient.GetOcx()).UseMultimon = true;
                    break;
                case ERdpFullScreenFlag.EnableFullScreen:
                default:
                    base.CanFullScreen = true;
                    break;
            }

            #endregion Display

            // 2022.07.23 try to fix the rdp error code 4360, ref: https://forum.asg-rd.com/showthread.php?tid=11016&page=2
            _rdpClient.AdvancedSettings8.BitmapPersistence = 0;
            _rdpClient.AdvancedSettings8.CachePersistenceActive = 0;

            SimpleLogHelper.Debug($"RDP Host: Display init end: RDP.DesktopWidth = {_rdpClient.DesktopWidth}, RDP.DesktopHeight = {_rdpClient.DesktopHeight},");
        }

        private void RdpInitPerformance()
        {
            Debug.Assert(_rdpClient != null); if (_rdpClient == null) return;
            SimpleLogHelper.Debug("RDP Host: init Performance");

            #region Performance

            // if win11 disable BandwidthDetection, make a workaround for #437 to hide info button after OS Win11 22H2 to avoid app crash when click the info button on Win11
            // detail: https://github.com/1Remote/1Remote/issues/437
            // 20250126: removed due to https://github.com/1Remote/1Remote/issues/559 is fixed
            //try
            //{
            //    if (_1RM.Utils.WindowsApi.WindowsVersionHelper.IsWindows1122H2OrHigher()) // Win11 22H2
            //    {
            //        _rdpClient.AdvancedSettings9.BandwidthDetection = false;
            //    }
            //}
            //catch (Exception)
            //{
            //    // ignored
            //}

            // ref: https://docs.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings-performanceflags
            int nDisplayPerformanceFlag = 0;
            if (_rdpSettings.DisplayPerformance != EDisplayPerformance.Auto)
            {
                // ref: https://docs.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings7-networkconnectiontype
                // CONNECTION_TYPE_MODEM (1 (0x1)) Modem (56 Kbps)
                // CONNECTION_TYPE_BROADBAND_LOW (2 (0x2)) Low-speed broadband (256 Kbps to 2 Mbps) CONNECTION_TYPE_SATELLITE (3 (0x3)) Satellite (2 Mbps to 16 Mbps, with high latency)
                // CONNECTION_TYPE_BROADBAND_HIGH (4 (0x4)) High-speed broadband (2 Mbps to 10 Mbps) CONNECTION_TYPE_WAN (5 (0x5)) Wide area network (WAN) (10 Mbps or higher, with high latency)
                // CONNECTION_TYPE_LAN (6 (0x6)) Local area network (LAN) (10 Mbps or higher)
                _rdpClient.AdvancedSettings8.NetworkConnectionType = 1;
                switch (_rdpSettings.DisplayPerformance)
                {
                    case EDisplayPerformance.Auto:
                        break;

                    case EDisplayPerformance.Low:
                        // 8,16,24,32
                        _rdpClient.ColorDepth = 8;
                        nDisplayPerformanceFlag += 0x00000001;//TS_PERF_DISABLE_WALLPAPER;      Wallpaper on the desktop is not displayed.
                        nDisplayPerformanceFlag += 0x00000002;//TS_PERF_DISABLE_FULLWINDOWDRAG; Full-window drag is disabled; only the window outline is displayed when the window is moved.
                        nDisplayPerformanceFlag += 0x00000004;//TS_PERF_DISABLE_MENUANIMATIONS; Menu animations are disabled.
                        nDisplayPerformanceFlag += 0x00000008;//TS_PERF_DISABLE_THEMING ;       Themes are disabled.
                        nDisplayPerformanceFlag += 0x00000020;//TS_PERF_DISABLE_CURSOR_SHADOW;  No shadow is displayed for the cursor.
                        nDisplayPerformanceFlag += 0x00000040;//TS_PERF_DISABLE_CURSORSETTINGS; Cursor blinking is disabled.
                        break;

                    case EDisplayPerformance.Middle:
                        _rdpClient.ColorDepth = 16;
                        nDisplayPerformanceFlag += 0x00000001;//TS_PERF_DISABLE_WALLPAPER;      Wallpaper on the desktop is not displayed.
                        nDisplayPerformanceFlag += 0x00000002;//TS_PERF_DISABLE_FULLWINDOWDRAG; Full-window drag is disabled; only the window outline is displayed when the window is moved.
                        nDisplayPerformanceFlag += 0x00000004;//TS_PERF_DISABLE_MENUANIMATIONS; Menu animations are disabled.
                        nDisplayPerformanceFlag += 0x00000008;//TS_PERF_DISABLE_THEMING ;       Themes are disabled.
                        nDisplayPerformanceFlag += 0x00000020;//TS_PERF_DISABLE_CURSOR_SHADOW;  No shadow is displayed for the cursor.
                        nDisplayPerformanceFlag += 0x00000040;//TS_PERF_DISABLE_CURSORSETTINGS; Cursor blinking is disabled.
                        nDisplayPerformanceFlag += 0x00000080;//TS_PERF_ENABLE_FONT_SMOOTHING;        Enable font smoothing.
                        nDisplayPerformanceFlag += 0x00000100;//TS_PERF_ENABLE_DESKTOP_COMPOSITION ;  Enable desktop composition.

                        break;

                    case EDisplayPerformance.High:
                        _rdpClient.ColorDepth = 32;
                        nDisplayPerformanceFlag += 0x00000080;//TS_PERF_ENABLE_FONT_SMOOTHING;        Enable font smoothing.
                        nDisplayPerformanceFlag += 0x00000100;//TS_PERF_ENABLE_DESKTOP_COMPOSITION ;  Enable desktop composition.
                        break;
                }
            }
            SimpleLogHelper.Debug("RdpInit: DisplayPerformance = " + _rdpSettings.DisplayPerformance + ", flag = " + Convert.ToString(nDisplayPerformanceFlag, 2));
            _rdpClient.AdvancedSettings9.PerformanceFlags = nDisplayPerformanceFlag;

            #endregion Performance
        }

        private void RdpInitGateway()
        {
            Debug.Assert(_rdpClient != null); if (_rdpClient == null) return;
            SimpleLogHelper.Debug("RDP Host: init Gateway");

            #region Gateway

            // Specifies whether Remote Desktop Gateway (RD Gateway) is supported.
            if (_rdpClient.TransportSettings.GatewayIsSupported != 0
                && _rdpSettings.GatewayMode != EGatewayMode.DoNotUseGateway)
            {
                // https://docs.microsoft.com/en-us/windows/win32/termserv/imsrdpclienttransportsettings-gatewayprofileusagemethod
                _rdpClient.TransportSettings2.GatewayProfileUsageMethod = 1; // Use explicit settings, as specified by the user.

                // ref: https://docs.microsoft.com/en-us/windows/win32/termserv/imsrdpclienttransportsettings-gatewayusagemethod
                _rdpClient.TransportSettings.GatewayUsageMethod = _rdpSettings.GatewayMode switch
                {
                    EGatewayMode.UseTheseGatewayServerSettings =>
                    1 // 1 : Always use an RD Gateway server. In the RDC client UI, the Bypass RD Gateway server for local addresses check box is cleared.
                    ,
                    EGatewayMode.AutomaticallyDetectGatewayServerSettings =>
                    2 // 2 : Use an RD Gateway server if a direct connection cannot be made to the RD Session Host server. In the RDC client UI, the Bypass RD Gateway server for local addresses check box is selected.
                    ,
                    _ => throw new ArgumentOutOfRangeException()
                };

                _rdpClient.TransportSettings2.GatewayHostname = _rdpSettings.GatewayHostName;
                //_rdpClient.TransportSettings2.GatewayDomain = "XXXXX";

                // ref: https://docs.microsoft.com/en-us/windows/win32/termserv/imsrdpclienttransportsettings-gatewaycredssource
                // TSC_PROXY_CREDS_MODE_USERPASS (0): Use a password (NTLM) as the authentication method for RD Gateway.
                // TSC_PROXY_CREDS_MODE_SMARTCARD (1): Use a smart card as the authentication method for RD Gateway.
                // TSC_PROXY_CREDS_MODE_ANY (4): Use any authentication method for RD Gateway.
                switch (_rdpSettings.GatewayLogonMethod)
                {
                    case EGatewayLogonMethod.SmartCard:
                        _rdpClient.TransportSettings.GatewayCredsSource = 1; // TSC_PROXY_CREDS_MODE_SMARTCARD
                        break;

                    case EGatewayLogonMethod.Password:
                        _rdpClient.TransportSettings.GatewayCredsSource = 0; // TSC_PROXY_CREDS_MODE_USERPASS
                        _rdpClient.TransportSettings2.GatewayUsername = _rdpSettings.GatewayUserName;
                        _rdpClient.TransportSettings2.GatewayPassword = _rdpSettings.GatewayPassword;
                        break;

                    default:
                        _rdpClient.TransportSettings.GatewayCredsSource = 4; // TSC_PROXY_CREDS_MODE_ANY
                        break;
                }

                _rdpClient.TransportSettings2.GatewayCredSharing = 0;
            }

            #endregion Gateway
        }

        private void InitRdp(double width = 0, double height = 0, bool isReconnecting = false)
        {
            if (Status != ProtocolHostStatus.NotInit)
                return;
            try
            {
                Status = ProtocolHostStatus.Initializing;
                // a reconnect must not inherit the previous session's login watch: the old timer would
                // touch the negotiation through the fresh control (see the note on OnRdpClientLoginComplete)
                _loginResizeTimer?.Stop();
                _rdpClientConnected = false;
                _forcedDisplayChangesAfterLogin = 0;
                _nudgedDisplayChangesAfterLogin = 0;
                _retriedDisplayChangesAfterLogin = 0;
                // an in-flight tick can still restart the timer via _lastLoginTime in its finally,
                // so the reset must cover it too
                _lastLoginTime = DateTime.MinValue;
                _sessionSizeW = 0;
                _sessionSizeH = 0;
                _lastUpdateSessionDisplayScale = 0;
                _isUpdateSessionDisplayAnswered = true;
                _hasSeenSessionSizeReport = false;
                _hasFailedPendingSend = false;
                _lastUpdateSessionDisplayTime = DateTime.MinValue;
                _lastUnconfirmedW = 0;
                _lastUnconfirmedH = 0;
                _pingPongCount = 0;
                _loginCompleted = false;
                RdpClientDispose();
                CreateRdpClient();
                RdpInitServerInfo();
                RdpInitStatic();
                RdpInitConnBar();
                RdpInitRedirect();
                RdpInitDisplay(width, height, isReconnecting);
                RdpInitPerformance();
                RdpInitGateway();
                _rdpSettings.ApplyRdpControlAdditionalSettings(_rdpClient!);
                Status = ProtocolHostStatus.Initialized;
            }
            catch (Exception e)
            {
                // the message box is hidden again once the session connects, so the log must keep the exception
                SimpleLogHelper.Error(e);
                GridMessageBox.Visibility = Visibility.Visible;
                TbMessageTitle.Visibility = Visibility.Collapsed;
                ShowMessage(e.Message);

                Status = ProtocolHostStatus.NotInit;
            }
        }

        #region Base Interface
        public override void Conn()
        {
            Debug.Assert(_rdpClient != null); if (_rdpClient == null) return;
            Dispatcher.Invoke(() =>
            {
                try
                {
                    if (Status == ProtocolHostStatus.Connected || Status == ProtocolHostStatus.Connecting)
                    {
                        return;
                    }

                    Status = ProtocolHostStatus.Connecting;
                    GridLoading.Visibility = Visibility.Visible;
                    RdpHost.Visibility = Visibility.Collapsed;
                    _rdpClient.Connect();
                    Status = ProtocolHostStatus.Connected;
                }
                catch (Exception e)
                {
                    GridMessageBox.Visibility = Visibility.Visible;
                    TbMessageTitle.Visibility = Visibility.Collapsed;
                    ShowMessage(e.Message);
                    Status = ProtocolHostStatus.Disconnected;
                }
            });
        }

        public override void Close()
        {
            this.Dispose();
            base.Close();
        }

        protected override void GoFullScreen()
        {
            if (_rdpSettings.RdpFullScreenFlag == ERdpFullScreenFlag.Disable
                || ParentWindow is not FullScreenWindowView
                || _rdpClient?.FullScreen == true)
            {
                return;
            }
            Debug.Assert(_rdpClient != null); if (_rdpClient == null) return;
            if (_rdpClient.FullScreen != true)
                _rdpClient.FullScreen = true; // this will invoke OnRequestGoFullScreen -> MakeNormal2FullScreen
        }

        public override ProtocolHostType GetProtocolHostType()
        {
            return ProtocolHostType.Native;
        }

        public override IntPtr GetHostHwnd()
        {
            return IntPtr.Zero;
        }

        public override bool CanResizeNow()
        {
            return Status == ProtocolHostStatus.Connected || Status == ProtocolHostStatus.Disconnected;
        }

        public override void OnTabSelected()
        {
            // a tab hidden in the background missed every size change, sync its session on selection
            if (_hasFailedPendingSend)
                SimpleLogHelper.DebugWarning(@"RDP Host: a refused display send is still unapplied, tab selection does not resend it");
            ReSizeRdpToControlSize();
        }

        #endregion Base Interface


        #region WindowOnResizeEnd

        /// <summary>
        /// starts on a window size change and fires the real resize once the size has been stable for 500ms
        /// 窗口尺寸变化时启动，尺寸稳定 500ms 后才触发真正的 resize（去抖）
        /// </summary>
        private readonly Timer _resizeEndTimer = new Timer(500) { Enabled = false, AutoReset = false };
        /// <summary>
        /// guards the auto-resize switch below
        /// 保护下面这个自动 resize 开关的锁
        /// </summary>
        private readonly object _resizeEndLocker = new object();
        /// <summary>
        /// auto resize on window size change is allowed; full screen turns it off via ToggleAutoResize
        /// 允许"窗口尺寸变化时自动调会话分辨率"；全屏等场景经 ToggleAutoResize 临时关掉
        /// </summary>
        private bool _canAutoResizeByWindowSizeChanged = true;

        /// <summary>
        /// when tab window goes to min from max, base.SizeChanged invoke and size will get bigger, normal to min will not tiger this issue, don't know why.
        /// so stop resize when window status change to min until status restore.
        /// </summary>
        /// <param name="isEnable"></param>
        public override void ToggleAutoResize(bool isEnable)
        {
            lock (_resizeEndLocker)
            {
                _canAutoResizeByWindowSizeChanged = isEnable;
            }
        }

        private void ParentWindowResize_StartWatch()
        {
            lock (_resizeEndLocker)
            {
                _resizeEndTimer.Elapsed -= ResizeEndTimerOnElapsed;
                _resizeEndTimer.Elapsed += ResizeEndTimerOnElapsed;
                base.SizeChanged -= WindowSizeChanged;
                base.SizeChanged += WindowSizeChanged;
            }
        }

        private void ParentWindowResize_StopWatch()
        {
            lock (_resizeEndLocker)
            {
                _resizeEndTimer.Stop();
                _resizeEndTimer.Elapsed -= ResizeEndTimerOnElapsed;
                base.SizeChanged -= WindowSizeChanged;
            }
        }

        /// <summary>
        /// the last window size already handled in WindowSizeChanged, an unchanged size does not restart the debounce
        /// WindowSizeChanged 里上次已处理的窗口新尺寸，尺寸没变就不重启去抖定时器
        /// </summary>
        private uint _lastHandledWindowW = 0;
        private uint _lastHandledWindowH = 0;
        private void WindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isDisposed)
                return;
            if (ParentWindow?.WindowState != WindowState.Minimized
                && _canAutoResizeByWindowSizeChanged
                && this._rdpSettings.RdpWindowResizeMode is null or ERdpWindowResizeMode.AutoResize)
            {
                // start a timer to resize RDP after 500ms
                var nw = (uint)e.NewSize.Width;
                var nh = (uint)e.NewSize.Height;
                if (nw != _lastHandledWindowW || nh != _lastHandledWindowH)
                {
                    _lastHandledWindowW = (uint)e.NewSize.Width;
                    _lastHandledWindowH = (uint)e.NewSize.Height;
                    // a window drag is a brand new request, give it a full round of resends again
                    _pingPongCount = 0;
                    Execute.OnUIThreadSync(() =>
                    {
                        _loginResizeTimer.Stop();
                        _resizeEndTimer.Stop();
                        _resizeEndTimer.Start();
                    });
                }
            }
        }

        private void ResizeEndTimerOnElapsed(object? sender, ElapsedEventArgs e)
        {
            ReSizeRdpToControlSize();
        }

        #endregion WindowOnResizeEnd

        private void DisposeRdpClient()
        {
            lock (_rdpClientDisposeLock)
            {
                try
                {
                    if (_rdpClient is { IsDisposed: false })
                    {
                        _rdpClient.Dispose();
                    }
                    _rdpClient = null;
                }
                catch (Exception e)
                {
                    SimpleLogHelper.Error($"Error disposing RDP client: {e}");
                }
            }
        }

        private void RdpClientDispose()
        {
            GlobalEventHelper.OnScreenResolutionChanged -= OnScreenResolutionChanged;
            try
            {
                // Use synchronous disposal to ensure the RDP client is fully disposed before continuing
                // This prevents race conditions where the client might be accessed or disposed multiple times
                Execute.OnUIThreadSync(DisposeRdpClient);
            }
            catch (Exception e)
            {
                SimpleLogHelper.Error($"Error scheduling RDP client disposal on UI thread: {e}");
                // 如果UI线程调度失败，直接处理
                DisposeRdpClient();
            }
            SimpleLogHelper.Debug("RDP Host: _rdpClient.Disposed.");
        }




        /// <summary>
        /// guards the re-entrancy flag below
        /// 保护下面这个防重入标志的锁
        /// </summary>
        private readonly object _resizeRunningLocker = new object();
        /// <summary>
        /// a ReSizeRdpToControlSize is already running, re-entry returns
        /// 已有一次 ReSizeRdpToControlSize 在跑，重入直接返回
        /// </summary>
        private bool _isReSizeRdpToControlSizeRunning = false;
        /// <summary>
        /// caps the wait for a mouse release; a press whose release message is lost (released off-window
        /// without capture) must not swallow every later resize forever
        /// 等待鼠标释放的上限；释放消息丢失（在窗口外松开）时不能永久吞掉后续 resize
        /// </summary>
        private const int MOUSE_RELEASE_WAIT_CAP_MS = 60 * 1000;
        /// <summary>
        /// set remote resolution to _rdpClient size if is AutoResize
        /// if force == false, then set size only if the new size differs from the session size
        /// </summary>
        private void ReSizeRdpToControlSize()
        {
            if (!_rdpClientConnected
                || Status != ProtocolHostStatus.Connected
                || !_loginCompleted
                || _rdpClient?.FullScreen != false
                || _rdpSettings.RdpWindowResizeMode is not null and not ERdpWindowResizeMode.AutoResize) return;

            lock (_resizeRunningLocker)
            {
                if (_isReSizeRdpToControlSizeRunning == true)
                {
                    SimpleLogHelper.Debug($@"ReSizeRdpToControlSize return by isReSizeRdpToControlSizeRunning == true");
                    return;
                }
                _isReSizeRdpToControlSizeRunning = true;
            }


            Task.Factory.StartNew(() =>
            {
                try
                {
                    // the disposed check and the cap bound the wait: a press whose release message is
                    // lost (button released off-window without capture) would otherwise poll forever
                    // and swallow every later resize
                    var wait = Stopwatch.StartNew();
                    while (_isDisposed == false && wait.ElapsedMilliseconds < MOUSE_RELEASE_WAIT_CAP_MS)
                    {
                        // Window drag and drop resize only after mouse button release, 当拖动最大化的窗口时，需检测鼠标按键释放后再调整分辨率，详见：https://github.com/1Remote/1Remote/issues/553
                        var isPressed = false;
                        Execute.OnUIThreadSync(() => { isPressed = Mouse.LeftButton == MouseButtonState.Pressed; });
                        if (!isPressed)
                            break;
#if DEBUG
                        SimpleLogHelper.Debug($@"RDP ReSizeRdpToControlSize delay since mouse is pressed");
#endif
                        Thread.Sleep(300);
                    }

                    if (_isDisposed == false)
                    {
                        var nw = (uint)0;
                        var nh = (uint)0;
                        Execute.OnUIThreadSync(() =>
                        {
                            // a host never arranged has no real control size, leave 0 to let SetRdpResolution skip it
                            if (ShouldSkipResizeForUnarrangedControl(RdpHost.ActualWidth, RdpHost.ActualHeight))
                                return;
                            nw = (uint)(_rdpClient?.Width ?? 0);
                            nh = (uint)(_rdpClient?.Height ?? 0);
                        });
                        SetRdpResolution(nw, nh, false, compensate: true);
                    }
                }
                finally
                {
                    lock (_resizeRunningLocker)
                    {
                        _isReSizeRdpToControlSizeRunning = false;
                    }
                }
            });
        }


        /// <summary>
        /// the size the session is at as far as we know: what we sent while it is pending,
        /// what it reported whenever it clamped the request or changed size on its own
        /// 会话当前生效尺寸（据我们所知）：发送在途时是我们要的值；被夹持或会话自己改尺寸时改为它上报的值
        /// </summary>
        private uint _sessionSizeW = 0;
        private uint _sessionSizeH = 0;
        /// <summary>
        /// the scale factor sent with the last UpdateSessionDisplaySettings call, the session never reports one
        /// 上一次 UpdateSessionDisplaySettings 调用携带的缩放比；会话从不上报缩放，它始终是我们发的值
        /// </summary>
        private uint _lastUpdateSessionDisplayScale = 0;
        /// <summary>
        /// display-change sends left in the post-login force burst, sessions drop early changes
        /// 【登录初期】剩余的显示变更发送次数（会话在登录初期会丢弃显示变更）
        /// </summary>
        private int _forcedDisplayChangesAfterLogin = 0;
        /// <summary>
        /// nudged display-change sends left after the force burst, one per second; spent means the session is at this size
        /// 【登录初期】重拾用完后剩余的轻推补发次数（每条都是重发同一显示变更请求），每秒至多一次；用完即视为已对齐
        /// </summary>
        private int _nudgedDisplayChangesAfterLogin = 0;
        /// <summary>
        /// retried display-change sends left for a refused send, one per second; spent means the change is given up
        /// 失败补发剩余次数（被拒的显示变更，每秒至多一次）；用完即放弃这条变更
        /// </summary>
        private int _retriedDisplayChangesAfterLogin = 0;
        /// <summary>
        /// the session answered our last UpdateSessionDisplaySettings call, so true also means nothing is in flight (it starts true)
        /// 会话已回答我们上一次 UpdateSessionDisplaySettings 调用；true 同时表示没有在途的请求（初始为 true）
        /// </summary>
        private volatile bool _isUpdateSessionDisplayAnswered = true;
        /// <summary>
        /// true once the session reported any size on the display channel, an aligned login tick may then stop the watch
        /// 会话在显示通道上报过任意尺寸；此后对齐的登录 tick 即可收摊
        /// </summary>
        private volatile bool _hasSeenSessionSizeReport = false;
        /// <summary>
        /// true while a send failed and the same display change still needs one accepted resend
        /// 上一次发送被拒后为 true：同一显示变更还需要一次被接受的补发才能收摊
        /// </summary>
        private volatile bool _hasFailedPendingSend = false;
        /// <summary>
        /// when the last UpdateSessionDisplaySettings call went out, the nudge waits a second between sends
        /// 上一次 UpdateSessionDisplaySettings 调用的发送时刻；轻推用它保证两次发送至少隔 1 秒
        /// </summary>
        private DateTime _lastUpdateSessionDisplayTime = DateTime.MinValue;
        /// <summary>
        /// true only after OnRdpClientLoginComplete: gate for every runtime send on the negotiation window
        /// 只在 OnRdpClientLoginComplete 之后为 true：运行时发送必须过了谈判窗口才允许
        /// </summary>
        private bool _loginCompleted = false;
        /// <summary>
        /// the size the session last reported without confirming our send, the clamp counter compares against it
        /// confirmations deliberately leave it alone so the clamp counter keeps counting across them
        /// 会话上一次未经确认的上报尺寸，夹持计数器拿它判断"是不是又被夹到同一个尺寸"；
        /// 确认事件故意不更新它，夹持计数才能跨确认持续累积
        /// </summary>
        private uint _lastUnconfirmedW = 0;
        private uint _lastUnconfirmedH = 0;
        /// <summary>
        /// asking for our size while the session keeps answering with the same other size is a
        /// ping-pong loop: every round the session reapplies and the desktop flickers. Five
        /// identical clamps mean the size is beyond the session's ability, the watch adopts it
        /// and stops; a confirmation or a window drag resets the count and restarts the game.
        /// 我们反复要自己的尺寸、会话却反复回答同一个别的尺寸，就是乒乓循环：每一轮
        /// 会话都重新应用一次、桌面闪一次。同样的夹持答到 5 次，说明该尺寸超出会话
        /// 能力，看护采纳它并停止；一次确认或一次窗口拖动会把计数清零重开。
        /// </summary>
        private int _pingPongCount = 0;
        /// <summary>
        /// if force == false, then set size only if the request differs from what the session is at;
        /// compensate keeps the #537 height trim consistent with the one applied at init
        /// </summary>
        private void SetRdpResolution(uint w, uint h, bool force = false, bool compensate = false)
        {
            if (w <= 0 || h <= 0) return;

            lock (_resizeEndLocker)
            {
                if (_canAutoResizeByWindowSizeChanged == false) return;
            }

            _primaryScaleFactor = ScreenInfoEx.GetPrimaryScreenScaleFactor();
            var newScaleFactor = _primaryScaleFactor;
            if (this._rdpSettings is { IsScaleFactorFollowSystem: false, ScaleFactorCustomValue: { } })
                newScaleFactor = this._rdpSettings.ScaleFactorCustomValue ?? _primaryScaleFactor;
            if (compensate)
                h = ApplyScaleCompensation(w, h, _primaryScaleFactor, ColorAndBrushHelper.ColorIsTransparent(_rdpSettings.ColorHex));
            bool needUpdate = force || DiffersFromSessionSize(_sessionSizeW, _sessionSizeH, _lastUpdateSessionDisplayScale, w, h, newScaleFactor);
            SimpleLogHelper.Debug($@"SetRdpResolution needUpdate = {needUpdate}, by: W = {_sessionSizeW} -> {w}, H = {_sessionSizeH} -> {h}, ScaleFactor = {_lastUpdateSessionDisplayScale} -> {newScaleFactor}, force = {force}");
            if (needUpdate)
                Execute.OnUIThreadSync(() =>
                {
                    try
                    {
                        var client = _rdpClient;
                        if (client == null) return;
                        _sessionSizeW = w;
                        _sessionSizeH = h;
                        _lastUpdateSessionDisplayScale = newScaleFactor;
                        _isUpdateSessionDisplayAnswered = false;
                        _hasFailedPendingSend = false;
                        _lastUpdateSessionDisplayTime = DateTime.Now;
                        // never reset the clamp count here: a send that succeeds but gets clamped must keep its counter, or the clamp brake can never reach the limit
                        client.UpdateSessionDisplaySettings(w, h, w, h, 0, newScaleFactor, 100);
                    }
                    catch (COMException e)
                    {
                        // the booking above already recorded the new size, so mark the send as
                        // failed or the drop would hide behind the aligned size until the next
                        // tab switch applies it with a flicker;
                        _hasFailedPendingSend = true;
                        SimpleLogHelper.DebugWarning($"RDP Host: UpdateSessionDisplaySettings failed ({e.ErrorCode:X8})");
                    }
                    catch (Exception e)
                    {
                        _hasFailedPendingSend = true;
                        SimpleLogHelper.Error(e);
                    }
                });
        }

        private System.Drawing.Rectangle GetScreenSizeIfRdpIsFullScreen()
        {
            if (_rdpSettings.RdpFullScreenFlag == ERdpFullScreenFlag.EnableFullAllScreens)
            {
                LocalityConnectRecorder.RdpCacheUpdate(_rdpSettings.Id, true, -1);
                return ScreenInfoEx.GetAllScreensSize();
            }

            int screenIndex = LocalityConnectRecorder.RdpCacheGet(_rdpSettings.Id)?.FullScreenLastSessionScreenIndex ?? -1;
            if (screenIndex < 0
                || screenIndex >= System.Windows.Forms.Screen.AllScreens.Length)
            {
                screenIndex = this.ParentWindow != null ? ScreenInfoEx.GetCurrentScreen(this.ParentWindow).Index : ScreenInfoEx.GetCurrentScreenBySystemPosition(ScreenInfoEx.GetMouseSystemPosition()).Index;
            }
            LocalityConnectRecorder.RdpCacheUpdate(_rdpSettings.Id, true, screenIndex);
            return System.Windows.Forms.Screen.AllScreens[screenIndex].Bounds;
        }

        /// <summary>
        /// set the parent window of rdp, if parent window is FullScreenWindowView and it's loaded, go full screen
        /// </summary>
        /// <param name="value"></param>
        public override void SetParentWindow(WindowBase? value)
        {
            base.SetParentWindow(value);
            if (value is FullScreenWindowView && value.IsLoaded && value.IsClosed == false)
            {
                this.GoFullScreen();
            }
            // INVESTIGATION #1119 (candidate fix): when the host is reparented to a tab window while the
            // control still reports FullScreen == true, the control's fullscreen state desyncs from its
            // container. Every later return to a fullscreen window then no-ops in GoFullScreen()
            // (early return on FullScreen == true), mstscax never re-runs its fullscreen transition, and
            // the connection bar stays hidden forever (issue #1119 symptom; only Ctrl+Alt+Home revives it).
            // Forcing the flag false here mirrors what the control does when the user restores via the
            // connection bar (OnConnectionBarRestoreWindowCall), whose early-return guard
            // (ParentWindow is not FullScreenWindowView) makes this re-entry safe.
            else if (value is TabWindowView && _rdpClient?.FullScreen == true)
            {
                Execute.OnUIThread(() =>
                {
                    if (_rdpClient?.FullScreen == true)
                        _rdpClient.FullScreen = false;
                });
            }
        }

        public override void FocusOnMe()
        {
            Execute.OnUIThread(() =>
            {
                // Kill logical focus
                FocusManager.SetFocusedElement(FocusManager.GetFocusScope(RdpHost), null);
                Keyboard.ClearFocus();
                this.Focus();
                RdpHost.Focus();
                if (_rdpClient is { } rdp)
                {
                    // try to fix https://github.com/1Remote/1Remote/issues/530, but failed
                    rdp.Focus();
                    //rdp.Show();
                    //rdp.Update();
                    //rdp.Refresh();
                    //rdp.BringToFront();
                }
            });
        }
    }
}
