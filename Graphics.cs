using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Collections.Generic;
using P=System.IntPtr;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics;

unsafe class Gpu : IDisposable {
    public static T Fn<T>(P self,int slot) where T:class {
        return Marshal.GetDelegateForFunctionPointer(((P**)self)[0][slot],typeof(T)) as T;
    }
    public static void Check(int hr) { if(hr<0) Marshal.ThrowExceptionForHR(hr); }
    public static P Query(P obj,string id) { Guid g=new Guid(id); P p; Check(Marshal.QueryInterface(obj,ref g,out p)); return p; }
    public static void Drop(ref P p) { if(p!=P.Zero) { Marshal.Release(p); p=P.Zero; } }
    [StructLayout(LayoutKind.Sequential)] struct Chain {
        public int w,h,n,d,format,scan,scale,samples,quality,usage,count;
        public P hwnd; public int windowed,effect,flags;
    }
    [DllImport("d3d11")] static extern int D3D11CreateDeviceAndSwapChain(P ad,int type,P sw,int flags,P levels,int count,int sdk,ref Chain desc,out P chain,out P device,out int level,out P ctx);
    delegate int BufferFn(P s,int i,ref Guid id,out P p);
    delegate int Make(P s,void* desc,P data,out P p);
    delegate int View(P s,P tex,P desc,out P p);
    delegate int Shader(P s,byte[] buf,P len,P cls,out P p);
    delegate int Sample(P s,void* desc,out P p);
    delegate int Limit(P s,int n);
    delegate void Set(P s,int start,int n,P* v);
    delegate void Attach(P s,P shader,P cls,int n);
    delegate void DrawFn(P s,int n,int first);
    delegate void Topo(P s,int type);
    delegate void Targets(P s,int n,P* v,P dep);
    delegate void Port(P s,int n,float* v);
    delegate void Update(P s,P dest,int idx,P box,void* data,int pitch,int depth);
    delegate void CopyFn(P s,P dest,P src);
    delegate int MapFn(P s,P tex,int idx,int mode,int flags,void* data);
    delegate void UnmapFn(P s,P tex,int idx);
    delegate int Flip(P s,int sync,int flags);
    delegate void ClearFn(P s,P v,float* color);
    delegate void Reset(P s);
    public P device;
    P ctx,chain,constants,sampler;
    public Tex screen;
    Set resources; Attach ps; DrawFn draw; Targets targets; Port port; Update update; CopyFn copy; MapFn map; UnmapFn unmap; Flip present; ClearFn clear;
    public P blit,luma,estimate,refine,middle,scene,edge,consensus,reduce,detail,stabilize,yuv;
    List<P> owned=new List<P>();
    P Keep(P p) {owned.Add(p);return p;}
    P Load(string id,bool vs=false) {
        using(Stream s=Assembly.GetExecutingAssembly().GetManifestResourceStream(id)){
            byte[] b=new BinaryReader(s).ReadBytes((int)s.Length); P p;
            Check(Fn<Shader>(device,vs?12:15)(device,b,(P)b.Length,P.Zero,out p)); return Keep(p);
        }
    }
    public class Tex:IDisposable {
        public int w,h; public P tex,rt,srv;
        public void Dispose(){Drop(ref rt);Drop(ref srv);Drop(ref tex);}
    }
    public Tex Texture(int w,int h,int fmt=87,bool stage=false) {
        Tex t=new Tex{w=w,h=h};
        int* a=stackalloc int[11]{w,h,1,1,fmt,1,0,stage?3:0,stage?0:40,stage?131072:0,0};
        Check(Fn<Make>(device,5)(device,a,P.Zero,out t.tex));
        if(!stage) { Check(Fn<View>(device,7)(device,t.tex,P.Zero,out t.srv));Check(Fn<View>(device,9)(device,t.tex,P.Zero,out t.rt)); }
        return t;
    }
    public void Init(P hwnd,int w,int h){
        Chain c=new Chain{w=w,h=h,d=1,format=87,samples=1,usage=32,count=2,hwnd=hwnd,windowed=1,effect=4};
        int level;Check(D3D11CreateDeviceAndSwapChain(P.Zero,1,P.Zero,32,P.Zero,0,7,ref c,out chain,out device,out level,out ctx));
        P dx=Query(device,"77db970f-6276-48ba-ba28-070143b4392c");
        try { Check(Fn<Limit>(dx,12)(dx,1)); }finally{Drop(ref dx);}
        Guid guid=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        screen=new Tex{w=w,h=h};
        Check(Fn<BufferFn>(chain,9)(chain,0,ref guid,out screen.tex));
        Check(Fn<View>(device,9)(device,screen.tex,P.Zero,out screen.rt));
        int* bd=stackalloc int[6]{48,0,4,0,0,0}; Check(Fn<Make>(device,3)(device,bd,P.Zero,out constants));
        int* sd=stackalloc int[13]{21,3,3,3,0,1,1,0,0,0,0,0,0}; Check(Fn<Sample>(device,23)(device,sd,out sampler));
        P val=sampler; Fn<Set>(ctx,10)(ctx,0,1,&val);
        val=constants;Fn<Set>(ctx,16)(ctx,0,1,&val);
        Fn<Attach>(ctx,11)(ctx,Load("Vertex",true),P.Zero,0); Fn<Topo>(ctx,24)(ctx,4);
        blit=Load("Copy");luma=Load("Luma");estimate=Load("Estimate");refine=Load("Refine");middle=Load("Middle");scene=Load("Scene");
        edge=Load("Edge");consensus=Load("Consensus");reduce=Load("Reduce");detail=Load("Detail");stabilize=Load("Stabilize");yuv=Load("UsbColor");
        resources=Fn<Set>(ctx,8);ps=Fn<Attach>(ctx,9);draw=Fn<DrawFn>(ctx,13);targets=Fn<Targets>(ctx,33);port=Fn<Port>(ctx,44);update=Fn<Update>(ctx,48);
        copy=Fn<CopyFn>(ctx,47);map=Fn<MapFn>(ctx,14);unmap=Fn<UnmapFn>(ctx,15);present=Fn<Flip>(chain,8);clear=Fn<ClearFn>(ctx,50);
    }
    public void Black(){float* v=stackalloc float[4]{0,0,0,1};clear(ctx,screen.rt,v);}
    public void Params(float x=0,float y=0,float w=1,float h=1,float time=0,float strength=1,float guard=0,float contours=0,float zoom=0,float phase=.5f) {
        float* v=stackalloc float[12]{x,y,w,h,time,strength,guard,contours,zoom,phase,0,0};update(ctx,constants,0,P.Zero,v,0,0);
    }
    public void Draw(Tex dst,P shader,Tex a=null,Tex b=null,Tex c=null,int x=0,int y=0,int w=0,int h=0) {
        float* vp=stackalloc float[6]{x,y,w>0?w:dst.w,h>0?h:dst.h,0,1};
        port(ctx,1,vp);P rt=dst.rt; targets(ctx,1,&rt,P.Zero);
        P* src=stackalloc P[3]{a==null?P.Zero:a.srv,b==null?P.Zero:b.srv,c==null?P.Zero:c.srv};
        resources(ctx,0,3,src);ps(ctx,shader,P.Zero,0);draw(ctx,3,0);
        src[0]=src[1]=src[2]=P.Zero;resources(ctx,0,3,src);targets(ctx,0,null,P.Zero);
    }
    public void Upload(Tex t,P data,int pitch){update(ctx,t.tex,0,P.Zero,(void*)data,pitch,0);}
    public void Copy(Tex t,P from){copy(ctx,t.tex,from);}
    public void Read(Tex from,Tex stage,byte[] data,int pitch){
        copy(ctx,stage.tex,from.tex);P* m=stackalloc P[3]; Check(map(ctx,stage.tex,0,1,0,m));
        try {for(int i=0;i<stage.h;i++)Marshal.Copy(m[0]+i*((int*)m)[2],data,i*pitch,pitch);}
        finally {unmap(ctx,stage.tex,0);}
    }
    public void Present(){int hr=present(chain,1,0);Check(hr);if(hr!=0)System.Threading.Thread.Sleep(15);}
    public void Dispose(){
        if(ctx!=P.Zero)Fn<Reset>(ctx,110)(ctx);
        if(screen!=null)screen.Dispose();
        foreach(P obj in owned)Marshal.Release(obj);
        Drop(ref sampler);Drop(ref constants); Drop(ref chain);Drop(ref ctx);Drop(ref device);
    }
}

class WindowFeed:IDisposable {
    public FrameTime time;
    [DllImport("combase")] static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string str,int length,out P handle);
    [DllImport("combase")] static extern int WindowsDeleteString(P h);
    [DllImport("combase")] static extern int RoGetActivationFactory(P h,ref Guid id,out P factory);
    [DllImport("d3d11")] static extern int CreateDirect3D11DeviceFromDXGIDevice(P dx,out P dev);
    delegate int Create(P f,P win,ref Guid iid,out P item);
    delegate int Access(P a,ref Guid iid,out P tex);
    GraphicsCaptureItem item; Direct3D11CaptureFramePool pool; GraphicsCaptureSession session; IDirect3DDevice bridge;
    SizeInt32 size; const DirectXPixelFormat format=DirectXPixelFormat.B8G8R8A8UIntNormalized;
    public void Start(P hwnd,P device) {
        if(!GraphicsCaptureSession.IsSupported())throw new Exception("This version of Windows does not support window capture.");
        string name="Windows.Graphics.Capture.GraphicsCaptureItem";P h,fac=P.Zero,ptr=P.Zero;
        Gpu.Check(WindowsCreateString(name,name.Length,out h));
        try{
            Guid id=new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
            Gpu.Check(RoGetActivationFactory(h,ref id,out fac));id=new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
            Gpu.Check(Gpu.Fn<Create>(fac,3)(fac,hwnd,ref id,out ptr));
            item=(GraphicsCaptureItem)Marshal.GetObjectForIUnknown(ptr);
        }finally{Gpu.Drop(ref ptr);Gpu.Drop(ref fac);WindowsDeleteString(h);}
        P dx=Gpu.Query(device,"54EC77FA-1377-44E6-8C32-88FD5F44C84C");
        try { Gpu.Check(CreateDirect3D11DeviceFromDXGIDevice(dx,out ptr));bridge=(IDirect3DDevice)Marshal.GetObjectForIUnknown(ptr);}
        finally{Gpu.Drop(ref ptr);Gpu.Drop(ref dx);}
        size=item.Size;pool=Direct3D11CaptureFramePool.CreateFreeThreaded(bridge,format,3,size);
        session=pool.CreateCaptureSession(item);session.IsCursorCaptureEnabled=false;session.StartCapture();
    }
    public bool Next(Gpu gpu,ref Gpu.Tex raw){
        Direct3D11CaptureFrame frame=pool.TryGetNextFrame();if(frame==null)return false;
        for(int i=0;i<2;i++){var next=pool.TryGetNextFrame();if(next==null)break;frame.Dispose();frame=next;}
        SizeInt32 sz=frame.ContentSize;
        using(frame){
            if(sz.Width<16||sz.Height<16)return false;
            if(sz.Width==size.Width&&sz.Height==size.Height){
                if(raw==null||raw.w!=sz.Width||raw.h!=sz.Height){if(raw!=null)raw.Dispose();raw=gpu.Texture(sz.Width,sz.Height);}
                time=new FrameTime(frame.SystemRelativeTime,FrameTime.Now);
                using(var surf=frame.Surface){
                    P unk=Marshal.GetIUnknownForObject(surf),a=P.Zero,tex=P.Zero;
                    try{
                        a=Gpu.Query(unk,"A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
                        Guid g=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");Gpu.Check(Gpu.Fn<Access>(a,3)(a,ref g,out tex));gpu.Copy(raw,tex);
                    }finally{Gpu.Drop(ref tex);Gpu.Drop(ref a);Gpu.Drop(ref unk);}
                }
                return true;
            }
        }
        size=sz;pool.Recreate(bridge,format,3,size);return false;
    }
    public void Dispose(){if(session!=null)session.Dispose();if(pool!=null)pool.Dispose();if(bridge!=null)bridge.Dispose();}
}
