using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Render;
using Windows.Media.MediaProperties;
using P=System.IntPtr;

// This build is paired to the tested UVC card. Never fall back to a default
// video or recording device, even when the card is disconnected.
sealed class UsbFeed : IDisposable {
    const string vidpid="vid_345f&pid_2130";
    static bool IsCard(MediaFrameSourceInfo info){
        return info.DeviceInformation!=null && info.DeviceInformation.Id.IndexOf(vidpid,StringComparison.OrdinalIgnoreCase)>=0 &&
               info.SourceKind==MediaFrameSourceKind.Color;
    }
    public static async Task<MediaFrameSourceGroup> Find(){
        var sources=(await MediaFrameSourceGroup.FindAllAsync()).Where(g=>g.SourceInfos.Any(IsCard)).ToArray();
        if(sources.Length>1)throw new Exception("Multiple matching capture cards detected. Leave only one connected.");
        return sources.FirstOrDefault();
    }
    MediaCapture capture;
    MediaFrameReader reader;
    MediaFrameReference pending,following;
    double pendingTime,followingTime;
    public FrameTime time;
    readonly object gate=new object();
    bool closed,started;
    volatile string problem;
    Gpu.Tex packed;
    public string format="";
    public int received,dropped;
    public async Task Start(){
        var group=await Find();
        if(group==null)throw new Exception("USB3 .0 Video not found. Check the capture card connection.");
        capture=new MediaCapture();
        capture.Failed+=(c,e)=>problem="Capture card unavailable. "+e.Message;
        await capture.InitializeAsync(new MediaCaptureInitializationSettings{
            SourceGroup=group,StreamingCaptureMode=StreamingCaptureMode.Video,
            SharingMode=MediaCaptureSharingMode.SharedReadOnly,MemoryPreference=MediaCaptureMemoryPreference.Cpu
        });
        var source=capture.FrameSources.Values.Where(s=>IsCard(s.Info)).OrderByDescending(s=>s.Info.MediaStreamType==MediaStreamType.VideoRecord).FirstOrDefault();
        if(source==null)throw new Exception("The card did not provide a video stream.");
        var f=source.CurrentFormat;
        if(f!=null&&f.VideoFormat!=null)format=f.VideoFormat.Height+"p"+Math.Round(f.FrameRate.Numerator/(double)Math.Max(1u,f.FrameRate.Denominator));
        try{reader=await capture.CreateFrameReaderAsync(source,MediaEncodingSubtypes.Yuy2);}
        catch{reader=await capture.CreateFrameReaderAsync(source,MediaEncodingSubtypes.Bgra8);}
        reader.AcquisitionMode=MediaFrameReaderAcquisitionMode.Realtime;
        reader.FrameArrived+=Arrived;
        var state=await reader.StartAsync();
        if(state!=MediaFrameReaderStartStatus.Success)throw new Exception("USB video input is busy or unavailable ("+state+"). Stop capture in PotPlayer.");
        started=true;
    }
    void Arrived(MediaFrameReader r,MediaFrameArrivedEventArgs args){
        try{
            lock(gate){
                if(closed)return;
                var frame=r.TryAcquireLatestFrame();
                if(frame==null)return;
                double arrival=FrameTime.Now;
                // Frame Server sometimes delivers a pair in one USB burst. Keep
                // both in order, never allow the renderer to trail by a long queue.
                if(following!=null){
                    pending.Dispose();pending=following;pendingTime=followingTime;following=null;dropped++;
                }
                if(pending==null){pending=frame;pendingTime=arrival;}else{following=frame;followingTime=arrival;}
                received++;
                Monitor.Pulse(gate);
            }
        }catch(Exception e){problem="USB capture failed. "+e.Message;}
    }
    delegate int GetBuffer(P self,out P data,out uint capacity);
    // Sample the frame while it is already mapped. This avoids a synchronous
    // readback of a GPU texture on every USB tick, even in direct Auto mode.
    public readonly byte[] luma=new byte[160*90];
    static unsafe void Sample(P data,int stride,int w,int h,bool yuv,byte[] dest){
        int step=yuv?2:4;
        int dx=(w/640)*step,dy=(h/360)*stride;
        int k=0;
        for(int y=0;y<90;y++){
            byte* row=(byte*)data+((8*y+1)*h/720)*stride;
            for(int x=0;x<160;x++){
                byte* p=row+((8*x+1)*w/1280)*step;
                int sum=0;
                if(yuv){
                    for(int j=0;j<4;j++,p+=dy)sum+=p[0]+p[dx]+p[2*dx]+p[3*dx];
                    dest[k++]=(byte)((sum+8)>>4);
                }else{
                    for(int j=0;j<4;j++,p+=dy)
                        for(int i=0;i<4;i++){byte* t=p+i*dx;sum+=t[0]+5*t[1]+2*t[2];}
                    dest[k++]=(byte)((sum+64)>>7);
                }
            }
        }
    }
    public bool Next(Gpu gpu,ref Gpu.Tex raw,bool analyze=true){
        if(problem!=null)throw new Exception(problem);
        MediaFrameReference frame;double arrival;
        lock(gate){
            if(pending==null&&!closed)Monitor.Wait(gate,2);
            frame=pending;arrival=pendingTime;pending=following;pendingTime=followingTime;following=null;
        }
        if(frame==null)return false;
        using(frame)
        using(var bitmap=frame.VideoMediaFrame.SoftwareBitmap){
            time=new FrameTime(frame.SystemRelativeTime,arrival);
            if(bitmap==null)throw new Exception("No image from the card. Close PotPlayer and reconnect the card.");
            int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
            bool yuv=bitmap.BitmapPixelFormat==BitmapPixelFormat.Yuy2;
            if(!yuv&&bitmap.BitmapPixelFormat!=BitmapPixelFormat.Bgra8)throw new Exception("Unexpected USB pixel format "+bitmap.BitmapPixelFormat);
            if(raw==null||raw.w!=w||raw.h!=h){
                if(raw!=null)raw.Dispose();raw=gpu.Texture(w,h);
            }
            if(yuv&&(packed==null||packed.w!=w/2||packed.h!=h)){
                if(packed!=null)packed.Dispose();packed=gpu.Texture(w/2,h,28);
            }
            using(var buf=bitmap.LockBuffer(BitmapBufferAccessMode.Read))
            using(var mem=buf.CreateReference()){
                var plane=buf.GetPlaneDescription(0);
                P unk=Marshal.GetIUnknownForObject(mem),access=P.Zero;
                try{
                    access=Gpu.Query(unk,"5b0d3235-4dba-4d44-865e-8f1d0e4fd04d");
                    P data;uint size;
                    Gpu.Check(Gpu.Fn<GetBuffer>(access,3)(access,out data,out size));
                    int bytes=w*(yuv?2:4);
                    if(w<=0||h<=0||plane.Stride<bytes||plane.StartIndex<0||plane.StartIndex+(long)(h-1)*plane.Stride+bytes>size)
                        throw new Exception("Invalid USB video frame size.");
                    if(analyze)Sample(data+plane.StartIndex,plane.Stride,w,h,yuv,luma);
                    gpu.Upload(yuv?packed:raw,data+plane.StartIndex,plane.Stride);
                }finally{Gpu.Drop(ref access);Gpu.Drop(ref unk);}
            }
            if(yuv)gpu.Draw(raw,gpu.yuv,packed);
            return true;
        }
    }
    public void Dispose(){
        lock(gate){
            closed=true;
            if(pending!=null)pending.Dispose();if(following!=null)following.Dispose();
            pending=following=null;
        }
        if(reader!=null){
            reader.FrameArrived-=Arrived;
            if(started)try{reader.StopAsync().AsTask().Wait(1200);}catch{}
            reader.Dispose();
        }
        if(capture!=null)capture.Dispose();
        if(packed!=null)packed.Dispose();
    }
}

sealed class CardSound:IDisposable {
    AudioGraph graph;
    AudioDeviceInputNode input;
    AudioDeviceOutputNode output;
    bool running;
    AudioStatus status;
    public volatile bool failed;
    public string Warning {get{return status==null?"":status.warning;}}
    public bool Ready { get {return input!=null&&output!=null;} }
    public static async Task<DeviceInformation> Endpoint(){
        var devices=await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture);
        var matches=devices.Where(d=>d.IsEnabled&&d.Name.Replace(" ","").IndexOf("USB3.0Audio",StringComparison.OrdinalIgnoreCase)>=0).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    public async Task Open(){
        var card=await Endpoint();
        if(card==null)throw new Exception("Expected exactly one enabled USB3.0 Audio input.");
        var cfg=new AudioGraphSettings(AudioRenderCategory.GameMedia){QuantumSizeSelectionMode=QuantumSizeSelectionMode.LowestLatency};
        var init=await AudioGraph.CreateAsync(cfg);
        if(init.Status!=AudioGraphCreationStatus.Success)throw new Exception("Audio graph "+init.Status);
        graph=init.Graph;
        graph.UnrecoverableErrorOccurred+=(g,e)=>failed=true;
        var dest=await graph.CreateDeviceOutputNodeAsync();
        if(dest.Status!=AudioDeviceNodeCreationStatus.Success)throw new Exception("Audio output "+dest.Status);
        output=dest.DeviceOutputNode;
        var source=await graph.CreateDeviceInputNodeAsync(MediaCategory.Media,graph.EncodingProperties,card);
        if(source.Status!=AudioDeviceNodeCreationStatus.Success)throw new Exception("Capture card audio "+source.Status);
        input=source.DeviceInputNode;
        input.AddOutgoingConnection(output);
        status=new AudioStatus(card.Id);
    }
    public void Set(bool on){
        if(!Ready||on==running)return;
        if(on)graph.Start();else graph.Stop();running=on;
    }
    public void Dispose(){
        if(status!=null)status.Dispose();
        if(graph!=null&&running)try{graph.Stop();}catch{}
        if(input!=null)try{input.Dispose();}catch{}
        if(output!=null)try{output.Dispose();}catch{}
        if(graph!=null)graph.Dispose();
        input=null;output=null;graph=null;running=false;
    }
}
