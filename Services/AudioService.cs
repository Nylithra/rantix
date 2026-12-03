using System;
using System.Runtime.InteropServices;

namespace Rantix
{
    internal enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
    internal enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY { public Guid fmtid; public int pid; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PROPERTYKEY key);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(IntPtr data);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback cb);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback cb);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Windows Core Audio: hoparlör sesi, sessize alma ve sistem genelinde mikrofon susturma.</summary>
    public class AudioService : IAudioEndpointVolumeCallback, IMMNotificationClient
    {
        static Guid selfCtx = Guid.NewGuid();
        IMMDeviceEnumerator en;
        IAudioEndpointVolume spk;

        /// <summary>(seviye 0..1, sessiz mi, değişikliği rantix mi yaptı)</summary>
        public event Action<float, bool, bool> VolumeChanged;
        public event Action DefaultDeviceChanged;

        public void Init()
        {
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                en.RegisterEndpointNotificationCallback(this);
                BindSpeaker();
            }
            catch { }
        }

        IAudioEndpointVolume GetVol(EDataFlow flow, ERole role)
        {
            try
            {
                if (en == null || en.GetDefaultAudioEndpoint(flow, role, out var dev) != 0 || dev == null) return null;
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out object o) != 0) return null;
                return o as IAudioEndpointVolume;
            }
            catch { return null; }
        }

        public void BindSpeaker()
        {
            try { spk?.UnregisterControlChangeNotify(this); } catch { }
            spk = GetVol(EDataFlow.eRender, ERole.eMultimedia);
            try { spk?.RegisterControlChangeNotify(this); } catch { }
        }

        public float Volume
        {
            get { float v = 0; try { spk?.GetMasterVolumeLevelScalar(out v); } catch { } return v; }
        }

        public bool SpeakerMuted
        {
            get { bool m = false; try { spk?.GetMute(out m); } catch { } return m; }
        }

        public void SetVolume(float v)
        {
            if (spk == null) return;
            var g = selfCtx;
            try
            {
                spk.SetMasterVolumeLevelScalar(Math.Clamp(v, 0f, 1f), ref g);
                if (v > 0 && SpeakerMuted) spk.SetMute(false, ref g);
            }
            catch { }
        }

        public void SetSpeakerMute(bool mute)
        {
            var g = selfCtx;
            try { spk?.SetMute(mute, ref g); } catch { }
        }

        public bool? MicMuted
        {
            get
            {
                var m = GetVol(EDataFlow.eCapture, ERole.eConsole);
                if (m == null) return null;
                try { m.GetMute(out bool x); return x; } catch { return null; }
            }
        }

        /// <summary>Varsayılan mikrofonu Windows düzeyinde sessize alır; tüm uygulamaları etkiler.</summary>
        public bool? ToggleMicMute()
        {
            var a = GetVol(EDataFlow.eCapture, ERole.eConsole);
            if (a == null) return null;
            try
            {
                a.GetMute(out bool cur);
                bool next = !cur;
                var g = selfCtx;
                a.SetMute(next, ref g);
                GetVol(EDataFlow.eCapture, ERole.eCommunications)?.SetMute(next, ref g);
                return next;
            }
            catch { return null; }
        }

        int IAudioEndpointVolumeCallback.OnNotify(IntPtr p)
        {
            try
            {
                // AUDIO_VOLUME_NOTIFICATION_DATA: GUID ctx(16) BOOL muted(4) float master(4) ...
                var ctx = Marshal.PtrToStructure<Guid>(p);
                bool muted = Marshal.ReadInt32(p, 16) != 0;
                float lvl = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(p, 20));
                VolumeChanged?.Invoke(lvl, muted, ctx == selfCtx);
            }
            catch { }
            return 0;
        }

        int IMMNotificationClient.OnDefaultDeviceChanged(EDataFlow flow, ERole role, string id)
        {
            if (flow == EDataFlow.eRender && role == ERole.eMultimedia) DefaultDeviceChanged?.Invoke();
            return 0;
        }
        int IMMNotificationClient.OnDeviceStateChanged(string id, int state) => 0;
        int IMMNotificationClient.OnDeviceAdded(string id) => 0;
        int IMMNotificationClient.OnDeviceRemoved(string id) => 0;
        int IMMNotificationClient.OnPropertyValueChanged(string id, PROPERTYKEY key) => 0;
    }
}
