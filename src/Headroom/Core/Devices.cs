using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;

namespace Headroom.Core
{
    public enum Transport { BluetoothStereo, BluetoothHandsFree, BluetoothLE, Usb, Builtin, Virtual }

    public class Endpoint
    {
        public string Id, Name, Model, Pnp, Enumerator;
        public bool Capture;
        public Transport Transport;
        public DeviceState State;
        public bool IsCable => Regex.IsMatch(Name ?? "", "cable", RegexOptions.IgnoreCase);
        public override string ToString() => Name;
    }

    public class Headphone
    {
        public string Model, Brand, Tier, Specs, ProfileId, DefaultPreset, StereoId, MicId, Kind;
        public List<string> Tips = new();
        public bool LeAudio, Usb;
        public bool Tuned => Tier == "tuned";
    }

    public class Band { public string Type; public double F, G, Q = 0.707; }

    public class Preset { public string Id, Label, Desc; public List<Band> Bands = new(); }

    public class Scan
    {
        public List<Headphone> Headphones = new();
        public List<Endpoint> Endpoints = new();      // active only
        public List<Endpoint> AllCable = new();       // cable endpoints in any state (doctor)
        public string DefOut, DefIn, DefCommIn, DefCommOut;
        public Endpoint CableIn, CableOut, BestMic;
        public List<string> Conflicts = new();
        public Endpoint Get(string id) => Endpoints.FirstOrDefault(e => e.Id == id);
        public string NameOf(string id) => Get(id)?.Name ?? "none";
    }

    public static class Devices
    {
        static readonly PropertyKey PkEnumerator = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 24);
        static readonly PropertyKey PkInstance = new(new Guid("B3F8FA53-0004-438E-9003-51A46E139BFC"), 2);
        static readonly PropertyKey PkIface = new(new Guid("026E516E-B814-414B-83CD-856D6FEF4822"), 2);
        static readonly Regex Conflict = new("thx spatial|sonar|nahimic|dolby atmos|dts sound|razer surround|voicemeeter", RegexOptions.IgnoreCase);

        public static JsonNode Db { get; } = LoadDb();
        public static Dictionary<string, Preset> Presets { get; } = LoadPresets();

        static JsonNode LoadDb()
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("profiles.json");
            return JsonNode.Parse(new StreamReader(s).ReadToEnd());
        }

        static Dictionary<string, Preset> LoadPresets() => Db["presets"].AsObject().ToDictionary(kv => kv.Key, kv => new Preset
        {
            Id = kv.Key, Label = (string)kv.Value["label"], Desc = (string)kv.Value["desc"], Bands = ParseBands(kv.Value["bands"])
        });

        public static List<Band> ParseBands(JsonNode n) => n == null ? new() : n.AsArray().Select(b => new Band
        {
            Type = (string)b["type"], F = (double)b["f"], G = (double)b["g"], Q = b["q"] != null ? (double)b["q"] : 0.707
        }).ToList();

        public static JsonNode MatchProfile(string model)
        {
            foreach (var hp in Db["headphones"].AsArray())
                if (hp["match"].AsArray().Any(rx => Regex.IsMatch(model, (string)rx, RegexOptions.IgnoreCase))) return hp;
            return Db["generic"];
        }

        /// <summary>Opening a Bluetooth endpoint's property store costs ~250 ms, so static facts are read once per device id.</summary>
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Endpoint> Meta = new();

        static Dictionary<PropertyKey, string> Props(MMDevice d, params PropertyKey[] keys)
        {
            var o = new Dictionary<PropertyKey, string>();
            try
            {
                var st = d.Properties;
                for (int i = 0; i < st.Count && o.Count < keys.Length; i++)
                {
                    var k = st.Get(i);
                    foreach (var want in keys)
                        if (k.formatId == want.formatId && k.propertyId == want.propertyId)
                            try { o[want] = st.GetValue(i).Value?.ToString() ?? ""; } catch { }
                }
            }
            catch { }
            return o;
        }

        static string CleanModel(string iface, string name)
        {
            var raw = string.IsNullOrEmpty(iface) ? name : iface;
            var m = Regex.Match(raw, @"\((.*)\)\s*$");
            if (m.Success && raw == name) raw = m.Groups[1].Value;
            raw = Regex.Replace(raw, @"^\d+-\s*", "");
            return Regex.Replace(raw, @"\s*(hands-free|stereo)\s*(ag audio)?$", "", RegexOptions.IgnoreCase).Trim();
        }

        static Endpoint ToEndpoint(MMDevice d)
        {
            var id = d.ID; var state = d.State;
            if (Meta.TryGetValue(id, out var m)) return new Endpoint { Id = id, Name = m.Name, Model = m.Model, Pnp = m.Pnp, Enumerator = m.Enumerator, Capture = m.Capture, Transport = m.Transport, State = state };
            var pk = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);  // PKEY_Device_FriendlyName
            var p = Props(d, PkEnumerator, PkInstance, PkIface, pk);
            string Get(PropertyKey k) => p.TryGetValue(k, out var v) ? v : "";
            var en = Get(PkEnumerator).ToUpperInvariant();
            var inst = Get(PkInstance);
            var e = new Endpoint
            {
                Id = id, Name = Get(pk) is { Length: > 0 } n ? n : id, Capture = d.DataFlow == DataFlow.Capture, Enumerator = en, State = state,
                Pnp = inst.StartsWith("{1}.") ? inst[4..] : inst
            };
            e.Model = CleanModel(Get(PkIface), e.Name);
            e.Transport = en switch
            {
                "BTHENUM" => Transport.BluetoothStereo,
                "BTHHFENUM" => Transport.BluetoothHandsFree,
                "BTHLEDEVICE" or "BTHLEENUM" => Transport.BluetoothLE,
                "USB" => Transport.Usb,
                "ROOT" or "SWD" => Transport.Virtual,
                _ => e.IsCable ? Transport.Virtual : Transport.Builtin
            };
            Meta[id] = e;
            return e;
        }

        static string SafeName(MMDevice d) { try { return d.FriendlyName; } catch { return d.ID; } }

        public static Scan Run()
        {
            var s = new Scan();
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active | DeviceState.Disabled | DeviceState.Unplugged))
            {
                var e = ToEndpoint(d);
                if (e.State == DeviceState.Active) s.Endpoints.Add(e);
                if (e.IsCable) s.AllCable.Add(e);
            }

            var heads = new Dictionary<string, Headphone>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in s.Endpoints)
            {
                if (e.Transport is not (Transport.BluetoothStereo or Transport.BluetoothHandsFree or Transport.BluetoothLE or Transport.Usb)) continue;
                if (!heads.TryGetValue(e.Model, out var h)) heads[e.Model] = h = new Headphone { Model = e.Model };
                switch (e.Transport)
                {
                    case Transport.BluetoothStereo when !e.Capture: h.StereoId = e.Id; break;
                    case Transport.BluetoothHandsFree when e.Capture: h.MicId = e.Id; break;
                    case Transport.BluetoothLE: h.LeAudio = true; if (e.Capture) h.MicId = e.Id; else h.StereoId = e.Id; break;
                    case Transport.Usb: h.Usb = true; if (e.Capture) h.MicId = e.Id; else h.StereoId = e.Id; break;
                }
            }
            foreach (var h in heads.Values)
            {
                if (h.StereoId == null && h.MicId == null) continue;
                var p = MatchProfile(h.Model);
                h.ProfileId = (string)p["id"];
                h.Brand = string.IsNullOrEmpty((string)p["brand"]) ? h.Model.Split(' ')[0] : (string)p["brand"];
                h.Tier = (string)p["tier"];
                h.Specs = (string)p["specs"] ?? "";
                h.Tips = p["tips"]?.AsArray().Select(t => (string)t).ToList() ?? new();
                h.DefaultPreset = (string)p["default_preset"];
                h.Kind = h.Usb ? "USB" : h.LeAudio ? "Bluetooth LE Audio" : "Classic Bluetooth";
                s.Headphones.Add(h);
            }
            s.Headphones = s.Headphones.OrderBy(h => !h.Tuned).ThenBy(h => h.StereoId == null).ToList();

            string Def(DataFlow f, Role r) { try { return en.GetDefaultAudioEndpoint(f, r).ID; } catch { return null; } }
            s.DefOut = Def(DataFlow.Render, Role.Multimedia);
            s.DefCommOut = Def(DataFlow.Render, Role.Communications);
            s.DefIn = Def(DataFlow.Capture, Role.Multimedia);
            s.DefCommIn = Def(DataFlow.Capture, Role.Communications);

            // VB-CABLE 4.5+ has "CABLE In 16ch" (multichannel) next to the stereo "CABLE Input": prefer 16ch.
            s.CableIn = s.Endpoints.Where(e => !e.Capture && e.IsCable).OrderBy(e => !e.Name.Contains("16ch", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            s.CableOut = s.Endpoints.FirstOrDefault(e => e.Capture && e.IsCable);
            s.Conflicts = s.Endpoints.Where(e => !e.Capture && Conflict.IsMatch(e.Name)).Select(e => e.Name).ToList();
            s.BestMic = s.Endpoints.Where(e => e.Capture && !e.IsCable && e.Transport is Transport.Usb or Transport.Builtin or Transport.BluetoothLE)
                                   .OrderBy(e => e.Transport switch { Transport.Usb => 0, Transport.BluetoothLE => 1, _ => 2 }).FirstOrDefault();
            return s;
        }
    }
}
