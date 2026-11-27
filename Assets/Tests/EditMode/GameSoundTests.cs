using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.UI;

namespace BattleOfAges.Tests
{
    /// <summary>
    /// The sounds made in code: every one is finite, has a body, ends quietly and differs between its variants; the
    /// wind loops without a seam; loudness falls with distance. With SFX_DUMP set to a folder they are written there as
    /// WAV files to listen to.
    /// </summary>
    [TestFixture]
    public class GameSoundTests
    {
        [Test]
        public void EverySound_IsFinite_Audible_AndEndsQuietly()
        {
            foreach (GameSound.Kind kind in Enum.GetValues(typeof(GameSound.Kind)))
            {
                float[] a = GameSound.Synth(kind, 0), b = GameSound.Synth(kind, 2);
                Assert.That(a.Length, Is.InRange(GameSound.Rate / 20, GameSound.Rate * 2), kind + ": length");
                double sum = 0, diff = 0;
                float peak = 0f;
                for (int i = 0; i < a.Length; i++)
                {
                    Assert.IsFalse(float.IsNaN(a[i]) || float.IsInfinity(a[i]), kind + " at " + i);
                    peak = Mathf.Max(peak, Mathf.Abs(a[i]));
                    sum += a[i] * a[i];
                    if (i < b.Length) diff += Mathf.Abs(a[i] - b[i]);
                }
                Assert.AreEqual(0.9f, peak, 0.01f, kind + ": peak");
                Assert.Greater(Math.Sqrt(sum / a.Length), 0.03, kind + ": too faint for its length");
                Assert.Less(Mathf.Abs(a[a.Length - 1]), 0.01f, kind + ": ends with a click");
                Assert.Greater(diff / a.Length, 0.01, kind + ": the variants are the same");
            }
        }

        [Test]
        public void TheWind_LoopsWithoutASeam_AndBirdsCall()
        {
            float[] w = Ambience.Wind(10f, 11);
            Assert.AreEqual(10 * GameSound.Rate, w.Length);
            float step = Mathf.Abs(w[w.Length - 1] - w[0]), typical = 0f;
            for (int i = 1; i < w.Length; i++) typical = Mathf.Max(typical, Mathf.Abs(w[i] - w[i - 1]));
            Assert.LessOrEqual(step, typical, "the jump at the loop is no bigger than one inside it");
            for (int s = 40; s < 46; s++)
            {
                float[] bird = Ambience.Bird(s);
                Assert.Greater(bird.Length, GameSound.Rate / 10);
                foreach (float x in bird) Assert.IsFalse(float.IsNaN(x));
            }
        }

        [Test]
        public void Loudness_FallsWithDistance_ToSilence()
        {
            Assert.AreEqual(1f, GameSound.Loudness(0f), 1e-4f);
            Assert.AreEqual(1f, GameSound.Loudness(5f), 1e-4f);
            float last = 1f;
            for (float d = 10f; d <= GameSound.HearRange; d += 10f)
            {
                float g = GameSound.Loudness(d);
                Assert.Less(g, last);
                last = g;
            }
            Assert.AreEqual(0f, GameSound.Loudness(GameSound.HearRange + 1f), 1e-4f);
        }

        [Test]
        public void DistanceCutoff_MufflesHighFrequenciesWithDistance()
        {
            Assert.AreEqual(22000f, GameSound.DistanceCutoff(0f), 1f);
            Assert.AreEqual(22000f, GameSound.DistanceCutoff(18f), 1f);
            float mid = GameSound.DistanceCutoff(50f);
            float far = GameSound.DistanceCutoff(GameSound.HearRange);
            Assert.Less(mid, 22000f);
            Assert.Less(far, mid);
            Assert.GreaterOrEqual(far, 1400f);
        }

        [Test]
        public void Ambience_NightAndProximityLoops_AndOwls_AreValid()
        {
            Assert.IsFalse(Ambience.IsNight(12f));
            Assert.IsTrue(Ambience.IsNight(22f));
            Assert.IsTrue(Ambience.IsNight(3f));

            float[][] loops =
            {
                Ambience.Crickets(4f, 22),
                Ambience.Water(4f, 33),
                Ambience.Campfire(4f, 44),
                Ambience.BattleClatter(4f, 55)
            };
            foreach (float[] loop in loops)
            {
                Assert.AreEqual(4 * GameSound.Rate, loop.Length);
                double sum = 0;
                foreach (float x in loop)
                {
                    Assert.IsFalse(float.IsNaN(x) || float.IsInfinity(x));
                    sum += x * x;
                }
                Assert.Greater(Math.Sqrt(sum / loop.Length), 0.02);
            }

            float[] w8 = Ambience.Water(8f, 33);
            Assert.AreEqual(8 * GameSound.Rate, w8.Length);
            Assert.LessOrEqual(Mathf.Abs(w8[w8.Length - 1] - w8[0]), 0.05f, "water loop seam");

            for (int s = 70; s < 73; s++)
            {
                float[] owl = Ambience.Owl(s);
                Assert.Greater(owl.Length, GameSound.Rate / 2);
                Assert.Less(Mathf.Abs(owl[owl.Length - 1]), 0.01f);
            }
        }

        [Test]
        public void GameMusic_Synth_ProducesValidLoopsForEveryMood()
        {
            foreach (GameMusic.Mood mood in Enum.GetValues(typeof(GameMusic.Mood)))
            {
                float[] d = GameMusic.Synth(mood);
                Assert.AreEqual(8 * GameSound.Rate, d.Length, mood + ": length");
                double sum = 0;
                float peak = 0f;
                foreach (float x in d)
                {
                    Assert.IsFalse(float.IsNaN(x) || float.IsInfinity(x), mood + ": NaN/Inf");
                    peak = Mathf.Max(peak, Mathf.Abs(x));
                    sum += x * x;
                }
                Assert.AreEqual(0.85f, peak, 0.02f, mood + ": peak");
                Assert.Greater(Math.Sqrt(sum / d.Length), 0.03, mood + ": RMS");
            }
        }

        [Test]
        public void UiSound_EveryKind_IsAudibleAndEndsQuietly()
        {
            foreach (UiSound.Kind kind in Enum.GetValues(typeof(UiSound.Kind)))
            {
                float[] d = UiSound.Synth(kind);
                Assert.Greater(d.Length, GameSound.Rate / 40, kind + ": length");
                Assert.Less(Mathf.Abs(d[d.Length - 1]), 0.01f, kind + ": ends quietly");
                double sum = 0;
                float peak = 0f;
                foreach (float x in d)
                {
                    Assert.IsFalse(float.IsNaN(x) || float.IsInfinity(x), kind + ": NaN/Inf");
                    peak = Mathf.Max(peak, Mathf.Abs(x));
                    sum += x * x;
                }
                Assert.Greater(peak, 0.1f, kind + ": peak");
                Assert.Greater(Math.Sqrt(sum / d.Length), 0.01, kind + ": RMS");
            }
        }

        [Test]
        public void SettingsManager_SliderToGain_IsPerceptualAndBounded()
        {
            Assert.AreEqual(0f, Managers.SettingsManager.SliderToGain(-0.5f), 1e-5f);
            Assert.AreEqual(0f, Managers.SettingsManager.SliderToGain(0f), 1e-5f);
            Assert.AreEqual(0.25f, Managers.SettingsManager.SliderToGain(0.5f), 1e-5f);
            Assert.AreEqual(1f, Managers.SettingsManager.SliderToGain(1f), 1e-5f);
            Assert.AreEqual(1f, Managers.SettingsManager.SliderToGain(1.5f), 1e-5f);
        }

        [Test]
        public void GameMusic_EqualPowerWeights_PreservesConstantPower()
        {
            foreach (float t in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
            {
                GameMusic.EqualPowerWeights(t, out float inW, out float outW);
                Assert.GreaterOrEqual(inW, 0f);
                Assert.GreaterOrEqual(outW, 0f);
                Assert.AreEqual(1f, inW * inW + outW * outW, 1e-4f, "t=" + t);
            }
        }

        [Test]
        public void GameSound_PolyphonyScale_AttenuatesCrowdedMix()
        {
            Assert.AreEqual(1f, GameSound.PolyphonyScale(0), 1e-5f);
            Assert.AreEqual(1f, GameSound.PolyphonyScale(3), 1e-5f);
            float prev = 1f;
            foreach (int count in new[] { 4, 8, 16, 24 })
            {
                float s = GameSound.PolyphonyScale(count);
                Assert.Less(s, prev, "voices=" + count);
                Assert.Greater(s, 0.25f, "voices=" + count);
                prev = s;
            }
        }

        [Test]
        public void GameSound_OrthoPan_CentersAtFocusAndPansAcrossViewport()
        {
            Vector3 right = Vector3.right;
            Assert.AreEqual(0f, GameSound.OrthoPan(Vector3.zero, right, 20f, 1.6f), 1e-5f);
            float panRight = GameSound.OrthoPan(new Vector3(16f, 0f, 0f), right, 20f, 1.6f);
            float panLeft = GameSound.OrthoPan(new Vector3(-16f, 0f, 0f), right, 20f, 1.6f);
            Assert.Greater(panRight, 0.2f);
            Assert.Less(panLeft, -0.2f);
            Assert.AreEqual(-panRight, panLeft, 1e-4f);
            Assert.AreEqual(0.65f, GameSound.OrthoPan(new Vector3(200f, 0f, 0f), right, 20f, 1.6f), 1e-4f);
            Assert.AreEqual(-0.65f, GameSound.OrthoPan(new Vector3(-200f, 0f, 0f), right, 20f, 1.6f), 1e-4f);
        }

        [Test]
        public void DumpToWav_WhenAsked()
        {
            string dir = Environment.GetEnvironmentVariable("SFX_DUMP");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("set SFX_DUMP to a folder to write the sounds there");
            Directory.CreateDirectory(dir);
            foreach (GameSound.Kind kind in Enum.GetValues(typeof(GameSound.Kind)))
                for (int v = 0; v < GameSound.Variants; v++) Wav(Path.Combine(dir, $"{kind}_{v}.wav"), GameSound.Synth(kind, v));
            foreach (UiSound.Kind kind in Enum.GetValues(typeof(UiSound.Kind)))
                Wav(Path.Combine(dir, $"Ui_{kind}.wav"), UiSound.Synth(kind));
            Wav(Path.Combine(dir, "Ambience_Wind.wav"), Ambience.Wind(10f, 11));
            Wav(Path.Combine(dir, "Ambience_WaterLoop.wav"), Ambience.Water(8f, 33));
            for (int s = 0; s < 6; s++) Wav(Path.Combine(dir, $"Ambience_Bird_{s}.wav"), Ambience.Bird(40 + s));
        }

        /// <summary>16-bit mono PCM.</summary>
        private static void Wav(string path, float[] d)
        {
            using (var w = new BinaryWriter(File.Create(path)))
            {
                int bytes = d.Length * 2;
                w.Write("RIFF".ToCharArray()); w.Write(36 + bytes); w.Write("WAVE".ToCharArray());
                w.Write("fmt ".ToCharArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(GameSound.Rate); w.Write(GameSound.Rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write("data".ToCharArray()); w.Write(bytes);
                foreach (float x in d) w.Write((short)Mathf.RoundToInt(Mathf.Clamp(x, -1f, 1f) * 32767f));
            }
        }
    }
}
