using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using AxMSTSCLib;
using MSTSCLib;
using _1RM.Model.Protocol;
using _1RM.Service.Locality;
using _1RM.Utils;
using Shawn.Utils;
using Shawn.Utils.Wpf;
using Shawn.Utils.Wpf.Controls;
using Stylet;
using _1RM.Service;
using _1RM.Utils.Tracing;

namespace _1RM.View.Host.ProtocolHosts
{
    public partial class AxMsRdpClient09Host : HostBase, IDisposable
    {
        private enum ReconnectDecision
        {
            Retry,
            Close,
            ProbeThenClose,
        }

        // what to do when the control reports reason 1, the other reasons keep their own path
        private static ReconnectDecision DecideAfterDisconnect(int discReason, bool controlAutoReconnectInProgress, bool hasEverConnected, bool canSwitchAddress)
        {
            const int disconnectReasonLocalNotError = 1;
            // reason 1 while the control reconnects itself means the user cancelled its screen
            var userCancelled = discReason == disconnectReasonLocalNotError && controlAutoReconnectInProgress;
            if (userCancelled == false || hasEverConnected == false)
                return ReconnectDecision.Retry;
            return canSwitchAddress ? ReconnectDecision.ProbeThenClose : ReconnectDecision.Close;
        }

        // a size the session already has or was already asked to apply must never be sent again
        private static bool DiffersFromSessionSize(uint sessionSizeW, uint sessionSizeH, uint lastUpdateSessionDisplayScale, uint w, uint h, uint scale)
        {
            return sessionSizeW != w || sessionSizeH != h || lastUpdateSessionDisplayScale != scale;
        }

        // the winforms host keeps ActualWidth 0 until its first wpf arrange, so any tiny value means the control has no real layout yet
        private static bool ShouldSkipResizeForUnarrangedControl(double hostActualWidth, double hostActualHeight)
        {
            return hostActualWidth < 50 || hostActualHeight < 50;
        }

        // the session may report the applied size with a pixel of rounding, a wider gap means some other change
        private static bool MatchesPendingConfirmation(uint sessionSizeW, uint sessionSizeH, int eventWidth, int eventHeight)
        {
            return Math.Abs(eventWidth - (int)sessionSizeW) <= 1 && Math.Abs(eventHeight - (int)sessionSizeH) <= 1;
        }

        // what one login-watch tick should do, decided by DecideLoginTick
        private enum LoginTickAction
        {
            Force,
            Nudge,
            Retry,
            Wait,
            Aligned,
            Resize,
            ClampStop,
        }

        // every login-watch tick decision in one place: the clamp brake wins over everything,
        // a size difference beyond the scale-aware band comes next, a session confirmation stops
        // all resends (the session flickers on every applied change), a failed send retries before
        // that shortcut runs, and a session that ever reported a size makes an aligned tick final
        // for the same reason; the force, nudge and retry budgets bound the total watch length,
        // and once they are spent the session is at this size
        private static string DecideLoginTick(uint sessionSizeW, uint sessionSizeH, bool isUpdateSessionDisplayAnswered, uint nw, uint nh, int forcedSendsLeft, int nudgedSendsLeft, double msSinceSent, int pingPongCount, uint scalePercent, bool sessionReportedSize, bool failedSendPending, int retriedSendsLeft)
        {
            // jitter amplitude scales with the dpi multiplier: layout sub-dip jitter times scale/100
            // plus the double-rounding synthesis, so the band must scale with it
            var band = scalePercent / 100 + 1;
            int dw = Math.Abs((int)sessionSizeW - (int)nw);
            int dh = Math.Abs((int)sessionSizeH - (int)nh);
            if (pingPongCount >= 5)
                return nameof(LoginTickAction.ClampStop);
            if (dw > band || dh > band)
                return nameof(LoginTickAction.Resize);
            if (isUpdateSessionDisplayAnswered)
                return nameof(LoginTickAction.Aligned);
            // a failed send left one change unapplied, retry it before the session-reported
            // shortcut stops the watch, or the next tab switch applies the drop with a flicker;
            // once the retry budget is spent the flow below gives the change up
            if (failedSendPending && retriedSendsLeft > 0)
            {
                if (msSinceSent >= 1000)
                    return nameof(LoginTickAction.Retry);
                return nameof(LoginTickAction.Wait);
            }
            // a session that ever reported a size answers on the display channel, so the aligned
            // size is the applied one and the blind resend burst would only flicker the desktop
            if (sessionReportedSize)
                return nameof(LoginTickAction.Aligned);
            if (forcedSendsLeft > 0)
                return nameof(LoginTickAction.Force);
            if (nudgedSendsLeft > 0 && msSinceSent >= 1000)
                return nameof(LoginTickAction.Nudge);
            if (nudgedSendsLeft > 0)
                return nameof(LoginTickAction.Wait);
            // both budgets spent: the session is at this size (or cannot be moved), stop watching
            return nameof(LoginTickAction.Aligned);
        }

        // the #537 scrollbar workaround trims a couple of pixels off the session height on 150%/175%,
        // every runtime send must keep the same trim or the scrollbars come back; width is never touched
        private static uint ApplyScaleCompensation(uint width, uint height, uint scalePercent, bool transparentColor)
        {
            int c = ((int)scalePercent % 100) switch { 50 => 1, 75 => 2, _ => 0 };
            if (!transparentColor) c *= 2;
            if (c > 0 && c < width && c < height) height -= (uint)c;
            return height;
        }

        // a fullscreen session talks in raw screen pixels, the window trim does not apply there
        private static uint ExpectedSessionHeight(bool isFullScreen, uint controlWidth, uint controlHeight, uint scalePercent, bool transparentColor)
        {
            if (isFullScreen) return controlHeight;
            return ApplyScaleCompensation(controlWidth, controlHeight, scalePercent, transparentColor);
        }

        private static bool HasSwitchableAddress(RDP settings)
        {
            // the address changes only if auto switching is on and an alternate has a host or port
            return settings.IsAutoAlternateAddressSwitching == true
                   && settings.AlternateCredentials.Any(x => !string.IsNullOrEmpty(x.Address) || !string.IsNullOrEmpty(x.Port));
        }

        private bool CanSwitchAddress => HasSwitchableAddress(_rdpSettings);

        private void BtnCancel_OnClick(object sender, RoutedEventArgs e)
        {
            this.Dispose();
            base.OnClosed?.Invoke(base.ConnectionId);
        }
        private void BtnReconn_OnClick(object sender, RoutedEventArgs e)
        {
            ReConn();
        }

        public override void ReConn()
        {
            // a disposed host is no longer shown, so it must not reconnect
            if (_isDisposed) return;
            Debug.Assert(_rdpClient != null);
            if (Status != ProtocolHostStatus.Connected
                && Status != ProtocolHostStatus.Disconnected)
            {
                SimpleLogHelper.Warning($"RDP Host: Call ReConn, but current status = " + Status);
                return;
            }
            else
            {
                SimpleLogHelper.Warning($"RDP Host: Call ReConn");
            }
            // a reconnect that was asked for is not a cancel of the reconnect screen of the control
            _controlAutoReconnectInProgress = false;
            Status = ProtocolHostStatus.WaitingForReconnect;
            Execute.OnUIThreadSync(() =>
            {
                RdpHost.Visibility = System.Windows.Visibility.Collapsed;
                GridLoading.Visibility = System.Windows.Visibility.Visible;
            });
            RdpClientDispose();


            var t = Task.Factory.StartNew(async () =>
            {
                // check if it needs to auto switch address
                if (CanSwitchAddress)
                {
                    var c = await SessionControlService.GetCredential(_rdpSettings);
                    if (c != null)
                    {
                        _rdpSettings.SetCredential(c, true);
                        _rdpSettings.DisplayName = c.Name;
                    }
                    else if (_stopIfNoAddressFound)
                    {
                        // nobody answers after the user cancelled, so close instead of retrying
                        await Execute.OnUIThreadAsync(() =>
                        {
                            // a disposed host must not close anything
                            if (_isDisposed) return;
                            CloseSessionAfterUserCancelled();
                        });
                        return;
                    }
                }
                _stopIfNoAddressFound = false;

                // the tab may have been closed while the addresses were probed
                if (_isDisposed) return;
                Status = ProtocolHostStatus.NotInit;

                await Execute.OnUIThreadAsync(() =>
                {
                    // the tab may have been closed in the meantime
                    if (_isDisposed) return;
                    double w = 0;
                    double h = 0;
                    if (ParentWindow is TabWindowView tab)
                    {
                        // force one layout pass so the tab content size is real before the rdp host reads it
                        tab.UpdateLayout();
                        var size = tab.GetTabContentSize(ColorAndBrushHelper.ColorIsTransparent(this._rdpSettings.ColorHex) == true);
                        w = size.Width;
                        h = size.Height;
                    }
                    InitRdp(w, h, true);
                    // the tab may have been closed while the control was built
                    if (_isDisposed) return;
                    Conn();
                });
            });
        }


        private void ParentWindowSetToWindow()
        {
            // make sure ParentWindow is FullScreen Window
            if (ParentWindow is not FullScreenWindowView)
            {
                return;
            }

            if (ParentWindow is FullScreenWindowView { IsLoaded: false })
            {
                return;
            }

            ParentWindow.Topmost = false;
            ParentWindow.ResizeMode = ResizeMode.CanResize;
            ParentWindow.WindowStyle = WindowStyle.SingleBorderWindow;
            ParentWindow.WindowState = WindowState.Normal;
            ParentWindow.Width = FullScreenWindowView.DESIGN_WIDTH / (_primaryScaleFactor / 100.0);
            ParentWindow.Height = FullScreenWindowView.DESIGN_HEIGHT / (_primaryScaleFactor / 100.0);
            var screenEx = ScreenInfoEx.GetCurrentScreen(this.ParentWindow);
            ParentWindow.Top = screenEx.VirtualWorkingAreaCenter.Y - ParentWindow.Height / 2;
            ParentWindow.Left = screenEx.VirtualWorkingAreaCenter.X - ParentWindow.Width / 2;
        }



        #region event handler

        /// <summary>
        /// reconnect attempts used since the last connect, shown as (n/5) on the message bar, capped by MAX_RETRY_COUNT
        /// 距上次连上已用的自动重连次数（上限 MAX_RETRY_COUNT），提示条上显示为 (n/5)
        /// </summary>
        private int _retryCount = 0;
        /// <summary>
        /// the reconnect attempt cap
        /// 自动重连次数上限
        /// </summary>
        private const int MAX_RETRY_COUNT = 5;
        private void OnRdpClientDisconnected(object sender, IMsTscAxEvents_OnDisconnectedEvent e)
        {
            SimpleLogHelper.Debug("RDP Host: RdpOnDisconnected");

            lock (this)
            {
                if (_rdpClient == null) return;

                Status = ProtocolHostStatus.Disconnected;
                // the watch would keep kicking a dead control until ReConn re-inits, stop it now
                _loginResizeTimer?.Stop();
                ParentWindowResize_StopWatch();

                if (_disposeWaitingDisconnect)
                {
                    // Dispose() asked for this disconnect: the control is idle now, release it here like the cases below
                    SimpleLogHelper.Debug("RDP Host: OnDisconnected while disposing");
                    Dispose();
                    return;
                }

                // https://learn.microsoft.com/windows/win32/termserv/imstscaxevents-ondisconnected
                const int disconnectReasonLocalNotError = 1;  // Local disconnection. This is not an error code. Note that this will also be returned if the user cancels the RdpClient's attempt to reconnect.
                const int disconnectReasonRemoteByUser = 2;   // Remote disconnection by user (via 'Disconnect', 'Signout', 'Shutdown' and 'Reboot'). This is not an error code.
                const int disconnectReasonByServer = 3;       // Remote disconnection by server. This will be returned when switching to another connection. This is not an error code.

                // the flag is read by the switch below and must not outlive this disconnect
                var controlAutoReconnectInProgress = _controlAutoReconnectInProgress;
                _controlAutoReconnectInProgress = false;

                string reason = _rdpClient.GetErrorDescription((uint)e.discReason, (uint)_rdpClient.ExtendedDisconnectReason) ?? "";
                ExtendedDisconnectReasonCode excode = _rdpClient.ExtendedDisconnectReason;
                SimpleLogHelper.Debug($"RDP({_rdpSettings.DisplayName}) Disconnected with code {e.discReason}({reason}) ex:{excode}");

                switch (e.discReason)
                {
                    case disconnectReasonRemoteByUser:
                        // we can close the window immediately in the case of disconnectReasonRemoteByUser. No further case analysis is needed.
                        RdpClientDispose();
                        base.OnClosed?.Invoke(base.ConnectionId);
                        break;

                    case disconnectReasonByServer:
                        // https://learn.microsoft.com/en-us/windows/win32/termserv/extendeddisconnectreasoncode
                        if (   _rdpClient.ExtendedDisconnectReason == ExtendedDisconnectReasonCode.exDiscReasonAPIInitiatedLogoff              // log out from win2012 by user
                            || _rdpClient.ExtendedDisconnectReason == ExtendedDisconnectReasonCode.exDiscReasonAPIInitiatedDisconnect          // An application initiated the disconnection.
                            || _rdpClient.ExtendedDisconnectReason == ExtendedDisconnectReasonCode.exDiscReasonNoInfo                          // log out from win2008 by user
                            || _rdpClient.ExtendedDisconnectReason == ExtendedDisconnectReasonCode.exDiscReasonLogoffByUser                    // log out from win10 by user
                            || _rdpClient.ExtendedDisconnectReason == ExtendedDisconnectReasonCode.exDiscReasonRpcInitiatedDisconnectByUser    // log out from win2016 by user
                            )
                        {
                            // Terminate the session without notifying the user. Because the disconnection is initiated by the user.
                            RdpClientDispose();
                            base.OnClosed?.Invoke(base.ConnectionId);
                            break;
                        }
                        else
                        {
                            // show the message to user, and let user decide what to do next.
                            // potential reasons: 
                            // exDiscReasonServerIdleTimeout: user leave and no input for a long time without disconnect or log off, and server set a timeout to drop the session.
                            // exDiscReasonReplacedByOtherConnection: another user (maybe the same user) logon to the server, and the server drop this session.
                            RdpHost.Visibility = Visibility.Collapsed;
                            GridMessageBox.Visibility = Visibility.Visible;
                            TbMessageTitle.Visibility = Visibility.Collapsed;
                            BtnReconn.Visibility = Visibility.Visible;
                            ShowMessage(reason);
                            ParentWindowSetToWindow();
                            this.ParentWindow?.FlashIfNotActive();
                            break;
                        }

                    case disconnectReasonLocalNotError:
                        {
                            // a cancel of the control's screen lands here too
                            // retry only for an alternate host, never for the same one again
                            var decision = DecideAfterDisconnect(e.discReason, controlAutoReconnectInProgress, _everConnected, CanSwitchAddress);
                            if (decision == ReconnectDecision.Close)
                            {
                                // the user gave up, so end the session instead of retrying again
                                RdpClientDispose();
                                CloseSessionAfterUserCancelled();
                                break;
                            }
                            if (decision == ReconnectDecision.ProbeThenClose)
                            {
                                // another address may answer, so probe once and stop if none does
                                _stopIfNoAddressFound = true;
                            }
                            goto default;
                        }
                    default:
                        // A communication breakdown occurred by unplugging, invalidating, going to sleep or crashing, etc.
                        SimpleLogHelper.Warning($"RDP({_rdpSettings.DisplayName}) exit with error code {e.discReason}({reason}) ex:{excode}");
                        // We try reconnecting.
                        RdpHost.Visibility = Visibility.Collapsed;
                        GridMessageBox.Visibility = Visibility.Visible;
                        if (_everConnected // a rdp session with never successful connection should not retry (in the case error code = 4 ex:exDiscReasonNoInfo)
                            && _retryCount < MAX_RETRY_COUNT)
                        {
                            // Continue to retry.
                            ++_retryCount;
                            TbMessageTitle.Text = IoC.Translate("host_reconecting_info") + $"({_retryCount}/{MAX_RETRY_COUNT})";
                            TbMessageTitle.Visibility = Visibility.Visible;
                            TbMessage.Visibility = Visibility.Collapsed;
                            BtnReconn.Visibility = Visibility.Collapsed;
                            this.ReConn();
                        }
                        else
                        {
                            // The number of retries has reached its limit. Display an error.
                            _retryCount = 0;  // Reset for next time.
                            // no reconnect follows, so the pending stop must not carry over
                            _stopIfNoAddressFound = false;
                            TbMessageTitle.Visibility = Visibility.Collapsed;
                            BtnReconn.Visibility = Visibility.Visible;
                            ShowMessage(reason);
                            ParentWindowSetToWindow();
                        }
                        this.ParentWindow?.FlashIfNotActive();
                        break;
                }
            }
        }

        private void OnRdpClientAutoReconnecting(object sender, IMsTscAxEvents_OnAutoReconnectingEvent e)
        {
            _controlAutoReconnectInProgress = true;
            SimpleLogHelper.Debug($"RDP Host: the control is reconnecting by itself, reason = {e.disconnectReason}, attempt = {e.attemptCount}");
        }

        private void OnRdpClientAutoReconnected(object? sender, EventArgs e)
        {
            _controlAutoReconnectInProgress = false;
            SimpleLogHelper.Debug("RDP Host: the control reconnected by itself");
        }

        // Setting the session resolution is a negotiation: we ask for a size and the session
        // answers through this event with the size it actually applied. A different answer (a
        // clamp) comes from the server side - limited mode lists, driver alignment steps - and
        // never depends on the client dpi scale. A matching answer confirms the pending send;
        // a clamped one is adopted as the new state and feeds the clamp counter below, which
        // breaks the resend ping-pong the clamp would otherwise cause.
        private void OnRdpClientRemoteDesktopSizeChange(object sender, IMsTscAxEvents_OnRemoteDesktopSizeChangeEvent e)
        {
            // fires when the session actually applied a display change, or when the size changed inside the session
            SimpleLogHelper.Debug($"RDP Host: OnRemoteDesktopSizeChange {e.width}x{e.height}");
            _hasSeenSessionSizeReport = true;
            _isUpdateSessionDisplayAnswered = true;
            if (MatchesPendingConfirmation(_sessionSizeW, _sessionSizeH, e.width, e.height))
            {
                _pingPongCount = 0;
                return;
            }
            else
            {
                _sessionSizeW = (uint)e.width;
                _sessionSizeH = (uint)e.height;
            }

            // a clamp or a change made inside the session: adopt it as the session state so later comparisons stay sane
            if (_lastUnconfirmedW == (uint)e.width && _lastUnconfirmedH == (uint)e.height)
            {
                _pingPongCount++;
            }
            else
            {
                _lastUnconfirmedW = (uint)e.width;
                _lastUnconfirmedH = (uint)e.height;
                _pingPongCount = 1;
            }
        }

        private void CloseSessionAfterUserCancelled()
        {
            SimpleLogHelper.Debug("RDP Host: close the session, the user cancelled the reconnect");
            // a host waiting for a reconnect cannot reconnect or be closed, so leave that state
            Status = ProtocolHostStatus.Disconnected;
            // the stop happened, so nothing stays pending on a host that is being closed
            _stopIfNoAddressFound = false;
            base.OnClosed?.Invoke(base.ConnectionId);
        }

        // the retry loop hides the text block, so every text must make it visible again
        private void ShowMessage(string text)
        {
            TbMessage.Text = text;
            TbMessage.Visibility = Visibility.Visible;
        }

        private void OnRdpClientConnected(object? sender, EventArgs e)
        {
            SimpleLogHelper.Debug("RDP Host:  RdpOnOnConnected");
            this.ParentWindow?.FlashIfNotActive();

            _rdpClientConnected = true;
            _everConnected = true;
            _retryCount = 0;
            Execute.OnUIThread(() =>
            {
                RdpHost.Visibility = Visibility.Visible;
                GridLoading.Visibility = Visibility.Collapsed;
                GridMessageBox.Visibility = Visibility.Collapsed;

                // if parent is FullScreenWindowView, go to full screen.
                if (ParentWindow is FullScreenWindowView)
                {
                    SimpleLogHelper.Debug("RDP Host: ReConn with full screen");
                    GoFullScreen();
                }
            });
        }

        private void OnRdpClientLoginComplete(object? sender, EventArgs e)
        {
            SimpleLogHelper.Debug("RDP Host:  OnRdpClientLoginComplete");

            OnCanResizeNowChanged?.Invoke();
            RdpHost.Visibility = Visibility.Visible;
            GridLoading.Visibility = Visibility.Collapsed;
            GridMessageBox.Visibility = Visibility.Collapsed;
            ParentWindowResize_StartWatch();
            // the session display may only be touched after the login is done, touching it earlier breaks the negotiation
            _lastLoginTime = DateTime.Now;
            _loginCompleted = true;
            // the login watch only serves AutoResize: other modes never follow the window, running it
            // would just spin ticks until the one-minute cap with the resize guard blocking every send
            if (_rdpSettings.RdpWindowResizeMode is null or ERdpWindowResizeMode.AutoResize)
            {
                // ~7s of forced resends covers slow sessions that silently drop the first display change
                _forcedDisplayChangesAfterLogin = 20;
                // then up to ten one-per-second nudges; spent means stop watching
                _nudgedDisplayChangesAfterLogin = 10;
                // then up to five one-per-second retries of a refused send; spent means give the change up
                _retriedDisplayChangesAfterLogin = 5;
                _loginResizeTimer.Interval = 800;
                _loginResizeTimer.Start();
                ReSizeRdpToControlSize();
            }
        }


        private void OnGoToFullScreenRequested()
        {
            Debug.Assert(_rdpClient != null);
            // make sure ParentWindow is FullScreen Window
            Debug.Assert(ParentWindow != null);
            switch (ParentWindow)
            {
                case null:
                    return;
                case TabWindowView:
                {
                    // full-all-screen session switch to TabWindow, and click "Reconn" button, will entry this case.
                    _rdpClient!.FullScreen = false;
                    LocalityConnectRecorder.RdpCacheUpdate(_rdpSettings.Id, false);
                    return;
                }
            }


            var screenSize = this.GetScreenSizeIfRdpIsFullScreen();

            double width = screenSize.Width / (_primaryScaleFactor / 100.0);
            double height = screenSize.Height / (_primaryScaleFactor / 100.0);
            int ceilingWidth = (int)Math.Ceiling(width);
            int ceilingHeight = (int)Math.Ceiling(height);
            ParentWindow.Dispatcher.Invoke(() =>
            {
                // ! do not remove
                ParentWindow.WindowState = WindowState.Normal;
                ParentWindow.WindowStyle = WindowStyle.None;
                ParentWindow.ResizeMode = ResizeMode.NoResize;

                ParentWindow.Width = ceilingWidth;
                ParentWindow.Height = ceilingHeight;
                ParentWindow.Left = screenSize.Left / (_primaryScaleFactor / 100.0);
                ParentWindow.Top = screenSize.Top / (_primaryScaleFactor / 100.0);
            });

            SimpleLogHelper.Debug($"RDP to FullScreen resize ParentWindow to : W = {ceilingWidth}({width}), H = {ceilingHeight}({height}), while screen size is {screenSize.Width} × {screenSize.Height}, ScaleFactor = {_primaryScaleFactor}");

            // WARNING!: EnableFullAllScreens do not need a SetRdpResolution
            if (_rdpSettings.RdpFullScreenFlag == ERdpFullScreenFlag.EnableFullScreen)
            {
                switch (_rdpSettings.RdpWindowResizeMode)
                {
                    case ERdpWindowResizeMode.Stretch:
                    case ERdpWindowResizeMode.Fixed:
                        SetRdpResolution((uint)(_rdpSettings.RdpWidth ?? 800), (uint)(_rdpSettings.RdpHeight ?? 600), true);
                        break;
                    default:
                        UnifyTracing.Error(new ArgumentOutOfRangeException($"{_rdpSettings.RdpWindowResizeMode} is not processed!"));
                        SetRdpResolution((uint)screenSize.Width, (uint)screenSize.Height, true);
                        break;
                }
            }
        }

        private void OnConnectionBarRestoreWindowCall()
        {
            // make sure ParentWindow is FullScreen Window
            if (ParentWindow is not FullScreenWindowView)
            {
                return;
            }

            // !do not remove
            ParentWindowSetToWindow();
            LocalityConnectRecorder.RdpCacheUpdate(_rdpSettings.Id, false);
            base.OnFullScreen2Window?.Invoke(base.ConnectionId);
        }

        #endregion event handler
    }
}
