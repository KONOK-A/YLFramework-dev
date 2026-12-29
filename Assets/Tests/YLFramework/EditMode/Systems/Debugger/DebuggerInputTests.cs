#if UNITY_EDITOR || DEVELOPMENT_BUILD
using NUnit.Framework;
using YLFramework.Audio;
using YLFramework.Diagnostics;

namespace YLFramework.Tests.Diagnostics
{
    public sealed class DebuggerInputTests
    {
        [Test]
        public void ExactHoldWaitsForAllFingersAndFiresOnce()
        {
            var input = new DebuggerInput();
            Assert.That(input.ConsumeTouches(1, 0), Is.False);
            Assert.That(input.ConsumeTouches(2, 1), Is.False);
            Assert.That(input.ConsumeTouches(3, 2), Is.False);
            Assert.That(input.ConsumeTouches(3, 2.6), Is.False);
            Assert.That(input.ConsumeTouches(3, 5), Is.False);
            Assert.That(input.ConsumeTouches(2, 6), Is.False);
            Assert.That(input.ConsumeTouches(1, 7), Is.False);
            Assert.That(input.ConsumeTouches(0, 8), Is.True);
            Assert.That(input.ConsumeTouches(0, 9), Is.False);
            Assert.That(input.ConsumeTouches(3, 10), Is.False);
            Assert.That(input.ConsumeTouches(0, 10.6), Is.True);
        }

        [Test]
        public void ShortOrInterruptedHoldDoesNotAccumulateElapsedTime()
        {
            var input = new DebuggerInput();
            Assert.That(input.ConsumeTouches(3, 0), Is.False);
            Assert.That(input.ConsumeTouches(0, 0.599), Is.False);
            Assert.That(input.ConsumeTouches(3, 1), Is.False);
            Assert.That(input.ConsumeTouches(2, 1.4), Is.False);
            Assert.That(input.ConsumeTouches(3, 3), Is.False);
            Assert.That(input.ConsumeTouches(0, 3.2), Is.False);
        }

        [TestCase(3)]
        [TestCase(4)]
        public void FourFingersCancelTheWholeGestureEvenAfterHold(int firstCount)
        {
            var input = new DebuggerInput();
            bool audioHeld = false;
            int audioActions = 0;
            double time = 0;
            foreach (int count in new[] { firstCount, firstCount, 4, 4, 3, 3, 0 })
            {
                if (AudioKitDebugWindow.ConsumeFourFingerPress(count, ref audioHeld))
                {
                    audioActions++;
                }
                Assert.That(input.ConsumeTouches(count, time++), Is.False);
            }
            Assert.That(audioActions, Is.EqualTo(1));
            Assert.That(input.ConsumeTouches(3, 8), Is.False);
            Assert.That(input.ConsumeTouches(0, 9), Is.True);
        }

        [Test]
        public void FourthContactOnTheFrameOneFingerEndsBelongsToAudioOnly()
        {
            var input = new DebuggerInput();
            bool audioHeld = false;
            Assert.That(input.ConsumeTouches(3, 0), Is.False);
            Assert.That(input.ConsumeTouches(3, 1), Is.False);
            Assert.That(AudioKitDebugWindow.ConsumeFourFingerPress(4, ref audioHeld), Is.True);
            Assert.That(input.ConsumeTouches(4, 1.1, ended: 1), Is.False);
            Assert.That(input.ConsumeTouches(3, 1.2, ended: 3), Is.False);
            Assert.That(input.ConsumeTouches(0, 1.3), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ResetOrCanceledTouchRequiresFreshContactsAfterCompleteRelease(bool canceled)
        {
            var input = new DebuggerInput();
            Assert.That(input.ConsumeTouches(3, 0), Is.False);
            Assert.That(input.ConsumeTouches(3, 1), Is.False);
            if (canceled)
            {
                Assert.That(input.ConsumeTouches(2, 2, canceled: true), Is.False);
            }
            else
            {
                input.Reset();
            }
            Assert.That(input.ConsumeTouches(3, 3), Is.False);
            Assert.That(input.ConsumeTouches(3, 4), Is.False);
            Assert.That(input.ConsumeTouches(0, 5), Is.False);
            Assert.That(input.ConsumeTouches(3, 6), Is.False);
            Assert.That(input.ConsumeTouches(0, 7), Is.True);
        }
    }
}
#endif
