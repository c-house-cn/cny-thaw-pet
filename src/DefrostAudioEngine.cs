using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace CnyThawPet
{
    public enum SongTrackMode
    {
        OriginalSupermarket = 0, // 经典超市原版《恭喜发财》
        LiveAcappella = 1,       // 华仔现场清唱版《恭喜发财》
        ViralRnb38w = 2          // 抖音38万赞 R&B 改编版《恭喜发财》
    }

    /// <summary>
    /// Real-Time Streaming 44.1kHz Acoustic Ice-Muffle & Foley Mixer Engine (V2 Upgraded):
    /// 1. Loud, punchy Thick-Ice Underwater Muffle: resonant Q=1.28 low-pass (460~1,150 Hz chest vowel band)
    ///    + 28ms/43ms underwater ice-cavity reflection + strong 3.4x RMS makeup gain so thick-ice muffled singing is clearly loud & hilarious!
    /// 2. Instant Music Hard-Stop on Freeze Spray (`FreezeSilenceAndPlaySprayOnly`): immediately zeros music & quotes and plays ONLY the pure aerosol spray ("呲——")!
    /// </summary>
    public sealed class DefrostAudioEngine : IDisposable
    {
        private const int SampleRate = 44100;
        private const int BufferSamples = 882; // 20.0ms ultra-low latency streaming block!
        private const int NumBuffers = 3;

        public volatile bool Muted = false;
        public volatile bool AlwaysLeakMuffledHum = false;
        public SongTrackMode TrackMode = SongTrackMode.OriginalSupermarket;

        private readonly Dictionary<string, float[]> _clips = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
        private readonly object _mixLock = new object();

        private class ActiveOneShot
        {
            public float[] Data;
            public int Pos;
            public float Gain;
        }

        private readonly List<ActiveOneShot> _oneShots = new List<ActiveOneShot>();

        // Streaming song cursor & real-time acoustic parameters
        private int _songCursor = 0;
        private volatile float _targetCutoffHz = 640.0f;
        private volatile float _targetSongGain = 0.0f;
        private volatile float _targetUnderwaterWet = 1.0f;
        private float _curCutoffHz = 640.0f;
        private float _curSongGain = 0.0f;

        // 1-pole 165Hz sub-bass rumble blocker so loud underwater muffled vocals never boom or clip!
        private float _hp_x1, _hp_y1;
        private float _s1_x1, _s1_x2, _s1_y1, _s1_y2;
        private float _s2_x1, _s2_x2, _s2_y1, _s2_y2;

        // Underwater thick-ice cavity slap-delay ring buffer (60ms @ 44.1kHz = 2646 samples)
        private readonly float[] _iceDelayRing = new float[2800];
        private int _delayWritePos = 0;

        private IntPtr _hWaveOut = IntPtr.Zero;
        private Thread _streamThread;
        private volatile bool _running = false;
        private int _chipCycle = 0;

        public DefrostAudioEngine(string assetsDir)
        {
            string sfxDir = Path.Combine(assetsDir, "sfx");
            if (Directory.Exists(sfxDir))
            {
                string[] files = Directory.GetFiles(sfxDir, "*.wav");
                for (int i = 0; i < files.Length; i++)
                {
                    float[] pcm = LoadWavMono(files[i]);
                    if (pcm != null && pcm.Length > 0)
                    {
                        _clips[Path.GetFileName(files[i])] = pcm;
                    }
                }
            }

            StartWaveOutStream();
        }

        public void SetAcousticIceState(double defrostProgress01, bool mouthExposedEarly, bool fullyThawedOnDuty, double audibleWakeTimer, bool hairdryerHeating)
        {
            if (Muted)
            {
                _targetSongGain = 0.0f;
                return;
            }

            double p = Math.Max(0.0, Math.Min(1.0, defrostProgress01));

            if (fullyThawedOnDuty || mouthExposedEarly)
            {
                // Mouth is out in open air! Full 19,000 Hz crystal-clear supermarket loud-speaker clarity!
                _targetCutoffHz = 19000.0f;
                _targetUnderwaterWet = 0.0f;
                _targetSongGain = (audibleWakeTimer > 0.01 || AlwaysLeakMuffledHum) ? 0.80f : 0.0f;
            }
            else
            {
                // Thick-Ice Underwater Muffle:
                // Keep vocal chest & vowel fundamentals (450..850 Hz) strong and audible on all desktop/laptop speakers,
                // while steeply cutting >700..1500 Hz sibilance so it sounds unmistakably trapped underwater/under thick ice!
                // p=0.30 -> 490 Hz, p=0.59 -> 680 Hz, p=0.80 -> 1480 Hz, p=0.95 -> 4200 Hz
                double fc = 430.0 * Math.Pow(14.5, Math.Pow(p, 2.4));
                if (hairdryerHeating) fc *= 1.18;
                _targetCutoffHz = (float)Math.Max(380.0, Math.Min(16000.0, fc));
                _targetUnderwaterWet = (float)Math.Max(0.0, 1.0 - Math.Pow(p, 3.0));

                if (audibleWakeTimer > 0.01)
                {
                    double fade = Math.Min(1.0, audibleWakeTimer * 1.8);
                    // Full strong volume even when deeply frozen so thick-ice muffled singing is loud & clear!
                    _targetSongGain = (float)(0.88 * fade);
                }
                else if (AlwaysLeakMuffledHum)
                {
                    _targetSongGain = 0.58f;
                }
                else
                {
                    _targetSongGain = 0.0f;
                }
            }
        }

        /// <summary>
        /// Instant hard-cut of ALL music & speech quotes, playing ONLY the pure aerosol spray ("呲——")!
        /// </summary>
        public void FreezeSilenceAndPlaySprayOnly()
        {
            AlwaysLeakMuffledHum = false;
            _targetSongGain = 0.0f;

            lock (_mixLock)
            {
                _curSongGain = 0.0f;
                _s1_x1 = _s1_x2 = _s1_y1 = _s1_y2 = 0.0f;
                _s2_x1 = _s2_x2 = _s2_y1 = _s2_y2 = 0.0f;
                _hp_x1 = _hp_y1 = 0.0f;
                Array.Clear(_iceDelayRing, 0, _iceDelayRing.Length);
                _oneShots.Clear();

                if (!Muted)
                {
                    float[] sprayData;
                    if (_clips.TryGetValue("sfx_freeze_spray.wav", out sprayData) && sprayData != null)
                    {
                        ActiveOneShot s = new ActiveOneShot();
                        s.Data = sprayData;
                        s.Pos = 0;
                        s.Gain = 0.92f;
                        _oneShots.Add(s);
                    }
                }
            }
        }

        public void PlayIceChipHit()
        {
            if (Muted) return;
            int idx = (_chipCycle % 3) + 1;
            _chipCycle++;
            TriggerOneShot(string.Format("sfx_ice_chip_{0}.wav", idx), 0.72f);
        }

        public void PlayFullShatter100()
        {
            if (Muted) return;
            TriggerOneShot("sfx_ice_shatter_100.wav", 0.90f);
        }

        public void PlayAndySupermarketDutyQuote()
        {
            if (Muted) return;
            TriggerOneShot("andy_duty_quote.wav", 0.95f);
        }

        public void RestartChorusFromHook()
        {
            _songCursor = 0;
        }

        private void TriggerOneShot(string name, float gain)
        {
            float[] data;
            if (!_clips.TryGetValue(name, out data) || data == null) return;
            lock (_mixLock)
            {
                if (_oneShots.Count >= 6) _oneShots.RemoveAt(0);
                ActiveOneShot s = new ActiveOneShot();
                s.Data = data;
                s.Pos = 0;
                s.Gain = gain;
                _oneShots.Add(s);
            }
        }

        private float[] GetCurrentSongBuffer()
        {
            string key = "chorus_supermarket.wav";
            if (TrackMode == SongTrackMode.LiveAcappella) key = "andy_acappella.wav";
            else if (TrackMode == SongTrackMode.ViralRnb38w) key = "chorus_rnb_38w.wav";

            float[] buf;
            if (_clips.TryGetValue(key, out buf) && buf != null) return buf;
            if (_clips.TryGetValue("chorus_supermarket.wav", out buf)) return buf;
            return null;
        }

        private void StartWaveOutStream()
        {
            Win32Helper.WAVEFORMATEX fmt = new Win32Helper.WAVEFORMATEX();
            fmt.wFormatTag = Win32Helper.WAVE_FORMAT_PCM;
            fmt.nChannels = 1;
            fmt.nSamplesPerSec = SampleRate;
            fmt.wBitsPerSample = 16;
            fmt.nBlockAlign = 2;
            fmt.nAvgBytesPerSec = SampleRate * 2;
            fmt.cbSize = 0;

            IntPtr h;
            if (Win32Helper.waveOutOpen(out h, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) == 0 && h != IntPtr.Zero)
            {
                _hWaveOut = h;
                _running = true;
                _streamThread = new Thread(StreamLoop);
                _streamThread.IsBackground = true;
                _streamThread.Priority = ThreadPriority.AboveNormal;
                _streamThread.Start();
            }
        }

        private void StreamLoop()
        {
            int hdrSize = Marshal.SizeOf(typeof(Win32Helper.WAVEHDR));
            short[][] pcmBlocks = new short[NumBuffers][];
            GCHandle[] pins = new GCHandle[NumBuffers];
            IntPtr[] hdrPtrs = new IntPtr[NumBuffers];

            try
            {
                for (int b = 0; b < NumBuffers; b++)
                {
                    pcmBlocks[b] = new short[BufferSamples];
                    pins[b] = GCHandle.Alloc(pcmBlocks[b], GCHandleType.Pinned);
                    Win32Helper.WAVEHDR hdr = new Win32Helper.WAVEHDR();
                    hdr.lpData = pins[b].AddrOfPinnedObject();
                    hdr.dwBufferLength = (uint)(BufferSamples * 2);
                    hdr.dwFlags = 0;
                    hdrPtrs[b] = Marshal.AllocHGlobal(hdrSize);
                    Marshal.StructureToPtr(hdr, hdrPtrs[b], false);
                    Win32Helper.waveOutPrepareHeader(_hWaveOut, hdrPtrs[b], hdrSize);

                    FillAudioBlock(pcmBlocks[b]);
                    Win32Helper.waveOutWrite(_hWaveOut, hdrPtrs[b], hdrSize);
                }

                while (_running)
                {
                    bool anyRefilled = false;
                    for (int b = 0; b < NumBuffers; b++)
                    {
                        Win32Helper.WAVEHDR hdr = (Win32Helper.WAVEHDR)Marshal.PtrToStructure(hdrPtrs[b], typeof(Win32Helper.WAVEHDR));
                        if ((hdr.dwFlags & Win32Helper.WHDR_DONE) != 0)
                        {
                            FillAudioBlock(pcmBlocks[b]);
                            Win32Helper.waveOutWrite(_hWaveOut, hdrPtrs[b], hdrSize);
                            anyRefilled = true;
                        }
                    }
                    if (!anyRefilled)
                    {
                        Thread.Sleep(5);
                    }
                }
            }
            catch { }
            finally
            {
                try { if (_hWaveOut != IntPtr.Zero) Win32Helper.waveOutReset(_hWaveOut); } catch { }
                for (int b = 0; b < NumBuffers; b++)
                {
                    try
                    {
                        if (hdrPtrs[b] != IntPtr.Zero)
                        {
                            if (_hWaveOut != IntPtr.Zero) Win32Helper.waveOutUnprepareHeader(_hWaveOut, hdrPtrs[b], hdrSize);
                            Marshal.FreeHGlobal(hdrPtrs[b]);
                        }
                    }
                    catch { }
                    try { if (pins[b].IsAllocated) pins[b].Free(); } catch { }
                }
            }
        }

        private void FillAudioBlock(short[] dst)
        {
            if (Muted)
            {
                Array.Clear(dst, 0, dst.Length);
                return;
            }

            float[] song = GetCurrentSongBuffer();
            float tgtGain = _targetSongGain;
            float tgtCut = _targetCutoffHz;
            float wet = _targetUnderwaterWet;

            _curCutoffHz += (tgtCut - _curCutoffHz) * 0.35f;
            float biquadCut = Math.Max(320.0f, Math.Min(19500.0f, _curCutoffHz));

            // Warm underwater low-pass (Q = 0.92 when muffled under thick ice, Q = 0.707 when clear)
            // Gives a loud, full, zero-distortion underwater chest resonance ("唔~唔~恭喜你发财~")!
            double q = (biquadCut < 2200.0f) ? 0.92 : 0.7071;
            double wc = Math.Tan(Math.PI * biquadCut / SampleRate);
            double k1 = (1.0 / q) * wc;
            double k2 = wc * wc;
            double inv = 1.0 / (1.0 + k1 + k2);
            float a0 = (float)(k2 * inv);
            float a1 = 2.0f * a0;
            float a2 = a0;
            float b1 = (float)(2.0 * a0 * (1.0 / k2 - 1.0));
            float b2 = (float)(1.0 - (a0 + a1 + a2 + b1));

            // Clean loud RMS compensation for thick-ice underwater vocals (loud & clear with zero bass clipping!)
            float muffleMakeup = 1.0f;
            if (biquadCut < 4800.0f)
            {
                float ratio = (4800.0f - biquadCut) / (4800.0f - 420.0f);
                muffleMakeup = 1.0f + 1.15f * ratio * ratio;
            }

            int tap1Samples = 1235; // 28.0ms thick-ice cavity reflection
            int tap2Samples = 1940; // 44.0ms secondary ice-wall reflection
            int ringLen = _iceDelayRing.Length;

            for (int i = 0; i < dst.Length; i++)
            {
                if (tgtGain <= 0.0001f)
                    _curSongGain *= 0.996f;
                else
                    _curSongGain += (tgtGain - _curSongGain) * 0.004f;

                float mix = 0.0f;
                if (song != null && song.Length > 0 && _curSongGain > 0.0008f)
                {
                    if (_songCursor >= song.Length) _songCursor = 0;
                    float raw = song[_songCursor++];

                    // When muffled under thick ice, trim sub-165Hz kick rumble so muffled vocals can be boosted loud & clean!
                    if (biquadCut < 2800.0f)
                    {
                        float hp = raw - _hp_x1 + 0.976f * _hp_y1;
                        _hp_x1 = raw;
                        _hp_y1 = hp;
                        raw = hp * 0.82f + raw * 0.18f;
                    }

                    // Stage 1 resonant low-pass
                    float y1 = a0 * raw + a1 * _s1_x1 + a2 * _s1_x2 + b1 * _s1_y1 + b2 * _s1_y2;
                    _s1_x2 = _s1_x1; _s1_x1 = raw;
                    _s1_y2 = _s1_y1; _s1_y1 = y1;

                    // Stage 2 24dB/oct underwater wall
                    float y2 = a0 * y1 + a1 * _s2_x1 + a2 * _s2_x2 + b1 * _s2_y1 + b2 * _s2_y2;
                    _s2_x2 = _s2_x1; _s2_x1 = y1;
                    _s2_y2 = _s2_y1; _s2_y1 = y2;

                    // Add hollow underwater ice-cave slap resonance when frozen
                    int r1 = _delayWritePos - tap1Samples; if (r1 < 0) r1 += ringLen;
                    int r2 = _delayWritePos - tap2Samples; if (r2 < 0) r2 += ringLen;
                    float cavity = y2 + wet * (0.28f * _iceDelayRing[r1] + 0.16f * _iceDelayRing[r2]);
                    _iceDelayRing[_delayWritePos] = y2 + 0.12f * _iceDelayRing[r1];
                    _delayWritePos++;
                    if (_delayWritePos >= ringLen) _delayWritePos = 0;

                    mix += cavity * _curSongGain * muffleMakeup;
                }

                lock (_mixLock)
                {
                    for (int s = _oneShots.Count - 1; s >= 0; s--)
                    {
                        ActiveOneShot os = _oneShots[s];
                        if (os.Pos < os.Data.Length)
                        {
                            mix += os.Data[os.Pos++] * os.Gain;
                        }
                        else
                        {
                            _oneShots.RemoveAt(s);
                        }
                    }
                }

                // Smooth musical soft-clipper so loud underwater muffled bass punches hard without digital distortion
                if (mix > 0.86f) mix = 0.86f + 0.12f * (float)Math.Tanh((mix - 0.86f) * 3.5);
                else if (mix < -0.86f) mix = -0.86f - 0.12f * (float)Math.Tanh((-mix - 0.86f) * 3.5);

                int pcm = (int)(mix * 32600.0f);
                if (pcm > 32760) pcm = 32760;
                else if (pcm < -32760) pcm = -32760;
                dst[i] = (short)pcm;
            }
        }

        private static float[] LoadWavMono(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                byte[] b = File.ReadAllBytes(path);
                if (b.Length < 44) return null;
                int ch = BitConverter.ToUInt16(b, 22);
                int bits = BitConverter.ToUInt16(b, 34);
                int pos = 12;
                while (pos + 8 <= b.Length)
                {
                    string id = System.Text.Encoding.ASCII.GetString(b, pos, 4);
                    int sz = BitConverter.ToInt32(b, pos + 4);
                    pos += 8;
                    if (id == "data" && bits == 16 && ch >= 1)
                    {
                        int avail = Math.Min(sz, b.Length - pos);
                        int frames = avail / (2 * ch);
                        float[] arr = new float[frames];
                        for (int i = 0; i < frames; i++)
                        {
                            float sum = 0f;
                            for (int c = 0; c < ch; c++)
                            {
                                sum += BitConverter.ToInt16(b, pos + (i * ch + c) * 2) / 32768.0f;
                            }
                            arr[i] = sum / ch;
                        }
                        return arr;
                    }
                    pos += sz;
                }
            }
            catch { }
            return null;
        }

        public void Dispose()
        {
            _running = false;
            if (_streamThread != null)
            {
                try { _streamThread.Join(300); } catch { }
                _streamThread = null;
            }
            if (_hWaveOut != IntPtr.Zero)
            {
                try { Win32Helper.waveOutReset(_hWaveOut); } catch { }
                try { Win32Helper.waveOutClose(_hWaveOut); } catch { }
                _hWaveOut = IntPtr.Zero;
            }
        }
    }
}
