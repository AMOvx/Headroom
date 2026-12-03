using System;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Headroom.Core
{
    /// <summary>Raises Changed whenever Windows adds/removes/enables a device or changes a default. Replaces polling.</summary>
    public sealed class Watcher : IMMNotificationClient, IDisposable
    {
        readonly MMDeviceEnumerator en = new();
        public event Action Changed;
        public Watcher() { en.RegisterEndpointNotificationCallback(this); }
        public void OnDeviceStateChanged(string id, DeviceState s) => Changed?.Invoke();
        public void OnDeviceAdded(string id) => Changed?.Invoke();
        public void OnDeviceRemoved(string id) => Changed?.Invoke();
        public void OnDefaultDeviceChanged(DataFlow f, Role r, string id) => Changed?.Invoke();
        public void OnPropertyValueChanged(string id, PropertyKey k) { }
        public void Dispose() { try { en.UnregisterEndpointNotificationCallback(this); } catch { } en.Dispose(); }
    }
}
