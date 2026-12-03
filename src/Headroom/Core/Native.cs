using System;
using System.Runtime.InteropServices;

namespace Headroom.Core
{
    /// <summary>Undocumented-but-stable PolicyConfig COM interface. It's what the Windows Sound panel itself uses
    /// to change default devices and device formats. No admin rights needed.</summary>
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr fmt);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int def, out IntPtr fmt);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFmt, IntPtr mixFmt);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int def, out long a, out long b);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, ref long p);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    internal class PolicyConfigClient { }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct WaveFormatExtensible
    {
        public ushort FormatTag, Channels; public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, CbSize, ValidBits; public uint ChannelMask; public Guid SubFormat;
    }

    public static class Policy
    {
        static readonly Guid PCM = new("00000001-0000-0010-8000-00aa00389b71");
        static readonly Guid FLOAT = new("00000003-0000-0010-8000-00aa00389b71");
        public const uint Mask71 = 0x63F, MaskStereo = 0x3;

        static IPolicyConfig Cfg() => (IPolicyConfig)new PolicyConfigClient();

        /// <summary>Roles: 0 console, 1 multimedia, 2 communications.</summary>
        public static void SetDefault(string id, params int[] roles)
        {
            if (roles.Length == 0) roles = new[] { 0, 1, 2 };
            var c = Cfg();
            foreach (var r in roles) Marshal.ThrowExceptionForHR(c.SetDefaultEndpoint(id, r));
        }

        public static void SetVisible(string id, bool visible) => Marshal.ThrowExceptionForHR(Cfg().SetEndpointVisibility(id, visible ? 1 : 0));

        public static void ResetFormat(string id) => Cfg().ResetDeviceFormat(id);

        public static (int channels, int rate) MixFormat(string id)
        {
            if (Cfg().GetMixFormat(id, out var p) != 0 || p == IntPtr.Zero) return (0, 0);
            var wf = Marshal.PtrToStructure<WaveFormatExtensible>(p);
            Marshal.FreeCoTaskMem(p);
            return (wf.Channels, (int)wf.SamplesPerSec);
        }

        static WaveFormatExtensible Wfx(int ch, int rate, int bits, int valid, Guid sub) => new()
        {
            FormatTag = 0xFFFE, Channels = (ushort)ch, SamplesPerSec = (uint)rate, BitsPerSample = (ushort)bits,
            BlockAlign = (ushort)(ch * bits / 8), AvgBytesPerSec = (uint)(rate * ch * bits / 8), CbSize = 22,
            ValidBits = (ushort)valid, ChannelMask = ch == 8 ? Mask71 : MaskStereo, SubFormat = sub
        };

        /// <summary>Force a shared-mode format (e.g. make the virtual cable 7.1 so games output 8 channels).
        /// The device format must be one the driver accepts (usually integer PCM); the mix format is float.</summary>
        public static string SetFormat(string id, int channels, int rate = 48000)
        {
            var mix = Wfx(channels, rate, 32, 32, FLOAT);
            int last = 0;
            foreach (var (bits, valid, sub) in new[] { (24, 24, PCM), (32, 24, PCM), (16, 16, PCM), (32, 32, PCM), (32, 32, FLOAT) })
            {
                var dev = Wfx(channels, rate, bits, valid, sub);
                IntPtr pd = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatExtensible>()), pm = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatExtensible>());
                try
                {
                    Marshal.StructureToPtr(dev, pd, false); Marshal.StructureToPtr(mix, pm, false);
                    last = Cfg().SetDeviceFormat(id, pd, pm);
                    if (last == 0) return $"{channels}ch {bits}-bit {rate / 1000} kHz";
                }
                finally { Marshal.FreeHGlobal(pd); Marshal.FreeHGlobal(pm); }
            }
            Marshal.ThrowExceptionForHR(last);
            return null;
        }
    }
}
