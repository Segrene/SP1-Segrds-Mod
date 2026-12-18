// StormAudioSynth.cs - Procedural stereo PCM audio generator for WutheringWinds.
// Synthesizes rain, wind howl, close/distant thunder, and St. Elmo electrical static at runtime
// with zero external audio assets (identical on Windows and macOS). C# 7.3 / Unity 2022.3.9f1.
using System;
using UnityEngine;

public class StormAudioBank : IDisposable
{
    public const int SampleRate = 22050;

    public AudioClip RainLoop { get; private set; }
    public AudioClip WindLoop { get; private set; }
    public AudioClip StormRumbleLoop { get; private set; }
    public AudioClip ThunderClose { get; private set; }
    public AudioClip ThunderDistant { get; private set; }
    public AudioClip StaticLoop { get; private set; }

    public void BuildAll()
    {
        Dispose();
        RainLoop = CreateClip("WW_RainLoop", StormAudioSynth.GenerateRainSamples(SampleRate, 4.0f, 101), SampleRate, 2);
        WindLoop = CreateClip("WW_WindLoop", StormAudioSynth.GenerateWindSamples(SampleRate, 4.0f, 202), SampleRate, 2);
        StormRumbleLoop = CreateClip("WW_StormRumbleLoop", StormAudioSynth.GenerateStormRumbleSamples(SampleRate, 6.0f, 263), SampleRate, 2);
        ThunderClose = CreateClip("WW_ThunderClose", StormAudioSynth.GenerateThunderCloseSamples(SampleRate, 4.2f, 303), SampleRate, 2);
        ThunderDistant = CreateClip("WW_ThunderDistant", StormAudioSynth.GenerateThunderDistantSamples(SampleRate, 5.0f, 404), SampleRate, 2);
        StaticLoop = CreateClip("WW_StaticLoop", StormAudioSynth.GenerateStaticSamples(SampleRate, 2.0f, 505), SampleRate, 2);
    }

    static AudioClip CreateClip(string name, float[] interleavedStereo, int sampleRate, int channels)
    {
        int frames = interleavedStereo.Length / channels;
        AudioClip clip = AudioClip.Create(name, frames, channels, sampleRate, false);
        clip.SetData(interleavedStereo, 0);
        return clip;
    }

    public void Dispose()
    {
        DestroyClip(RainLoop); RainLoop = null;
        DestroyClip(WindLoop); WindLoop = null;
        DestroyClip(StormRumbleLoop); StormRumbleLoop = null;
        DestroyClip(ThunderClose); ThunderClose = null;
        DestroyClip(ThunderDistant); ThunderDistant = null;
        DestroyClip(StaticLoop); StaticLoop = null;
    }

    static void DestroyClip(AudioClip c)
    {
        if (c != null) UnityEngine.Object.Destroy(c);
    }
}

public static class StormAudioSynth
{
    static float NextSigned(ref int state)
    {
        state = state * 1664525 + 1013904223;
        return (((state >> 8) & 0x00ffffff) / 8388608f) - 1f;
    }

    static float Next01(ref int state)
    {
        state = state * 1664525 + 1013904223;
        return ((state >> 8) & 0x00ffffff) / 16777216f;
    }

    // Crossfades the tail overlap into the head so loops wrap seamlessly with zero click.
    static void MakeSeamlessLoop(float[] stereo, int frames, int fadeFrames)
    {
        int f = Mathf.Clamp(fadeFrames, 16, frames / 4);
        int startTail = frames - f;
        for (int i = 0; i < f; i++)
        {
            float t = (float)i / f;
            float a = Mathf.Sin(t * Mathf.PI * 0.5f);
            float b = Mathf.Cos(t * Mathf.PI * 0.5f);
            int hi = i * 2;
            int ti = (startTail + i) * 2;
            stereo[hi] = stereo[hi] * a + stereo[ti] * b;
            stereo[hi + 1] = stereo[hi + 1] * a + stereo[ti + 1] * b;
        }
    }

    static void NormalizeSafe(float[] samples, float targetPeak)
    {
        float peak = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            float a = Mathf.Abs(samples[i]);
            if (a > peak) peak = a;
        }
        if (peak < 1e-5f) return;
        float scale = targetPeak / peak;
        for (int i = 0; i < samples.Length; i++)
            samples[i] = Mathf.Clamp(samples[i] * scale, -0.98f, 0.98f);
    }

    // Filtered pink-ish rain bed + subtle high-frequency droplet patter (stereo).
    public static float[] GenerateRainSamples(int sampleRate, float seconds, int seed)
    {
        int frames = Mathf.Max(256, Mathf.RoundToInt(sampleRate * seconds));
        float[] data = new float[frames * 2];
        int rngL = seed * 17 + 3;
        int rngR = seed * 31 + 7;

        float lpL = 0f, lpR = 0f;
        float hpPrevL = 0f, hpPrevR = 0f;
        float dropEnvL = 0f, dropEnvR = 0f;

        for (int i = 0; i < frames; i++)
        {
            float nL = NextSigned(ref rngL);
            float nR = NextSigned(ref rngR);

            // Soft low-pass hiss (steady rain curtain)
            lpL += (nL - lpL) * 0.24f;
            lpR += (nR - lpR) * 0.24f;

            // High-pass shimmer for canopy/air rain spray
            float hpL = nL - hpPrevL; hpPrevL = nL * 0.72f + hpPrevL * 0.28f;
            float hpR = nR - hpPrevR; hpPrevR = nR * 0.72f + hpPrevR * 0.28f;

            // Occasional crisp raindrop ticks
            if (Next01(ref rngL) < 0.0022f) dropEnvL = 0.65f;
            if (Next01(ref rngR) < 0.0022f) dropEnvR = 0.65f;
            dropEnvL *= 0.94f;
            dropEnvR *= 0.94f;

            data[i * 2] = lpL * 0.72f + hpL * 0.16f + nL * dropEnvL * 0.35f;
            data[i * 2 + 1] = lpR * 0.72f + hpR * 0.16f + nR * dropEnvR * 0.35f;
        }

        MakeSeamlessLoop(data, frames, sampleRate / 6);
        NormalizeSafe(data, 0.72f);
        return data;
    }

    // Resonant low-mid howling storm wind with gentle stereo phasing (seamless loop).
    public static float[] GenerateWindSamples(int sampleRate, float seconds, int seed)
    {
        int frames = Mathf.Max(256, Mathf.RoundToInt(sampleRate * seconds));
        float[] data = new float[frames * 2];
        int rng = seed * 53 + 11;

        float lp1L = 0f, lp2L = 0f;
        float lp1R = 0f, lp2R = 0f;
        float bpL = 0f, bpVelL = 0f;
        float bpR = 0f, bpVelR = 0f;
        float invSr = 1f / sampleRate;

        for (int i = 0; i < frames; i++)
        {
            float t = i * invSr;
            // Exact periodic modulation so loop start/end match cleanly
            float phase = (t / seconds) * Mathf.PI * 2f;
            float whistleFreq = 175f + 65f * Mathf.Sin(phase) + 30f * Mathf.Sin(phase * 2f + 0.7f);
            float omega = 2f * Mathf.PI * whistleFreq * invSr;

            float wL = NextSigned(ref rng);
            float wR = NextSigned(ref rng);
            float common = 0.58f * (wL + wR);

            // Deep roaring wind body (2-pole lowpass biased toward heavier low-mid frequencies)
            float inL = common * 0.68f + wL * 0.32f;
            float inR = common * 0.68f + wR * 0.32f;
            lp1L += (inL - lp1L) * 0.030f;
            lp2L += (lp1L - lp2L) * 0.024f;
            lp1R += (inR - lp1R) * 0.030f;
            lp2R += (lp1R - lp2R) * 0.024f;

            // Resonant bandpass howl (subtler so heavy body leads)
            float damp = 0.038f;
            bpVelL += (inL * 0.11f - bpL * omega * omega - bpVelL * damp);
            bpL += bpVelL;
            bpVelR += (inR * 0.11f - bpR * omega * omega - bpVelR * damp);
            bpR += bpVelR;

            float swell = 0.76f + 0.24f * Mathf.Sin(phase + 0.4f);
            data[i * 2] = (float)Math.Tanh((lp2L * 2.15f + bpL * 0.36f) * swell * 1.25f);
            data[i * 2 + 1] = (float)Math.Tanh((lp2R * 2.15f + bpR * 0.36f) * swell * 1.25f);
        }

        MakeSeamlessLoop(data, frames, sampleRate / 4);
        NormalizeSafe(data, 0.86f);
        return data;
    }

    // Deep, heavy, brooding low-frequency storm wall & rolling pressure rumble (seamless stereo loop).
    public static float[] GenerateStormRumbleSamples(int sampleRate, float seconds, int seed)
    {
        int frames = Mathf.Max(512, Mathf.RoundToInt(sampleRate * seconds));
        float[] data = new float[frames * 2];
        int rngL = seed * 67 + 13;
        int rngR = seed * 89 + 31;

        // 3-pole sub-bass bed (~35-75 Hz) + 2-pole heavy low-bass body (~70-150 Hz)
        float s1L = 0f, s2L = 0f, s3L = 0f;
        float s1R = 0f, s2R = 0f, s3R = 0f;
        float b1L = 0f, b2L = 0f;
        float b1R = 0f, b2R = 0f;
        float invSr = 1f / sampleRate;
        float subPhase = 0f;

        for (int i = 0; i < frames; i++)
        {
            float t = i * invSr;
            float phase = (t / seconds) * Mathf.PI * 2f;

            float nL = NextSigned(ref rngL);
            float nR = NextSigned(ref rngR);
            float common = 0.56f * (nL + nR);
            float inL = common * 0.62f + nL * 0.38f;
            float inR = common * 0.62f + nR * 0.38f;

            // Ultra-deep 3-pole sub-bass thundercloud rumble
            float cSub = 0.015f;
            s1L += (inL - s1L) * cSub;
            s2L += (s1L - s2L) * cSub;
            s3L += (s2L - s3L) * (cSub * 1.25f);

            s1R += (inR - s1R) * cSub;
            s2R += (s1R - s2R) * cSub;
            s3R += (s2R - s3R) * (cSub * 1.25f);

            // Heavy low-bass storm pressure body (clearly felt on both headphones & speakers)
            float cBody = 0.036f;
            b1L += (inL - b1L) * cBody;
            b2L += (b1L - b2L) * (cBody * 0.90f);

            b1R += (inR - b1R) * cBody;
            b2R += (b1R - b2R) * (cBody * 0.90f);

            // Slow undulating barometric pressure floor (46-54 Hz, periodic across loop)
            float subHz = 48f + 5f * Mathf.Sin(phase);
            subPhase += 2f * Mathf.PI * subHz * invSr;
            float subTone = Mathf.Sin(subPhase) * (0.08f + 0.04f * Mathf.Sin(phase * 2f + 0.6f));

            // Slow organic stereo storm-wall surges (strictly periodic for seamless loop)
            float swellL = 0.72f + 0.16f * Mathf.Sin(phase) + 0.09f * Mathf.Sin(phase * 2f + 1.1f) + 0.06f * Mathf.Sin(phase * 3f - 0.5f);
            float swellR = 0.72f + 0.16f * Mathf.Sin(phase + 0.85f) + 0.09f * Mathf.Sin(phase * 2f - 0.6f) + 0.06f * Mathf.Sin(phase * 3f + 0.9f);

            float outL = (s3L * 7.8f + b2L * 2.4f + subTone) * swellL;
            float outR = (s3R * 7.8f + b2R * 2.4f + subTone) * swellR;

            // Warm soft saturation boosts heavy perceived loudness without clipping
            data[i * 2] = (float)Math.Tanh(outL * 1.40f);
            data[i * 2 + 1] = (float)Math.Tanh(outR * 1.40f);
        }

        MakeSeamlessLoop(data, frames, sampleRate / 3);
        NormalizeSafe(data, 0.90f);
        return data;
    }

    // Close / direct lightning strike: whip-crack snap + tearing arc + sub-bass thunder boom + rolling decay.
    public static float[] GenerateThunderCloseSamples(int sampleRate, float seconds, int seed)
    {
        int frames = Mathf.Max(512, Mathf.RoundToInt(sampleRate * seconds));
        float[] data = new float[frames * 2];
        int rng = seed * 97 + 19;

        float lp1L = 0f, lp2L = 0f;
        float lp1R = 0f, lp2R = 0f;
        float subPhase = 0f;
        float invSr = 1f / sampleRate;

        for (int i = 0; i < frames; i++)
        {
            float t = i * invSr;
            float nL = NextSigned(ref rng);
            float nR = NextSigned(ref rng);

            // 1. Immediate whip crack (0..80 ms)
            float snapEnv = Mathf.Exp(-t * 36f);
            float snapL = nL * snapEnv * 1.35f;
            float snapR = nR * snapEnv * 1.35f;

            // 2. Mid tearing shockwave (0..0.45 s)
            float tearEnv = Mathf.Exp(-t * 6.5f) * (0.65f + 0.35f * Mathf.Sin(t * 72f));
            float tear = (nL + nR) * 0.5f * tearEnv * 0.75f;

            // 3. Pitch-dropping sub-bass boom (82 Hz -> 32 Hz)
            float subFreq = 32f + 50f * Mathf.Exp(-t * 4.2f);
            subPhase += 2f * Mathf.PI * subFreq * invSr;
            float subBoom = Mathf.Sin(subPhase) * Mathf.Exp(-t * 2.1f) * 0.65f;

            // 4. Rolling thunder echoes (low-pass noise with secondary surges)
            float cutoff = Mathf.Lerp(0.18f, 0.022f, Mathf.Clamp01(t / 1.4f));
            lp1L += (nL - lp1L) * cutoff;
            lp2L += (lp1L - lp2L) * (cutoff * 0.75f);
            lp1R += (nR - lp1R) * cutoff;
            lp2R += (lp1R - lp2R) * (cutoff * 0.75f);

            float rumbleEnv = Mathf.Exp(-t * 0.72f)
                * (0.62f
                   + 0.42f * Mathf.Exp(-Mathf.Pow((t - 0.55f) / 0.28f, 2f))
                   + 0.35f * Mathf.Exp(-Mathf.Pow((t - 1.35f) / 0.45f, 2f))
                   + 0.22f * Mathf.Exp(-Mathf.Pow((t - 2.35f) / 0.55f, 2f)));

            // Smooth end fadeout to zero
            float tailFade = Mathf.Clamp01((seconds - t) / 0.35f);

            float outL = (snapL + tear + subBoom + lp2L * rumbleEnv * 2.8f) * tailFade;
            float outR = (snapR + tear + subBoom + lp2R * rumbleEnv * 2.8f) * tailFade;

            // Soft saturation clip for punch
            data[i * 2] = (float)Math.Tanh(outL * 1.15f);
            data[i * 2 + 1] = (float)Math.Tanh(outR * 1.15f);
        }

        NormalizeSafe(data, 0.94f);
        return data;
    }

    // Distant storm thunder: deep multi-swell rolling rumble with zero sharp crack.
    public static float[] GenerateThunderDistantSamples(int sampleRate, float seconds, int seed)
    {
        int frames = Mathf.Max(512, Mathf.RoundToInt(sampleRate * seconds));
        float[] data = new float[frames * 2];
        int rng = seed * 131 + 29;

        float lp1L = 0f, lp2L = 0f, lp3L = 0f;
        float lp1R = 0f, lp2R = 0f, lp3R = 0f;
        float invSr = 1f / sampleRate;

        for (int i = 0; i < frames; i++)
        {
            float t = i * invSr;
            float nL = NextSigned(ref rng);
            float nR = NextSigned(ref rng);

            float c = 0.028f;
            lp1L += (nL - lp1L) * c;
            lp2L += (lp1L - lp2L) * c;
            lp3L += (lp2L - lp3L) * (c * 1.4f);

            lp1R += (nR - lp1R) * c;
            lp2R += (lp1R - lp2R) * c;
            lp3R += (lp2R - lp3R) * (c * 1.4f);

            float attack = Mathf.Clamp01(t / 0.22f);
            float waves = 0.55f
                + 0.55f * Mathf.Exp(-Mathf.Pow((t - 0.55f) / 0.42f, 2f))
                + 0.48f * Mathf.Exp(-Mathf.Pow((t - 1.65f) / 0.55f, 2f))
                + 0.34f * Mathf.Exp(-Mathf.Pow((t - 2.95f) / 0.65f, 2f));
            float decay = Mathf.Exp(-t * 0.48f);
            float tailFade = Mathf.Clamp01((seconds - t) / 0.45f);
            float env = attack * waves * decay * tailFade;

            data[i * 2] = lp3L * env * 6.5f;
            data[i * 2 + 1] = lp3R * env * 6.5f;
        }

        NormalizeSafe(data, 0.88f);
        return data;
    }

    // St. Elmo's corona hum + crisp electrical static pops (seamless loop).
    public static float[] GenerateStaticSamples(int sampleRate, float seconds, int seed)
    {
        int frames = Mathf.Max(256, Mathf.RoundToInt(sampleRate * seconds));
        float[] data = new float[frames * 2];
        int rng = seed * 173 + 41;
        float invSr = 1f / sampleRate;
        float popL = 0f, popR = 0f;
        float prevL = 0f, prevR = 0f;

        for (int i = 0; i < frames; i++)
        {
            float t = i * invSr;
            float nL = NextSigned(ref rng);
            float nR = NextSigned(ref rng);

            // 120 Hz + 240 Hz corona buzz
            float buzz = Mathf.Sin(2f * Mathf.PI * 120f * t) * 0.18f
                       + Mathf.Sin(2f * Mathf.PI * 240f * t) * 0.10f;

            // High-pass crackle hiss
            float hpL = nL - prevL; prevL = nL * 0.82f + prevL * 0.18f;
            float hpR = nR - prevR; prevR = nR * 0.82f + prevR * 0.18f;

            // Sparse micro-arc snaps
            if (Next01(ref rng) < 0.0038f) popL = (Next01(ref rng) < 0.5f ? -1f : 1f) * 0.95f;
            if (Next01(ref rng) < 0.0038f) popR = (Next01(ref rng) < 0.5f ? -1f : 1f) * 0.95f;
            popL *= 0.82f;
            popR *= 0.82f;

            data[i * 2] = buzz + hpL * 0.22f + popL * 0.72f;
            data[i * 2 + 1] = buzz + hpR * 0.22f + popR * 0.72f;
        }

        MakeSeamlessLoop(data, frames, sampleRate / 10);
        NormalizeSafe(data, 0.76f);
        return data;
    }
}
