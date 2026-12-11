using System;
using System.Reflection;
using _1RM.View.Host.ProtocolHosts;
using Xunit;

namespace Tests.View.Host
{
    /// <summary>
    /// The rdp host used to resize the session while the control had no real layout yet
    /// or resend a size it had already sent. These helpers pin the two decisions the fix
    /// relies on: never trust a size from an unarranged host, never resend a sent size.
    /// </summary>
    public class AxMsRdpClient09HostResizeTests
    {
        private static bool DiffersFromSessionSize(uint sessionSizeW, uint sessionSizeH, uint lastUpdateSessionDisplayScale, uint w, uint h, uint scale)
        {
            var method = GetPrivateStaticMethod("DiffersFromSessionSize");
            return (bool)method.Invoke(null, new object[] { sessionSizeW, sessionSizeH, lastUpdateSessionDisplayScale, w, h, scale });
        }

        private static bool ShouldSkipResizeForUnarrangedControl(double hostActualWidth, double hostActualHeight)
        {
            var method = GetPrivateStaticMethod("ShouldSkipResizeForUnarrangedControl");
            return (bool)method.Invoke(null, new object[] { hostActualWidth, hostActualHeight });
        }

        private static string DecideLoginTick(uint sessionSizeW, uint sessionSizeH, bool isUpdateSessionDisplayAnswered, uint nw, uint nh, int forcedSendsLeft, int nudgedSendsLeft, double msSinceSent, int pingPongCount, uint scalePercent)
        {
            return DecideLoginTick(sessionSizeW, sessionSizeH, isUpdateSessionDisplayAnswered, nw, nh, forcedSendsLeft, nudgedSendsLeft, msSinceSent, pingPongCount, scalePercent, sessionReportedSize: false);
        }

        private static string DecideLoginTick(uint sessionSizeW, uint sessionSizeH, bool isUpdateSessionDisplayAnswered, uint nw, uint nh, int forcedSendsLeft, int nudgedSendsLeft, double msSinceSent, int pingPongCount, uint scalePercent, bool sessionReportedSize)
        {
            return DecideLoginTick(sessionSizeW, sessionSizeH, isUpdateSessionDisplayAnswered, nw, nh, forcedSendsLeft, nudgedSendsLeft, msSinceSent, pingPongCount, scalePercent, sessionReportedSize, failedSendPending: false);
        }

        private static string DecideLoginTick(uint sessionSizeW, uint sessionSizeH, bool isUpdateSessionDisplayAnswered, uint nw, uint nh, int forcedSendsLeft, int nudgedSendsLeft, double msSinceSent, int pingPongCount, uint scalePercent, bool sessionReportedSize, bool failedSendPending, int retriedSendsLeft = 5)
        {
            var method = GetPrivateStaticMethod("DecideLoginTick");
            return (string)method.Invoke(null, new object[] { sessionSizeW, sessionSizeH, isUpdateSessionDisplayAnswered, nw, nh, forcedSendsLeft, nudgedSendsLeft, msSinceSent, pingPongCount, scalePercent, sessionReportedSize, failedSendPending, retriedSendsLeft });
        }

        private static uint ApplyScaleCompensation(uint width, uint height, uint scalePercent, bool transparentColor)
        {
            var method = GetPrivateStaticMethod("ApplyScaleCompensation");
            return (uint)method.Invoke(null, new object[] { width, height, scalePercent, transparentColor });
        }

        private static uint ExpectedSessionHeight(bool isFullScreen, uint controlWidth, uint controlHeight, uint scalePercent, bool transparentColor)
        {
            var method = GetPrivateStaticMethod("ExpectedSessionHeight");
            return (uint)method.Invoke(null, new object[] { isFullScreen, controlWidth, controlHeight, scalePercent, transparentColor });
        }

        private static bool MatchesPendingConfirmation(uint pendingW, uint pendingH, int eventWidth, int eventHeight)
        {
            var method = GetPrivateStaticMethod("MatchesPendingConfirmation");
            return (bool)method.Invoke(null, new object[] { pendingW, pendingH, eventWidth, eventHeight });
        }

        private static MethodInfo GetPrivateStaticMethod(string name)
        {
            var type = typeof(AxMsRdpClient09Host);
            var method = type.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
            if (method == null)
                throw new InvalidOperationException($"private static method {name} not found on {type.Name}");
            return method;
        }

        [Fact]
        public void DiffersFromSessionSize_IsFalse_WhenEverythingMatches()
        {
            Assert.False(DiffersFromSessionSize(1600, 900, 150, 1600, 900, 150));
        }

        [Fact]
        public void DiffersFromSessionSize_IsTrue_WhenWidthDiffers()
        {
            Assert.True(DiffersFromSessionSize(1600, 900, 150, 1601, 900, 150));
        }

        [Fact]
        public void DiffersFromSessionSize_IsTrue_WhenHeightDiffers()
        {
            Assert.True(DiffersFromSessionSize(1600, 900, 150, 1600, 901, 150));
        }

        [Fact]
        public void DiffersFromSessionSize_IsTrue_WhenScaleDiffers()
        {
            Assert.True(DiffersFromSessionSize(1600, 900, 150, 1600, 900, 100));
        }

        [Fact]
        public void DiffersFromSessionSize_IsTrue_WhenNothingWasSentYet()
        {
            Assert.True(DiffersFromSessionSize(0, 0, 0, 800, 600, 100));
        }

        [Fact]
        public void ShouldSkipResizeForUnarrangedControl_IsTrue_WhenHostNeverArranged()
        {
            Assert.True(ShouldSkipResizeForUnarrangedControl(0, 0));
        }

        [Fact]
        public void ShouldSkipResizeForUnarrangedControl_IsTrue_WhenOneSideIsTiny()
        {
            Assert.True(ShouldSkipResizeForUnarrangedControl(49, 600));
            Assert.True(ShouldSkipResizeForUnarrangedControl(1200, 0));
        }

        [Fact]
        public void ShouldSkipResizeForUnarrangedControl_IsFalse_WhenHostHasRealLayout()
        {
            Assert.False(ShouldSkipResizeForUnarrangedControl(50, 300));
            Assert.False(ShouldSkipResizeForUnarrangedControl(1200, 800));
        }

        [Fact]
        public void MatchesPendingConfirmation_IsTrue_WhenTheEventReportsExactlyThePendingSize()
        {
            Assert.True(MatchesPendingConfirmation(1300, 744, 1300, 744));
        }

        [Fact]
        public void MatchesPendingConfirmation_IsTrue_WithinOnePixelRounding()
        {
            Assert.True(MatchesPendingConfirmation(1300, 744, 1301, 745));
        }

        [Fact]
        public void MatchesPendingConfirmation_IsFalse_WhenTheEventReportsAnotherSize()
        {
            Assert.False(MatchesPendingConfirmation(1300, 744, 1920, 1002));
        }

        [Fact]
        public void MatchesPendingConfirmation_IsFalse_WhenTheDifferenceExceedsOnePixel()
        {
            Assert.False(MatchesPendingConfirmation(1300, 744, 1302, 744));
        }

        [Fact]
        public void ApplyScaleCompensation_Trims2_On150Percent_WithAnOpaqueColor()
        {
            Assert.Equal(898u, ApplyScaleCompensation(1000, 900, 150, false));
        }

        [Fact]
        public void ApplyScaleCompensation_Trims1_On150Percent_WithATransparentColor()
        {
            Assert.Equal(899u, ApplyScaleCompensation(1000, 900, 150, true));
        }

        [Fact]
        public void ApplyScaleCompensation_Trims4_On175Percent_WithAnOpaqueColor()
        {
            Assert.Equal(896u, ApplyScaleCompensation(1000, 900, 175, false));
        }

        [Fact]
        public void ApplyScaleCompensation_Trims2_On175Percent_WithATransparentColor()
        {
            Assert.Equal(898u, ApplyScaleCompensation(1000, 900, 175, true));
        }

        [Fact]
        public void ApplyScaleCompensation_TrimsNothing_On125And200And100Percent()
        {
            Assert.Equal(900u, ApplyScaleCompensation(1000, 900, 125, false));
            Assert.Equal(900u, ApplyScaleCompensation(1000, 900, 200, false));
            Assert.Equal(900u, ApplyScaleCompensation(1000, 900, 100, false));
        }

        [Fact]
        public void ApplyScaleCompensation_TrimsNothing_WhenTheCompensationIsNotSmallerThanTheHeight()
        {
            Assert.Equal(2u, ApplyScaleCompensation(100, 2, 150, false));
        }

        [Fact]
        public void ExpectedSessionHeight_ReturnsTheRawHeight_WhenTheSessionIsFullScreen()
        {
            Assert.Equal(1080u, ExpectedSessionHeight(true, 1920, 1080, 150, false));
        }

        [Fact]
        public void ExpectedSessionHeight_AppliesTheCompensation_WhenTheSessionIsWindowed()
        {
            Assert.Equal(1078u, ExpectedSessionHeight(false, 1920, 1080, 150, false));
            Assert.Equal(1080u, ExpectedSessionHeight(false, 1920, 1080, 100, false));
        }

        [Fact]
        public void DecideLoginTick_ForcesAResend_WhileForceTicksRemain()
        {
            Assert.Equal("Force", DecideLoginTick(1920, 1002, false, 1920, 1002, 20, 10, 800, 0, 150));
        }

        [Fact]
        public void DecideLoginTick_StopsForcing_OnceTheSessionConfirmed_TheAppliedSize()
        {
            Assert.Equal("Aligned", DecideLoginTick(796, 566, true, 796, 566, 15, 10, 300, 0, 150));
        }

        [Fact]
        public void DecideLoginTick_Nudges_AfterForceTicksRunOut_AndTheSecondHasPassed()
        {
            Assert.Equal("Nudge", DecideLoginTick(1920, 1002, false, 1920, 1002, 0, 10, 1500, 0, 150));
            Assert.Equal("Wait", DecideLoginTick(1920, 1002, false, 1920, 1002, 0, 10, 500, 0, 150));
        }

        [Fact]
        public void DecideLoginTick_Nudges_Again_OnlyAfterOneSecondSinceTheLastSend()
        {
            Assert.Equal("Nudge", DecideLoginTick(1300, 744, false, 1300, 744, 0, 10, 1000, 0, 150));
            Assert.Equal("Wait", DecideLoginTick(1300, 744, false, 1300, 744, 0, 10, 999, 0, 150));
        }

        [Fact]
        public void DecideLoginTick_IsAligned_WhenTheSizeMatchesAndTheSessionConfirmedIt()
        {
            Assert.Equal("Aligned", DecideLoginTick(1920, 1002, true, 1920, 1002, 0, 10, 500, 0, 150));
        }

        [Fact]
        public void DecideLoginTick_Aligns_WhenTheNudgeBudgetIsSpent_EvenWithoutConfirmation()
        {
            // a matching send already kicked the session; once the budget is spent the session
            // is at this size (or cannot be moved) and watching longer only flickers the desktop
            Assert.Equal("Aligned", DecideLoginTick(1429, 810, false, 1429, 810, 0, 0, 100, 0, 125));
            Assert.Equal("Aligned", DecideLoginTick(1429, 810, false, 1429, 810, 0, 0, 8000, 0, 125));
        }

        [Fact]
        public void DecideLoginTick_Clamps_WhenTheSessionKeepsReportingTheSameUnmatchedSize()
        {
            Assert.Equal("ClampStop", DecideLoginTick(1050, 1078, true, 1920, 1078, 0, 10, 100, 5, 150));
        }

        [Fact]
        public void DecideLoginTick_ClampWinsOverForceNudgeAndResize_WhenTheCountHitsTheLimit()
        {
            Assert.Equal("ClampStop", DecideLoginTick(1050, 1078, false, 1920, 1078, 20, 10, 100, 5, 150));
        }

        [Fact]
        public void DecideLoginTick_DoesNotClamp_BelowTheCountLimit()
        {
            Assert.Equal("Resize", DecideLoginTick(1050, 1078, true, 1920, 1078, 0, 10, 100, 4, 150));
        }

        [Fact]
        public void DecideLoginTick_175PercentOscillation_IsAbsorbedByTheBand_InsteadOfResending()
        {
            // 175%: layout jitter flips the control readout between 1655 and 1657 (band = 2)
            Assert.Equal("Aligned", DecideLoginTick(1657, 1655, true, 1655, 1655, 0, 10, 300, 0, 175));
            Assert.Equal("Force", DecideLoginTick(1657, 1655, false, 1655, 1655, 10, 10, 300, 0, 175));
            Assert.Equal("Nudge", DecideLoginTick(1657, 1655, false, 1655, 1655, 0, 10, 3000, 0, 175));
        }

        [Fact]
        public void DecideLoginTick_200Percent_BandOfThree_CoversTheSameJitter_ButNotARealChange()
        {
            Assert.Equal("Force", DecideLoginTick(1655, 1657, false, 1657, 1657, 10, 10, 300, 0, 200));
            Assert.Equal("Force", DecideLoginTick(1655, 1658, false, 1657, 1657, 10, 10, 300, 0, 200));
            Assert.Equal("Resize", DecideLoginTick(1653, 1657, false, 1657, 1657, 10, 10, 300, 0, 200));
        }

        [Fact]
        public void DecideLoginTick_BandBoundary_AtTheLimit_IsAbsorbed_OneOverIt_Resizes()
        {
            Assert.Equal("Force", DecideLoginTick(1000, 998, false, 1000, 1000, 10, 10, 300, 0, 150));
            Assert.Equal("Resize", DecideLoginTick(1000, 997, false, 1000, 1000, 10, 10, 300, 0, 150));
        }

        [Fact]
        public void DecideLoginTick_KeepsForcingOrNudging_InsideTheBudgetWindow()
        {
            Assert.Equal("Force", DecideLoginTick(1429, 810, false, 1429, 810, 10, 10, 3000, 0, 125));
            Assert.Equal("Nudge", DecideLoginTick(1429, 810, false, 1429, 810, 0, 10, 3000, 0, 125));
        }

        [Fact]
        public void DecideLoginTick_TrustsAnAlignedSize_OnceTheSessionHasReportedASize()
        {
            // a session that reported its size answers on the display channel, so an aligned
            // size is the applied one; the blind resend burst would only flicker the desktop
            Assert.Equal("Aligned", DecideLoginTick(1203, 749, false, 1203, 749, 20, 10, 300, 0, 100, sessionReportedSize: true));
        }

        [Fact]
        public void DecideLoginTick_StillResizes_WhenTheSizeDiffers_EvenIfTheSessionReportedASize()
        {
            Assert.Equal("Resize", DecideLoginTick(1203, 749, false, 1920, 1002, 20, 10, 300, 0, 100, sessionReportedSize: true));
        }

        [Fact]
        public void DecideLoginTick_ClampStillWins_WhenTheSessionReportedASize()
        {
            Assert.Equal("ClampStop", DecideLoginTick(1050, 1078, false, 1920, 1078, 20, 10, 100, 5, 150, sessionReportedSize: true));
        }

        [Fact]
        public void DecideLoginTick_KeepsTheBlindResend_WhenTheSessionNeverReportedASize()
        {
            // a silent session may have dropped the change, the burst stays its only lever
            Assert.Equal("Force", DecideLoginTick(1203, 749, false, 1203, 749, 20, 10, 300, 0, 100, sessionReportedSize: false));
            Assert.Equal("Nudge", DecideLoginTick(1203, 749, false, 1203, 749, 0, 10, 3000, 0, 100, sessionReportedSize: false));
        }

        [Fact]
        public void DecideLoginTick_Retries_AFailedSend_EvenWhenTheSessionReportedASize()
        {
            // the aligned size may hide a send that never went through (8000FFFF on slow
            // sessions); the retry must run before the session-reported shortcut stops
            // the watch, or the next tab switch applies the dropped change with a flicker
            Assert.Equal("Retry", DecideLoginTick(1920, 1020, false, 1920, 1020, 20, 10, 5000, 0, 100, sessionReportedSize: true, failedSendPending: true));
        }

        [Fact]
        public void DecideLoginTick_Waits_BetweenRetries_OfAFailedSend()
        {
            Assert.Equal("Wait", DecideLoginTick(1920, 1020, false, 1920, 1020, 20, 10, 500, 0, 100, sessionReportedSize: true, failedSendPending: true));
        }

        [Fact]
        public void DecideLoginTick_StillResizes_WhenARealSizeChange_WaitsBehindAFailedSend()
        {
            Assert.Equal("Resize", DecideLoginTick(1203, 749, false, 1920, 1002, 20, 10, 5000, 0, 100, sessionReportedSize: true, failedSendPending: true));
        }

        [Fact]
        public void DecideLoginTick_StopsForARetry_OnceTheResendGoesThrough()
        {
            // the resend succeeded and cleared the flag, the session-reported shortcut resumes
            Assert.Equal("Aligned", DecideLoginTick(1920, 1020, false, 1920, 1020, 20, 10, 5000, 0, 100, sessionReportedSize: true, failedSendPending: false));
        }

        [Fact]
        public void DecideLoginTick_GivesUpRetrying_OnceTheRetryBudgetIsSpent()
        {
            // five refusals are enough evidence the send will not go through, the
            // session-reported shortcut resumes instead of waiting to the minute wall
            Assert.Equal("Aligned", DecideLoginTick(1920, 1020, false, 1920, 1020, 20, 10, 5000, 0, 100, sessionReportedSize: true, failedSendPending: true, retriedSendsLeft: 0));
        }

        [Fact]
        public void DecideLoginTick_FallsBackToForce_WhenTheRetryBudgetIsSpent_WithoutASessionReport()
        {
            // a silent session may have dropped the change, the blind burst stays its only lever
            Assert.Equal("Force", DecideLoginTick(1203, 749, false, 1203, 749, 20, 10, 5000, 0, 100, sessionReportedSize: false, failedSendPending: true, retriedSendsLeft: 0));
        }
    }
}
