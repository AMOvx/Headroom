using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Headroom.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Headroom.Dsp
{
    /// <summary>Uniform-partitioned overlap-save convolution: 8 input channels x 2 ears, 256-sample blocks.</summary>
    public sealed class Convolver
    {
        public const int B = 256, N = 2 * B, K = B + 1;
        readonly FftPlan plan = new(N);
        float[] hRe = Array.Empty<float>(), hIm = Array.Empty<float>();   // [p][c][e][k]
        float[] xRe = Array.Empty<float>(), xIm = Array.Empty<float>();   // FDL [slot][c][k]
        int P, head;
        readonly float[][] prev = Enumerable.Range(0, 8).Select(_ => new float[B]).ToArray();
        readonly float[] re = new float[N], im = new float[N];
        readonly float[] yRe = new float[2 * K], yIm = new float[2 * K];
        readonly object gate = new();

        public void SetFilters(float[][][] irs)
        {
            int L = irs[0][0].Length, p = (L + B - 1) / B;
            var nre = new float[p * 16 * K]; var nim = new float[p * 16 * K];
            var tr = new float[N]; var ti = new float[N];
            for (int pi = 0; pi < p; pi++)
                for (int c = 0; c < 8; c++)
                    for (int e = 0; e < 2; e++)
                    {
                        Array.Clear(tr); Array.Clear(ti);
                        var src = irs[c][e];
                        for (int i = 0; i < B && pi * B + i < L; i++) tr[i] = src[pi * B + i];
                        plan.Run(tr, ti, false);
                        int o = ((pi * 8 + c) * 2 + e) * K;
                        Array.Copy(tr, 0, nre, o, K); Array.Copy(ti, 0, nim, o, K);
                    }
            lock (gate)
            {
                if (p != P) { xRe = new float[p * 8 * K]; xIm = new float[p * 8 * K]; head = 0; P = p; }
                hRe = nre; hIm = nim;
            }
        }

        /// <summary>x: 8 channels of B samples in; y: 2 ears of B samples out.</summary>
        public void Process(float[][] x, float[][] y)
        {
            lock (gate)
            {
                head = (head + 1) % P;
                for (int c = 0; c < 8; c++)
                {
                    Array.Copy(prev[c], 0, re, 0, B); Array.Copy(x[c], 0, re, B, B); Array.Clear(im);
                    Array.Copy(x[c], prev[c], B);
                    plan.Run(re, im, false);
                    int o = (head * 8 + c) * K;
                    Array.Copy(re, 0, xRe, o, K); Array.Copy(im, 0, xIm, o, K);
                }
                Array.Clear(yRe); Array.Clear(yIm);
                for (int p = 0; p < P; p++)
                {
                    int slot = ((head - p) % P + P) % P;
                    for (int c = 0; c < 8; c++)
                    {
                        int xo = (slot * 8 + c) * K;
                        for (int e = 0; e < 2; e++)
                        {
                            int ho = ((p * 8 + c) * 2 + e) * K, yo = e * K;
                            for (int k = 0; k < K; k++)
                            {
                                float ar = xRe[xo + k], ai = xIm[xo + k], br = hRe[ho + k], bi = hIm[ho + k];
                                yRe[yo + k] += ar * br - ai * bi; yIm[yo + k] += ar * bi + ai * br;
                            }
                        }
                    }
                }
                for (int e = 0; e < 2; e++)
                {
                    for (int k = 0; k < K; k++) { re[k] = yRe[e * K + k]; im[k] = yIm[e * K + k]; }
                    for (int k = K; k < N; k++) { re[k] = re[N - k]; im[k] = -im[N - k]; }
                    plan.Run(re, im, true);
                    for (int i = 0; i < B; i++) y[e][i] = re[B + i] / N;
                }
            }
        }
    }

    public sealed class Engine : IWaveProvider, IDisposable
    {
        const int B = Convolver.B, FS = Filters.FS, RING = FS * 2;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(FS, 2);
        readonly Convolver conv = new();
        readonly float[][] ring = Enumerable.Range(0, 8).Select(_ => new float[RING]).ToArray();
        long wpos, rpos; bool primed;
        readonly object rlock = new();
        readonly float[][] xb = Enumerable.Range(0, 8).Select(_ => new float[B]).ToArray();
        readonly float[][] yb = { new float[B], new float[B] };
        int outPos = B;
        readonly Random rnd = new();
        readonly List<int[]> tests = new();
        WasapiOut output; WasapiCapture capture;
        float lim = 1f;
        public float[] Levels { get; } = new float[8];
        public bool Running { get; private set; }
        public string Error { get; private set; } = "";
        public int InChannels { get; private set; }
        public int Dropouts { get; private set; }
        public double LimiterDb => 20 * Math.Log10(lim);
        public double BufferMs { get { lock (rlock) return (wpos - rpos) * 1000.0 / FS + 20; } }
        public float Volume = 1f;
        readonly Dictionary<string, float[][][]> cache = new();
        static readonly int[] Map51 = { 0, 1, 2, 3, 6, 7 };

        public IEnumerable<(string id, string label, string desc)> ListModels()
        {
            foreach (var m in Filters.Models) yield return (m.Id, m.Label, m.Desc);
            foreach (var f in Directory.GetFiles(Paths.Models, "*.wav")) yield return ("file:" + Path.GetFileName(f), Path.GetFileNameWithoutExtension(f), "Imported HeSuVi HRIR");
        }

        float[][][] Model(string id)
        {
            if (!cache.TryGetValue(id, out var m))
                cache[id] = m = id.StartsWith("file:") ? Filters.LoadHeSuVi(Path.Combine(Paths.Models, id[5..]))
                                                     : Filters.Synth(Filters.Models.FirstOrDefault(x => x.Id == id) ?? Filters.Models[0]);
            return m;
        }

        /// <summary>Rebuild the 16 filters: HRTF model (or plain stereo) x width x headphone EQ.</summary>
        public void Configure(string mode, string model, double width, List<Band> bands)
        {
            float[][][] irs;
            if (mode == "stereo")
            {
                irs = Enumerable.Range(0, 8).Select(_ => new[] { new float[512], new float[512] }).ToArray();
                foreach (var (c, e) in new[] { (0, 0), (1, 1), (6, 0), (7, 1), (4, 0), (5, 1) }) irs[c][e][0] = 1;
                irs[2][0][0] = irs[2][1][0] = irs[3][0][0] = irs[3][1][0] = 0.707f;
            }
            else
            {
                try { irs = Model(model); } catch (Exception ex) { Error = "Model failed: " + ex.Message; irs = Model("arena"); }
                irs = irs.Select(c => c.Select(e => (float[])e.Clone()).ToArray()).ToArray();
                if (Math.Abs(width - 1) > 0.01)
                {
                    foreach (var c in new[] { 0, 4, 6 }) for (int i = 0; i < irs[c][1].Length; i++) irs[c][1][i] *= (float)width;
                    foreach (var c in new[] { 1, 5, 7 }) for (int i = 0; i < irs[c][0].Length; i++) irs[c][0][i] *= (float)width;
                }
            }
            int L = irs[0][0].Length, n = 1 << (int)Math.Ceiling(Math.Log2(L + 4096)), keep = L + 2048;
            var H = Filters.Eq(bands, Fft.Freqs(n));
            var outIrs = irs.Select(ch => ch.Select(ir =>
            {
                var X = Fft.Rfft(ir.Select(v => (double)v).ToArray(), n);
                for (int k = 0; k < X.Length; k++) X[k] *= H[k];
                return Fft.Irfft(X, n).Take(keep).Select(v => (float)v).ToArray();
            }).ToArray()).ToArray();
            conv.SetFilters(outIrs);
        }

        public bool Start(MMDevice outDev, MMDevice inDev)
        {
            Stop();
            Error = ""; Dropouts = 0;
            try
            {
                lock (rlock) { wpos = rpos = 0; primed = false; }
                if (inDev != null)
                {
                    capture = new WasapiCapture(inDev, true, 20);
                    InChannels = capture.WaveFormat.Channels;
                    capture.DataAvailable += OnData;
                    capture.RecordingStopped += (s, e) => { if (e.Exception != null) Error = "Capture: " + e.Exception.Message; };
                }
                else InChannels = 0;
                output = new WasapiOut(outDev, AudioClientShareMode.Shared, true, 30);
                output.PlaybackStopped += (s, e) => { if (e.Exception != null) { Error = "Output: " + e.Exception.Message; Running = false; } };
                output.Init(this);
                output.Play();
                capture?.StartRecording();
                Running = true;
                Paths.Write($"engine start out='{outDev.FriendlyName}' in='{inDev?.FriendlyName}' ch={InChannels}");
                return true;
            }
            catch (Exception ex) { Error = ex.Message; Paths.Write("engine start failed: " + ex); Stop(); return false; }
        }

        public void Stop()
        {
            try { capture?.StopRecording(); } catch { }
            try { output?.Stop(); } catch { }
            capture?.Dispose(); output?.Dispose();
            capture = null; output = null; Running = false;
            Array.Clear(Levels);
        }

        void OnData(object s, WaveInEventArgs e)
        {
            var wf = capture.WaveFormat;
            int ch = wf.Channels, bps = wf.BitsPerSample / 8, frames = e.BytesRecorded / (ch * bps);
            bool isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat || (wf.Encoding == WaveFormatEncoding.Extensible && bps == 4);
            lock (rlock)
            {
                for (int i = 0; i < frames; i++)
                {
                    int w = (int)(wpos % RING);
                    for (int c = 0; c < 8; c++) ring[c][w] = 0;
                    for (int c = 0; c < ch; c++)
                    {
                        int p = (i * ch + c) * bps;
                        float v = isFloat ? BitConverter.ToSingle(e.Buffer, p) : bps == 2 ? BitConverter.ToInt16(e.Buffer, p) / 32768f : 0;
                        int dst = ch >= 8 ? (c < 8 ? c : -1) : ch == 6 ? Map51[c] : ch >= 2 ? (c < 2 ? c : -1) : 2;
                        if (dst >= 0) ring[dst][w] = v;
                    }
                    wpos++;
                }
                if (wpos - rpos > RING - B) rpos = wpos - 4 * B;
            }
        }

        void NextBlock()
        {
            lock (rlock)
            {
                long avail = wpos - rpos;
                if (avail > 10 * B) { rpos = wpos - 3 * B; avail = 3 * B; }     // clock drift: catch up
                if (!primed && avail >= 2 * B) primed = true;
                if (primed && avail >= B)
                {
                    for (int c = 0; c < 8; c++)
                        for (int i = 0; i < B; i++) xb[c][i] = ring[c][(int)((rpos + i) % RING)];
                    rpos += B;
                }
                else
                {
                    if (primed && InChannels > 0) { primed = false; Dropouts++; }
                    foreach (var c in xb) Array.Clear(c);
                }
            }
            lock (tests)
                for (int t = tests.Count - 1; t >= 0; t--)
                {
                    var tst = tests[t];
                    bool on = (tst[1] / (FS / 4)) % 2 == 0;
                    for (int i = 0; i < B && tst[1] > 0; i++, tst[1]--)
                        if (on) xb[tst[0]][i] += (float)((rnd.NextDouble() * 2 - 1) * 0.3);
                    if (tst[1] <= 0) tests.RemoveAt(t);
                }
            for (int c = 0; c < 8; c++)
            {
                double sum = 0; var a = xb[c];
                for (int i = 0; i < B; i++) sum += a[i] * a[i];
                Levels[c] = Levels[c] * 0.85f + 0.15f * (float)Math.Sqrt(sum / B);
            }
            conv.Process(xb, yb);
            float pk = 1e-9f;
            for (int i = 0; i < B; i++) { yb[0][i] *= Volume; yb[1][i] *= Volume; pk = Math.Max(pk, Math.Max(Math.Abs(yb[0][i]), Math.Abs(yb[1][i]))); }
            float target = Math.Min(1f, 0.97f / pk);
            lim = target < lim ? target : lim + (1f - lim) * 0.02f;
            for (int i = 0; i < B; i++) { yb[0][i] *= lim; yb[1][i] *= lim; }
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            int frames = count / 8;
            try
            {
                for (int f = 0; f < frames; f++)
                {
                    if (outPos >= B) { NextBlock(); outPos = 0; }
                    BitConverter.TryWriteBytes(new Span<byte>(buffer, offset + f * 8, 4), yb[0][outPos]);
                    BitConverter.TryWriteBytes(new Span<byte>(buffer, offset + f * 8 + 4, 4), yb[1][outPos]);
                    outPos++;
                }
            }
            catch (Exception ex) { Error = ex.Message; Array.Clear(buffer, offset, count); }
            return count;
        }

        public void Test(int channel) { lock (tests) tests.Add(new[] { channel, FS }); }

        public void Dispose() => Stop();
    }
}
