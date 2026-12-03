using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Headroom.Core;

namespace Headroom.Dsp
{
    /// <summary>Radix-2 complex FFT. Float plan for the real-time path, double helpers for filter design.</summary>
    public sealed class FftPlan
    {
        public readonly int N;
        readonly int[] rev; readonly float[] cos, sin;
        public FftPlan(int n)
        {
            N = n; rev = new int[n]; cos = new float[n / 2]; sin = new float[n / 2];
            int bits = (int)Math.Log2(n);
            for (int i = 0; i < n; i++) { int r = 0; for (int b = 0; b < bits; b++) r |= ((i >> b) & 1) << (bits - 1 - b); rev[i] = r; }
            for (int i = 0; i < n / 2; i++) { cos[i] = (float)Math.Cos(2 * Math.PI * i / n); sin[i] = (float)-Math.Sin(2 * Math.PI * i / n); }
        }
        public void Run(float[] re, float[] im, bool inverse)
        {
            int n = N;
            for (int i = 0; i < n; i++) { int j = rev[i]; if (j > i) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); } }
            for (int size = 2; size <= n; size <<= 1)
            {
                int half = size >> 1, step = n / size;
                for (int s = 0; s < n; s += size)
                    for (int k = 0; k < half; k++)
                    {
                        float wr = cos[k * step], wi = inverse ? -sin[k * step] : sin[k * step];
                        int a = s + k, b = a + half;
                        float tr = re[b] * wr - im[b] * wi, ti = re[b] * wi + im[b] * wr;
                        re[b] = re[a] - tr; im[b] = im[a] - ti; re[a] += tr; im[a] += ti;
                    }
            }
        }
    }

    public static class Fft
    {
        static void Run(Complex[] a, bool inv)
        {
            int n = a.Length;
            for (int i = 1, j = 0; i < n; i++) { int bit = n >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit; if (i < j) (a[i], a[j]) = (a[j], a[i]); }
            for (int len = 2; len <= n; len <<= 1)
            {
                var w = Complex.FromPolarCoordinates(1, (inv ? 2 : -2) * Math.PI / len);
                for (int i = 0; i < n; i += len) { var wn = Complex.One; for (int k = 0; k < len / 2; k++) { var u = a[i + k]; var v = a[i + k + len / 2] * wn; a[i + k] = u + v; a[i + k + len / 2] = u - v; wn *= w; } }
            }
        }
        public static Complex[] Rfft(double[] x, int n)
        {
            var a = new Complex[n];
            for (int i = 0; i < Math.Min(n, x.Length); i++) a[i] = x[i];
            Run(a, false);
            return a.Take(n / 2 + 1).ToArray();
        }
        public static double[] Irfft(Complex[] X, int n)
        {
            var a = new Complex[n];
            for (int k = 0; k <= n / 2; k++) { a[k] = X[k]; if (k > 0 && k < n / 2) a[n - k] = Complex.Conjugate(X[k]); }
            Run(a, true);
            return a.Select(c => c.Real / n).ToArray();
        }
        public static int Pow2(int n) { int p = 1; while (p < n) p <<= 1; return p; }
        public static double[] Freqs(int n) => Enumerable.Range(0, n / 2 + 1).Select(k => k * (double)Filters.FS / n).ToArray();
    }

    public record HrtfModel(string Id, string Label, string Desc, double Side, double Back, double Room, double Rt60, double RearShadow, int Length);

    /// <summary>
    /// Filter design. HRTF synthesis = Brown &amp; Duda structural model: spherical-head shadow + interaural delay,
    /// pinna cues (rear high-frequency shadow, front presence, direction-dependent notch), shoulder echo, and an
    /// optional decorrelated room for out-of-head sound. Deterministic, so models ship built in (no download).
    /// </summary>
    public static class Filters
    {
        public const int FS = 48000;
        public static readonly string[] Channels = { "FL", "FR", "FC", "LFE", "BL", "BR", "SL", "SR" };

        public static readonly List<HrtfModel> Models = new()
        {
            new("arena", "Arena", "Competitive. Dry, razor positioning, strongest front/back separation.", 95, 140, 0.12, 0.12, 9, 2048),
            new("studio", "Studio", "Balanced. Small treated room, natural and out-of-head.", 100, 145, 0.30, 0.22, 7, 6144),
            new("cinema", "Cinema", "Wide, enveloping theatre sound for campaigns and movies.", 105, 150, 0.45, 0.38, 6, 8192),
            new("pure", "Anechoic", "Zero room. Maximum precision, more 'inside the head'.", 90, 140, 0, 0, 8, 1024),
        };

        // ------------------------------------------------------------- EQ
        public static Complex Biquad(Band b, double f)
        {
            double A = Math.Pow(10, b.G / 40), w0 = 2 * Math.PI * b.F / FS, cs = Math.Cos(w0), al = Math.Sin(w0) / (2 * b.Q);
            double b0, b1, b2, a0, a1, a2;
            switch (b.Type)
            {
                case "peak": b0 = 1 + al * A; b1 = -2 * cs; b2 = 1 - al * A; a0 = 1 + al / A; a1 = -2 * cs; a2 = 1 - al / A; break;
                case "lowshelf":
                    { double s = 2 * Math.Sqrt(A) * al;
                      b0 = A * ((A + 1) - (A - 1) * cs + s); b1 = 2 * A * ((A - 1) - (A + 1) * cs); b2 = A * ((A + 1) - (A - 1) * cs - s);
                      a0 = (A + 1) + (A - 1) * cs + s; a1 = -2 * ((A - 1) + (A + 1) * cs); a2 = (A + 1) + (A - 1) * cs - s; break; }
                case "highshelf":
                    { double s = 2 * Math.Sqrt(A) * al;
                      b0 = A * ((A + 1) + (A - 1) * cs + s); b1 = -2 * A * ((A - 1) + (A + 1) * cs); b2 = A * ((A + 1) + (A - 1) * cs - s);
                      a0 = (A + 1) - (A - 1) * cs + s; a1 = 2 * ((A - 1) - (A + 1) * cs); a2 = (A + 1) - (A - 1) * cs - s; break; }
                default: return Complex.One;
            }
            var z = Complex.FromPolarCoordinates(1, -2 * Math.PI * f / FS);
            return (b0 + b1 * z + b2 * z * z) / (a0 + a1 * z + a2 * z * z);
        }

        public static Complex[] Eq(List<Band> bands, double[] f, bool autoPreamp = true)
        {
            var H = f.Select(_ => Complex.One).ToArray();
            foreach (var b in bands.Where(b => Math.Abs(b.G) > 0.01))
                for (int i = 0; i < f.Length; i++) H[i] *= Biquad(b, f[i]);
            if (autoPreamp)
            {
                double peak = 0;
                for (int i = 0; i < f.Length; i++) if (f[i] > 20 && f[i] < 16000) peak = Math.Max(peak, H[i].Magnitude);
                double pre = 1 / Math.Max(1, peak);
                for (int i = 0; i < H.Length; i++) H[i] *= pre;
            }
            return H;
        }

        public static (double f, double db)[] EqCurve(List<Band> bands, int points = 120)
        {
            var f = Enumerable.Range(0, points).Select(i => 20 * Math.Pow(1000, i / (points - 1.0))).ToArray();
            var H = Eq(bands, f, false);
            return f.Select((x, i) => (x, 20 * Math.Log10(H[i].Magnitude + 1e-12))).ToArray();
        }

        // ------------------------------------------------------------- HRTF synthesis
        static Complex Ear(double az, int ear, double f, double rearShadow)
        {
            const double a = 0.0875, c = 343.0;
            double w = 2 * Math.PI * f, w0 = c / a;
            double theta = Math.Abs(((az - 90.0 * ear + 180) % 360 + 360) % 360 - 180);   // angle source <-> ear axis
            double th = theta * Math.PI / 180;
            double alpha = 1.05 + 0.95 * Math.Cos(theta / 150.0 * Math.PI);
            var shadow = new Complex(1, alpha * w / (2 * w0)) / new Complex(1, w / (2 * w0));
            double itd = th < Math.PI / 2 ? -a / c * Math.Cos(th) : a / c * (th - Math.PI / 2);
            double delay = 0.0015 + itd;
            double azr = az * Math.PI / 180, rear = Math.Max(0, -Math.Cos(azr)), front = Math.Max(0, Math.Cos(azr));
            double hf = 1 / (1 + Math.Exp(-(f - 4500) / 1200));
            double lf = Math.Log2(Math.Max(f, 1) / 3000) / 0.5, notchF = 8200 + 1800 * rear, ln = Math.Log2(Math.Max(f, 1) / notchF) / 0.12;
            double db = -rearShadow * rear * hf + 2.5 * front * Math.Exp(-0.5 * lf * lf) - 7.0 * Math.Exp(-0.5 * ln * ln);
            var torso = 1 + 0.22 * Complex.FromPolarCoordinates(1, -w * 0.00038) / new Complex(1, f / 2500);
            return shadow * Math.Pow(10, db / 20) * torso * Complex.FromPolarCoordinates(1, -w * delay);
        }

        static double[] Room(int n, int seed, double level, double rt60)
        {
            var ir = new double[n];
            if (level <= 0) return ir;
            var rng = new Random(seed);
            double Gauss() => Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
            for (int i = 0; i < 14; i++)
            {
                int d = (int)((0.0025 + rng.NextDouble() * 0.0255) * FS);
                if (d < n) ir[d] += (rng.Next(2) * 2 - 1) * 0.55 * Math.Exp(-d / (double)FS / 0.03) * (0.6 + 0.4 * rng.NextDouble());
            }
            int start = (int)(0.02 * FS);
            for (int i = 0; i < n; i++)
                ir[i] += Gauss() * Math.Exp(-i / (double)FS * 6.91 / Math.Max(rt60, 1e-3)) * 0.10 * Math.Min(1, i / (double)start);
            int m = Fft.Pow2(n * 2);
            var X = Fft.Rfft(ir, m); var f = Fft.Freqs(m);
            for (int k = 0; k < X.Length; k++) X[k] /= new Complex(1, f[k] / 6500);
            return Fft.Irfft(X, m).Take(n).Select(v => v * level).ToArray();
        }

        /// <summary>Returns irs[channel][ear][sample].</summary>
        public static float[][][] Synth(HrtfModel m)
        {
            int n = m.Length, big = Fft.Pow2(Math.Max(n, 4096));
            var f = Fft.Freqs(big);
            var az = new Dictionary<string, double> { ["FL"] = -30, ["FR"] = 30, ["FC"] = 0, ["BL"] = -m.Back, ["BR"] = m.Back, ["SL"] = -m.Side, ["SR"] = m.Side };
            var irs = new float[8][][];
            var raw = new double[8][][];
            for (int ci = 0; ci < 8; ci++)
            {
                raw[ci] = new double[2][];
                for (int e = 0; e < 2; e++)
                {
                    int ear = e == 0 ? -1 : 1;
                    double[] ir;
                    if (Channels[ci] == "LFE")
                        ir = Fft.Irfft(f.Select(x => 1 / Complex.Pow(new Complex(1, x / 120), 2) * Complex.FromPolarCoordinates(1, -2 * Math.PI * x * 0.0015)).ToArray(), big).Take(n).Select(v => v * 0.8).ToArray();
                    else
                    {
                        ir = Fft.Irfft(f.Select(x => Ear(az[Channels[ci]], ear, x, m.RearShadow)).ToArray(), big).Take(n).ToArray();
                        var room = Room(n, ci * 7 + 1 + e * 1000, m.Room, m.Rt60);
                        for (int i = 0; i < n; i++) ir[i] += room[i];
                    }
                    int fade = Math.Min(256, n / 8);
                    for (int i = 0; i < fade; i++) ir[n - fade + i] *= 1 - i / (double)fade;
                    raw[ci][e] = ir;
                }
            }
            // calibrate: centred stereo (FL+FR) at 1 kHz on the left ear = unity
            var sum = raw[0][0].Zip(raw[1][0], (x, y) => x + y).ToArray();
            var S = Fft.Rfft(sum, big); int k1 = (int)(1000.0 * big / FS);
            double g = S.Skip(k1 - 20).Take(40).Select(z => z.Magnitude).OrderBy(v => v).ElementAt(20);
            for (int ci = 0; ci < 8; ci++) irs[ci] = raw[ci].Select(ir => ir.Select(v => (float)(v / Math.Max(g, 1e-6))).ToArray()).ToArray();
            return irs;
        }

        // ------------------------------------------------------------- HeSuVi import (14-channel hesuvi.wav layout)
        static readonly (string spk, int ear)[] HeSuVi = { ("FL", 0), ("FL", 1), ("SL", 0), ("SL", 1), ("BL", 0), ("BL", 1), ("FC", 0),
            ("FR", 1), ("FR", 0), ("SR", 1), ("SR", 0), ("BR", 1), ("BR", 0), ("FC", 1) };

        public static float[][][] LoadHeSuVi(string path, int maxLen = 8192)
        {
            var (rate, data) = ReadWav(path);
            if (data.Length != 14 && data.Length != 7) throw new InvalidDataException($"expected a 14-channel HeSuVi HRIR, got {data.Length} channels");
            if (rate != FS)
                data = data.Select(ch => { int m = (int)((long)ch.Length * FS / rate); var o = new float[m];
                    for (int i = 0; i < m; i++) { double t = i * (double)rate / FS; int j = (int)t; double fr = t - j; o[i] = (float)(ch[Math.Min(j, ch.Length - 1)] * (1 - fr) + ch[Math.Min(j + 1, ch.Length - 1)] * fr); } return o; }).ToArray();
            int n = Math.Min(data[0].Length, maxLen);
            var irs = Enumerable.Range(0, 8).Select(_ => new[] { new float[n], new float[n] }).ToArray();
            for (int i = 0; i < data.Length; i++) Array.Copy(data[i], irs[Array.IndexOf(Channels, HeSuVi[i].spk)][HeSuVi[i].ear], n);
            irs[3][0][64] = irs[3][1][64] = 0.5f;
            return irs;
        }

        static (int rate, float[][] ch) ReadWav(string path)
        {
            using var r = new BinaryReader(File.OpenRead(path));
            if (new string(r.ReadChars(4)) != "RIFF") throw new InvalidDataException("not a WAV file");
            r.ReadInt32(); r.ReadChars(4);
            int tag = 1, chs = 0, rate = 0, bits = 0; byte[] raw = null;
            while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
            {
                var id = new string(r.ReadChars(4)); int size = r.ReadInt32(); long next = r.BaseStream.Position + size + (size & 1);
                if (id == "fmt ")
                {
                    tag = r.ReadUInt16(); chs = r.ReadUInt16(); rate = r.ReadInt32(); r.ReadInt32(); r.ReadUInt16(); bits = r.ReadUInt16();
                    if (tag == 0xFFFE) { r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt32(); tag = r.ReadUInt16(); }
                }
                else if (id == "data") raw = r.ReadBytes(size);
                r.BaseStream.Position = Math.Min(next, r.BaseStream.Length);
            }
            int bps = bits / 8, frames = raw.Length / (bps * chs);
            var o = Enumerable.Range(0, chs).Select(_ => new float[frames]).ToArray();
            for (int i = 0; i < frames; i++)
                for (int c = 0; c < chs; c++)
                {
                    int p = (i * chs + c) * bps;
                    o[c][i] = tag == 3 ? (bits == 32 ? BitConverter.ToSingle(raw, p) : (float)BitConverter.ToDouble(raw, p))
                        : bits == 16 ? BitConverter.ToInt16(raw, p) / 32768f
                        : bits == 24 ? ((raw[p] | raw[p + 1] << 8 | (sbyte)raw[p + 2] << 16) / 8388608f)
                        : BitConverter.ToInt32(raw, p) / 2147483648f;
                }
            return (rate, o);
        }
    }
}
