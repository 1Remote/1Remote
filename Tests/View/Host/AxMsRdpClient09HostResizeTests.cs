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
        private static bool DiffersFromLastSent(uint lastSentW, uint lastSentH, uint lastSentScale, uint w, uint h, uint scale)
        {
            var method = GetPrivateStaticMethod("DiffersFromLastSent");
            return (bool)method.Invoke(null, new object[] { lastSentW, lastSentH, lastSentScale, w, h, scale });
        }

        private static bool ShouldSkipResizeForUnarrangedControl(double hostActualWidth, double hostActualHeight)
        {
            var method = GetPrivateStaticMethod("ShouldSkipResizeForUnarrangedControl");
            return (bool)method.Invoke(null, new object[] { hostActualWidth, hostActualHeight });
        }

        private static string DecideLoginTick(uint lastSentW, uint lastSentH, bool pendingConfirmed, uint nw, uint nh, int forceTicksLeft, double msSinceLastSend)
        {
            var method = GetPrivateStaticMethod("DecideLoginTick");
            return (string)method.Invoke(null, new object[] { lastSentW, lastSentH, pendingConfirmed, nw, nh, forceTicksLeft, msSinceLastSend });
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
        public void DiffersFromLastSent_IsFalse_WhenEverythingMatches()
        {
            Assert.False(DiffersFromLastSent(1600, 900, 150, 1600, 900, 150));
        }

        [Fact]
        public void DiffersFromLastSent_IsTrue_WhenWidthDiffers()
        {
            Assert.True(DiffersFromLastSent(1600, 900, 150, 1601, 900, 150));
        }

        [Fact]
        public void DiffersFromLastSent_IsTrue_WhenHeightDiffers()
        {
            Assert.True(DiffersFromLastSent(1600, 900, 150, 1600, 901, 150));
        }

        [Fact]
        public void DiffersFromLastSent_IsTrue_WhenScaleDiffers()
        {
            Assert.True(DiffersFromLastSent(1600, 900, 150, 1600, 900, 100));
        }

        [Fact]
        public void DiffersFromLastSent_IsTrue_WhenNothingWasSentYet()
        {
            Assert.True(DiffersFromLastSent(0, 0, 0, 800, 600, 100));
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
        public void DecideLoginTick_ForcesAResend_WhileForceTicksRemain_EvenIfTheSizeWasAlreadySent()
        {
            Assert.Equal("Force", DecideLoginTick(1920, 1002, false, 1920, 1002, 20, 800));
        }

        [Fact]
        public void DecideLoginTick_StopsForcing_OnceTheSessionConfirmed_TheAppliedSize()
        {
            Assert.Equal("Aligned", DecideLoginTick(796, 566, true, 796, 566, 15, 300));
        }

        [Fact]
        public void DecideLoginTick_StopsForcing_WhenNoForceTicksRemain()
        {
            Assert.Equal("Nudge", DecideLoginTick(1920, 1002, false, 1920, 1002, 0, 1500));
            Assert.Equal("Wait", DecideLoginTick(1920, 1002, false, 1920, 1002, 0, 500));
        }

        [Fact]
        public void DecideLoginTick_Nudges_Again_OnlyAfterOneSecondSinceTheLastSend()
        {
            Assert.Equal("Nudge", DecideLoginTick(1300, 744, false, 1300, 744, 0, 1000));
            Assert.Equal("Wait", DecideLoginTick(1300, 744, false, 1300, 744, 0, 999));
        }

        [Fact]
        public void DecideLoginTick_IsAligned_OnlyWhenTheSizeMatchesAndTheSessionConfirmedIt()
        {
            Assert.Equal("Aligned", DecideLoginTick(1920, 1002, true, 1920, 1002, 0, 500));
        }

        [Fact]
        public void DecideLoginTick_IsNeverAligned_WhenTheSessionHasNotConfirmed_AMatchingSize()
        {
            Assert.Equal("Nudge", DecideLoginTick(1920, 1002, false, 1920, 1002, 0, 2000));
            Assert.Equal("Wait", DecideLoginTick(1920, 1002, false, 1920, 1002, 0, 100));
        }

        [Fact]
        public void DecideLoginTick_WantsResize_WhenTheControlSizeDiffersFromTheSentSize()
        {
            Assert.Equal("Resize", DecideLoginTick(796, 566, true, 1920, 1002, 0, 100));
            Assert.Equal("Resize", DecideLoginTick(796, 566, false, 1920, 1002, 10, 100));
        }
    }
}
