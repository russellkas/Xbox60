using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

// Read-only endpoint checks off the render thread. No system volume changes.
sealed class AudioStatus:IDisposable {
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator{}
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface EnumDev{ void EnumAudioEndpoints();void Default(int flow,int role,out Device d); void Get([MarshalAs(UnmanagedType.LPWStr)] string id,out Device d); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Device{ void Activate(ref Guid iid,int ctx,IntPtr p,[MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Volume{void Register();void Unregister();void Channels();void SetDb();void SetScalar();void GetDb();
        void GetMasterVolumeLevelScalar(out float vol);
        void SetChannelDb();void SetChannelScalar();void GetChannelDb();void GetChannelScalar();void SetMuteSlot();
        void GetMute(out int muted);}

    volatile bool done;
    public volatile string warning="";
    public AudioStatus(string deviceId){
        string id=Array.Find(deviceId.Split('#'),part=>part.StartsWith("{0.0.1.",StringComparison.OrdinalIgnoreCase));
        if(id!=null)Task.Run(()=>Watch(id));
    }
    static bool Silent(Device device){
        object obj=null;
        try{
            Guid iid=typeof(Volume).GUID;
            device.Activate(ref iid,23,IntPtr.Zero,out obj);
            var volume=(Volume)obj;
            int muted;float level;
            volume.GetMute(out muted);volume.GetMasterVolumeLevelScalar(out level);
            return muted!=0||level<=0;
        }finally{if(obj!=null)Marshal.ReleaseComObject(obj);}
    }
    static string Read(string id){
        EnumDev devices=null;Device card=null,output=null;
        try{
            devices=(EnumDev)new Enumerator();
            devices.Get(id,out card);devices.Default(0,1,out output);
            bool mutedIn=Silent(card),mutedOut=Silent(output);
            if(mutedIn&&mutedOut)return "Windows has muted both USB3.0 Audio and the playback device. Check both levels.";
            if(mutedIn)return "The capture card is muted. Check the USB3.0 Audio input level in Windows.";
            if(mutedOut)return "The playback device is muted. Check the output volume in Windows.";
            return "";
        }finally{
            if(output!=null)Marshal.ReleaseComObject(output);
            if(card!=null)Marshal.ReleaseComObject(card);
            if(devices!=null)Marshal.ReleaseComObject(devices);
        }
    }
    async Task Watch(string id){
        while(!done){
            try{warning=Read(id);}catch{warning="";}
            await Task.Delay(1500).ConfigureAwait(false);
        }
    }
    public void Dispose(){done=true;}
}
