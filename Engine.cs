using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Threading;
using P=System.IntPtr;
using Tex=Gpu.Tex;

sealed class Engine {
    public P target,window;
    public bool usb;
    public volatile bool sound;
    UsbFeed card;
    CardSound audio;
    string audioError="";
    void UpdateAudio(){
        try{
            if(sound&&audio==null){
                audio=new CardSound();
                audio.Open().GetAwaiter().GetResult();
                audioError="";
            }
            if(audio==null)return;
            if(audio.failed)throw new Exception("Audio device disconnected.");
            audio.Set(sound);
        }catch(Exception e){
            if(audio!=null)try{audio.Dispose();}catch{}
            audio=null;sound=false;
            string detail=e.Message.Split('\r','\n')[0];
            if(detail.Length>86)detail=detail.Substring(0,83)+"…";
            audioError="No audio. "+detail+"   Press S to reconnect.";
        }
    }
    public volatile bool resetLatency,stop,hud=true,light,aa=true,panOnly,guard=true,contours=true,timed=true;
    public volatile int mode,crop;
    public int width,height;

    public Action<string> fail;
    public int testSeconds=0;
    public string log=null;
    public string[] names={"Auto","30 → 60","Original"};
    [DllImport("user32")] static extern bool IsWindow(P h);
    [DllImport("user32")] static extern bool IsIconic(P h);
    [DllImport("winmm")] static extern int timeBeginPeriod(int x);
    [DllImport("winmm")] static extern int timeEndPeriod(int x);
    readonly Gpu gpu=new Gpu();
    readonly WindowFeed feed=new WindowFeed();
    readonly List<Tex> all=new List<Tex>();
    Tex Make(int w,int h,int format=87,bool stage=false){Tex t=gpu.Texture(w,h,format,stage);all.Add(t);return t;}
    sealed class Frame {
        public FrameTime time;
        public Tex full,half,small,hd,sd;
        public byte[] sample=new byte[160*90];
        public Frame(Engine e,int w){full=sd=e.Make(w,w*9/16);half=e.Make(320,180,61);small=e.Make(160,90,61);}
    }
    Tex raw,coarse,fine,stage,banner,mid,fast,filtered,dense,stable,stableLow;
    FrameTime rawTime;
    void MakeFrame(Frame f,int cropT,int cropB,int cropX){
        f.time=rawTime;
        if(usb){
            if(light)f.full=f.sd;
            else f.full=f.hd??(f.hd=Make(1920,1080));
        }
        float x=Math.Min(.32f,(float)cropX/raw.w);
        float y=Math.Min(.32f,(float)cropT/raw.h);
        float bottomY=Math.Min(.32f,(float)cropB/raw.h);
        float sx=1-2*x,sy=1-y-bottomY;
        // Prefilter when shrinking a larger PotPlayer window. Leave 1:1 input intact.
        float rx=raw.w*sx/f.full.w,ry=raw.h*sy/f.full.h;
        float dx=Math.Min(.38f,Math.Max(0,rx-1)*.52f)*sx/f.full.w;
        float dy=Math.Min(.38f,Math.Max(0,ry-1)*.52f)*sy/f.full.h;
        gpu.Params(x,y,sx,sy,dx,dy);
        if(usb&&raw.w==f.full.w&&raw.h==f.full.h)gpu.Copy(f.full,raw.tex);
        else gpu.Draw(f.full,aa&&(dx>0||dy>0)?gpu.reduce:gpu.blit,raw);
        gpu.Params(.25f/320,.25f/180);gpu.Draw(f.half,gpu.luma,f.full);
        // A bilinear tap centered on four R8 texels averages the 2x2 block.
        gpu.Params();gpu.Draw(f.small,gpu.blit,f.half);
        if(usb&&card!=null)Buffer.BlockCopy(card.luma,0,f.sample,0,f.sample.Length);
        else gpu.Read(f.small,stage,f.sample,160);
    }
    static bool Changed(byte[] a,byte[] b,out bool cut){
        int sum=0,moved=0,large=0;
        for(int i=0;i<a.Length;i++){int d=Math.Abs(a[i]-b[i]);sum+=d;if(d>8)moved++;if(d>25)large++;}
        cut=sum>58*a.Length && large>a.Length*.58;
        return sum>a.Length*1.35||moved>180||large>24;
    }
    // Detect 30 Hz content from adjacent incoming frames, independent of the
    // presentation queue. Start in passthrough and require repeated evidence.
    sealed class UsbCadence {
        readonly byte[] last=new byte[160*90];
        int history,samples;
        bool synth;
        public void Reset(){history=samples=0;synth=false;}
        public bool Observe(byte[] frame){
            int motion=0;
            if(samples>0){
                for(int i=0;i<frame.Length;i++){
                    int d=frame[i]-last[i];
                    if(d>5||d< -5)motion+=Math.Min(32,Math.Abs(d)-5);
                    if(motion>=700)break;
                }
            }
            Buffer.BlockCopy(frame,0,last,0,last.Length);
            if(samples<10)samples++;
            history=((history<<1)|(motion>=700?1:0))&255;
            if(!synth){
                if(samples>=7&&((history&63)==42||(history&63)==21))synth=true;
            }else if((history&7)==7||history==0)synth=false;
            return synth;
        }
    }
    // At most one future source frame is kept after a presentation. If capture
    // delivers A A B C C, both B and C survive even when they arrive one tick apart.
    // Similarity only ranks competing candidates. A lone subtle update always wins.
    sealed class PairQueue {
        Frame first,second;
        int count;
        bool different;
        int movingPairs,lockout;
        public PairQueue(Engine e){first=new Frame(e,1280);second=new Frame(e,1280);}
        public void Clear(){count=movingPairs=lockout=0;different=false;}
        static void Swap(ref Frame a,ref Frame b){Frame t=a;a=b;b=t;}
        static bool Distinct(Frame a,Frame b){
            int total=0,strong=0;
            for(int i=0;i<a.sample.Length;i++){
                int d=Math.Abs(a.sample[i]-b.sample[i]);
                // Ignore small fluctuations in a recompressed duplicate. Keep a
                // fast path for local movement against an otherwise static frame.
                if(d>3)total+=d-3;
                if(d>20 && ++strong>=5)return true;
            }
            return total>1800||strong>=2;
        }
        public void Push(Frame prev,ref Frame f){
            if(count==0||!different){
                different=Distinct(prev,f);Swap(ref first,ref f);count=1;return;
            }
            if(count==1){
                if(!Distinct(first,f)){Swap(ref first,ref f);return;}
                Swap(ref second,ref f);count=2;return;
            }
            if(Distinct(second,f))Swap(ref first,ref second);
            Swap(ref second,ref f);
        }
        public bool Take(ref Frame f,int age){
            if(age<2||count==0)return false;
            // Re-align only after sustained motion. Tiny changes near the
            // duplicate threshold must not repeatedly shift the output phase.
            if(!different&&movingPairs>=3&&lockout==0&&age==2){
                lockout=15;return false;
            }
            if(lockout>0)lockout--;
            movingPairs=different?Math.Min(3,movingPairs+1):0;
            Swap(ref first,ref f);
            if(--count>0){Swap(ref first,ref second);different=true;}
            return true;
        }
    }
    // Dominant translation supplies a continuous fallback for unstable local matches.
    // A clipped error limits the influence of foreground traffic and the HUD.
    static int PanCost(byte[] a,byte[] b,int dx,int dy,int limit=int.MaxValue){
        int offset=dy*160+dx,total=0;
        for(int y=12;y<78;y+=5){
            int start=y*160+26+(y/5)%5;
            for(int k=start;k<y*160+134;k+=5){
                int d=a[k]-b[k+offset];if(d<0)d=-d;
                total+=d<38?d:38;
            }
            if(total>=limit)return total;
        }
        return total;
    }
    static float VertexOffset(int left,int center,int right){
        int curve=left+right-2*center;
        return curve<=0?0:Math.Max(-.5f,Math.Min(.5f,.5f*(left-right)/curve));
    }
    static void Pan(byte[] a,byte[] b,out float x,out float y,out float trust){
        x=y=trust=0;
        int still=PanCost(a,b,0,0),best=still,bx=0,by=0;
        if(still<260)return;
        for(int j=-8;j<=8;j++)for(int i=-14;i<=14;i++){
            int score=PanCost(a,b,i,j,best)+3*(Math.Abs(i)+Math.Abs(j));
            if(score<best){best=score;bx=i;by=j;}
        }
        // Fast turns can exceed the old 112-pixel search limit.
        if(best>still*.40 && still>1300){
            for(int j=-8;j<=8;j++)for(int i=15;i<=24;i++)for(int side=-1;side<=1;side+=2){
                int score=PanCost(a,b,i*side,j,best)+3*(i+Math.Abs(j));
                if(score<best){best=score;bx=i*side;by=j;}
            }
        }
        int mid=PanCost(a,b,bx,by);
        float fx=VertexOffset(PanCost(a,b,bx-1,by),mid,PanCost(a,b,bx+1,by));
        float fy=VertexOffset(PanCost(a,b,bx,by-1),mid,PanCost(a,b,bx,by+1));
        x=(bx+fx)/160f;y=(by+fy)/90f;
        trust=Math.Min(1,Math.Max(0,1.8f*(still-mid)/still));
        if(bx==0&&by==0)trust=Math.Min(.38f,Math.Abs(fx)+Math.Abs(fy));
    }
    // Rotation moves the sides of a perspective image faster than its center.
    // Test a small family of continuous camera fields on the existing luma data.
    static int RotationCost(byte[] a,byte[] b,float sx,float sy,float k){
        int cost=0;
        for(int y=15;y<76;y+=4)for(int x=23+(y%3);x<137;x+=4){
            float rx=(x-79.5f)/160, ry=(y-44.5f)/160;
            float dx=sx*(1+k*rx*rx),dy=sy+k*sx*rx*ry;
            int x0=(int)(x-.5f*dx+.5f),y0=(int)(y-.5f*dy+.5f);
            int x1=x0+(int)Math.Round(dx),y1=y0+(int)Math.Round(dy);
            if(x0<0||x0>=160||x1<0||x1>=160||y0<0||y0>=90||y1<0||y1>=90){cost+=32;continue;}
            cost+=Math.Min(32,Math.Abs(a[x0+y0*160]-b[x1+y1*160]));
        }
        return cost;
    }
    static float Rotation(byte[] a,byte[] b,ref float x,float y,ref float trust){
        if(Math.Abs(x)<.012f)return 0;
        float sx=x*160,sy=y*90;
        int flat=RotationCost(a,b,sx,sy,0),best=flat;
        float shift=sx,curve=0;
        for(int j=1;j<=6;j++)for(int t=-3;t<=2;t++){
            float test=sx+Math.Sign(sx)*t*.5f;
            int score=RotationCost(a,b,test,sy,j*.5f);
            if(score<best){best=score;curve=j*.5f;shift=test;}
        }
        if(best>=flat*.93f)return 0;
        x=shift/160;
        int still=RotationCost(a,b,0,0,0);
        if(still>0)trust=Math.Max(trust,Math.Min(1,1.8f*(still-best)/still));
        return curve;
    }
    // Compare both sides of the road at symmetric offsets. Exclude the
    // bottom-center vehicle and HUD. Only accept expansion if it improves
    // both halves, so one passing object cannot steer the whole image.
    static int TravelCost(byte[] a,byte[] b,float sx,float sy,float z,out int left){
        int l=0,r=0;
        for(int y=15;y<78;y+=4){
            float dy=sy+z*(y-44.5f);
            int y0=(int)(y-.5f*dy+.5f),y1=y0+(int)Math.Round(dy);
            for(int x=12+(y%3);x<149;x+=5){
                if(y>45&&((x>56&&x<104)||x<30))continue;
                float dx=sx+z*(x-79.5f);
                int x0=(int)(x-.5f*dx+.5f),x1=x0+(int)Math.Round(dx);
                int d=Math.Min(32,Math.Abs(a[x0+y0*160]-b[x1+y1*160]));
                if(x<80)l+=d;else r+=d;
            }
        }
        left=l;return l+r;
    }
    static float Travel(byte[] a,byte[] b,ref float x,ref float y,ref float trust){
        if(Math.Abs(x)>.045f||Math.Abs(y)>.05f||trust>.92f)return 0;
        float sx=x*160,sy=y*90;
        int left,part;
        int flat=TravelCost(a,b,sx,sy,0,out left);
        if(flat<540)return 0;
        int best=flat;float zoom=0,bx=sx,by=sy;
        for(int i=-6;i<=6;i++){
            if(i==0)continue;
            float z=i*.0125f;
            for(int k=0;k<2;k++){
                float tx=k==0?sx:0,ty=k==0?sy:0;
                int score=TravelCost(a,b,tx,ty,z,out part);
                if(score<best&&part<left*.97f&&score-part<(flat-left)*.97f){
                    zoom=z;bx=tx;by=ty;best=score;
                }
            }
        }
        if(best>=flat*.89f)return 0;
        float start=zoom;x=bx/160;y=by/90;
        for(int j=-1;j<=1;j++)for(int k=-1;k<=1;k++)for(int i=-1;i<=1;i++){
            float z=start+i*.004f,tx=bx+j*.33f,ty=by+k*.33f;
            int score=TravelCost(a,b,tx,ty,z,out part);
            if(score<best&&part<left&&score-part<flat-left){
                zoom=z;x=tx/160;y=ty/90;best=score;
            }
        }
        trust=Math.Max(trust,Math.Min(1,2.1f*(flat-best)/flat));
        return zoom;
    }
    // The most recent five input samples cover a fixed two-tick playout
    // offset, including a possible run of new frames on every input tick.
    sealed class Timeline {
        public readonly Frame[] frames=new Frame[5];
        public readonly int[] stamps=new int[5];
        int head=-1,count,quietTicks;
        public int lastShown=-1;
        public Timeline(Engine e){for(int i=0;i<frames.Length;i++)frames[i]=new Frame(e,1280);}
        public void Clear(){count=quietTicks=0;head=lastShown=-1;}
        readonly byte[] previousSample=new byte[160*90];
        public bool NewImage(byte[] sample,int tick){
            // Detect idle time on adjacent inputs, independently of the
            // last stored image. Small changes must not accumulate in bursts.
            int energy=0;
            if(count>0)for(int i=0;i<sample.Length;i++){
                int d=Math.Abs(previousSample[i]-sample[i]);
                if(d>4)energy+=Math.Min(40,d-4);
                if(energy>=180)break;
            }
            Buffer.BlockCopy(sample,0,previousSample,0,sample.Length);
            if(count==0||energy>=180){quietTicks=0;return true;}
            if(quietTicks<5)quietTicks++;
            return quietTicks>=4||energy>=8;
        }
        public Frame Add(int tick){
            head=(head+1)%5;count=Math.Min(5,count+1);
            stamps[head]=tick;return frames[head];
        }
        public void Resolve(int tick,out int left,out int right,out float phase){
            int target=tick-2;left=right=-1;phase=0;
            for(int i=0;i<count;i++){
                int slot=(head+5-i)%5;
                if(stamps[slot]<=target){left=slot;break;}
                right=slot;
            }
            if(left<0){left=right;right=-1;return;}
            if(stamps[left]==target||right<0||stamps[right]-stamps[left]>4||quietTicks>=4){right=-1;return;}
            phase=(target-stamps[left])/(float)(stamps[right]-stamps[left]);
        }
    }
    int cachedFrom=-1,cachedTo=-1;
    float cx,cy,cc,ck,cz;
    bool cachedGlobal,cachedGuard,cachedContours;
    float lastPan,lastY,lastCurve;
    int consistent=0,weak=0;
    void ResetFlow(){
        cachedFrom=cachedTo=-1;consistent=weak=0;lastPan=lastY=lastCurve=0;
    }
    void StabilizePan(byte[] a,byte[] b,ref float x,ref float y,ref float curve,ref float confidence){
        float gap=Math.Abs(x-lastPan);
        bool agrees=gap<Math.Max(.007f,.40f*Math.Abs(lastPan))&&Math.Abs(y-lastY)<.014f;
        // Recheck sudden reversals on a denser grid before carrying the
        // old vector over. A real stop or change of direction must win.
        if(consistent>=2&&!agrees&&confidence<.34f&&weak<2&&Math.Abs(lastPan)>.016f){
            int stay=RotationCost(a,b,0,0,0);
            int proposed=RotationCost(a,b,x*160,y*90,curve);
            int prior=RotationCost(a,b,lastPan*160,lastY*90,lastCurve);
            if(prior<stay*.975f&&prior<proposed*1.04f){
                weak++;x=lastPan;y=lastY;curve=lastCurve;confidence=.39f;return;
            }
        }
        if(agrees&&consistent>0){
            consistent=Math.Min(6,consistent+1);
            if(consistent>=3&&Math.Abs(x)>.012f){
                // Keep the displacement measured for this pair. Only stabilize
                // the confidence and small variations in the perspective term.
                confidence=Math.Max(.46f,confidence);
                if(Math.Abs(curve-lastCurve)<1.1f)curve=.65f*curve+.35f*lastCurve;
            }
        }else consistent=confidence>.17f?1:0;
        weak=0;lastPan=x;lastY=y;lastCurve=curve;
    }
    Tex Interpolate(Frame a,Frame b,bool low,float phase=.5f,int from=-1,int to=-1){
        bool reuse=from>=0&&from==cachedFrom&&to==cachedTo&&panOnly==cachedGlobal&&guard==cachedGuard&&contours==cachedContours;
        if(reuse){
            Tex dest=low?fast:mid;
            gpu.Params(cx,cy,cc,1,cachedGlobal?1:0,ck,cachedGuard?1:0,cachedContours?1:0,cz,phase);
            gpu.Draw(dest,gpu.middle,a.full,b.full,cachedGlobal?null:stable);
            return dest;
        }
        float panX,panY,confidence;
        Pan(a.sample,b.sample,out panX,out panY,out confidence);
        bool global=panOnly;
        float curve=Rotation(a.sample,b.sample,ref panX,panY,ref confidence);
        float zoom=curve==0?Travel(a.sample,b.sample,ref panX,ref panY,ref confidence):0;
        if(from>=0&&zoom==0)StabilizePan(a.sample,b.sample,ref panX,ref panY,ref curve,ref confidence);
        else consistent=weak=0;
        cachedFrom=from;cachedTo=to;cx=panX;cy=panY;cc=confidence;ck=curve;cz=zoom;
        cachedGlobal=global;cachedGuard=guard;cachedContours=contours;
        Tex result=low?fast:mid;
        if(usb)low=false;
        gpu.Params(panX,panY,confidence,low?0:1,global?1:0,curve,guard?1:0,cachedContours?1:0,zoom,phase);
        if(global){
            gpu.Draw(result,gpu.middle,a.full,b.full);
            return result;
        }
        gpu.Draw(coarse,gpu.estimate,a.small,b.small);
        if(!low){
            gpu.Draw(fine,gpu.refine,a.half,b.half,coarse);
            gpu.Draw(filtered,gpu.consensus,a.half,b.half,fine);
            gpu.Draw(dense,gpu.detail,a.full,b.full,filtered);
        }
        Tex flow=low?stableLow:stable;
        gpu.Draw(flow,gpu.stabilize,a.small,b.small,low?coarse:dense);
        gpu.Draw(result,gpu.middle,a.full,b.full,flow);
        return result;
    }
    void DelayCaption(Tex bar,Latency meter){
        using(Bitmap bitmap=new Bitmap(bar.w,bar.h,PixelFormat.Format32bppArgb))
        using(Graphics g=Graphics.FromImage(bitmap))
        using(Font label=new Font("Segoe UI",17,FontStyle.Bold,GraphicsUnit.Pixel))
        using(Font hint=new Font("Segoe UI",14,GraphicsUnit.Pixel))
        using(Brush accent=new SolidBrush(meter.Warning?Color.FromArgb(255,182,89):Color.FromArgb(111,245,188))){
            g.Clear(Color.FromArgb(13,20,29));g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.FillRectangle(accent,0,0,4,bar.h);
            g.DrawString(meter.Text,label,accent,14,8);
            g.DrawString("L   Reset stats",hint,Brushes.WhiteSmoke,bar.w-132,10);
            var bits=bitmap.LockBits(new Rectangle(0,0,bitmap.Width,bitmap.Height),ImageLockMode.ReadOnly,bitmap.PixelFormat);
            gpu.Upload(bar,bits.Scan0,bits.Stride);bitmap.UnlockBits(bits);
        }
    }
    void Caption(string line,string help){
        using(Bitmap bitmap=new Bitmap(banner.w,banner.h,PixelFormat.Format32bppArgb))
        using(Graphics g=Graphics.FromImage(bitmap))
        using(Font label=new Font("Segoe UI",15,FontStyle.Bold,GraphicsUnit.Pixel))
        using(Font small=new Font("Segoe UI",14,GraphicsUnit.Pixel))
        using(Brush mint=new SolidBrush(Color.FromArgb(111,245,188))){
            g.Clear(Color.FromArgb(13,20,29));g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.FillRectangle(mint,0,0,4,banner.h);g.DrawString(line,label,mint,14,5);g.DrawString(help,small,Brushes.WhiteSmoke,14,28);
            var bits=bitmap.LockBits(new Rectangle(0,0,bitmap.Width,bitmap.Height),ImageLockMode.ReadOnly,bitmap.PixelFormat);
            gpu.Upload(banner,bits.Scan0,bits.Stride);bitmap.UnlockBits(bits);
        }
    }
    public void Run(){
        timeBeginPeriod(1);
        try{Loop();}
        catch(Exception ex){if(log!=null)System.IO.File.AppendAllText(log,ex.ToString());if(!stop)fail(ex.Message+"  (0x"+ex.HResult.ToString("X8")+")");}
        finally{
            if(audio!=null)try{audio.Dispose();}catch{}
            if(card!=null)try{card.Dispose();}catch{}
            try{feed.Dispose();}catch{}
            if(raw!=null)raw.Dispose();foreach(Tex t in all)t.Dispose();gpu.Dispose();timeEndPeriod(1);
        }
    }
    // The tested PotPlayer skin adds 4px at each side and a 42/83px header/footer.
    void Crop(bool demo,out int x,out int y,out int b){
        x=y=b=0;
        if(demo||usb||crop==1)return;
        int extra=raw.h-(raw.w-8)*9/16;
        if(crop==2||Math.Abs(extra-125)<=5){x=4;y=42;b=83;}
        else if(extra>10){y=b=Math.Max(0,(raw.h-raw.w*9/16)/2);}
        else x=Math.Max(0,(raw.w-raw.h*16/9)/2);
        y=Math.Min(y,raw.h/4);b=Math.Min(b,raw.h/4);x=Math.Min(x,raw.w/4);
    }
    // Let Present(1) pace the normal 60 Hz path. A single short interval
    // after a late one is a catch-up, not evidence of a faster display.
    sealed class Pacer {
        int quick,stable;
        double target;
        public int Delay(double now,double previous){
            if(previous<=0||now-previous>80){quick=stable=0;target=0;return 0;}
            double elapsed=now-previous;
            if(target==0){
                quick=elapsed<13?quick+1:0;
                if(quick<4)return 0;
                target=previous+1000.0/60;
            }
            stable=elapsed>14?stable+1:0;
            if(stable>=12){quick=stable=0;target=0;return 0;}
            double remaining=target-now;
            target=Math.Max(target,now-2)+1000.0/60;
            return Math.Max(0,Math.Min(16,(int)remaining));
        }
    }
    void Loop(){
        gpu.Init(window,width,height);
        bool demo=target==P.Zero&&!usb;
        if(usb){
            card=new UsbFeed();
            try{card.Start().GetAwaiter().GetResult();}
            catch(Exception e){throw new Exception("USB. "+e.Message+" If the card is busy, close PotPlayer and try again.",e);}
        }else if(!demo)feed.Start(target,gpu.device);else raw=gpu.Texture(1920,1080);
        stage=Make(160,90,61,true);coarse=Make(40,23,10);fine=Make(80,45,10);
        filtered=Make(80,45,10);dense=Make(160,90,10);
        stable=Make(160,90,10);stableLow=Make(40,23,10);
        banner=Make(usb?1260:1090,56);mid=usb?Make(1920,1080):Make(1280,720);fast=usb?Make(1280,720):Make(960,540);
        Tex delayBar=demo?null:Make(1140,40);
        var normalMeter=new Latency();
        var directMeter=new Latency();
        Latency meter=null;
        string delayCaption=null;
        bool delayWarning=false;
        PairQueue pairs=new PairQueue(this);
        var timeline=usb?new Timeline(this):null;
        bool oldTimed=timed,wasTimed=false;
        int longGaps=0;
        var detector=new UsbCadence();
        bool autoSynth=false;
        Frame prev=new Frame(this,1280),incoming=new Frame(this,1280),spare=new Frame(this,1280);
        int tick=0,news=0,generated=0,reals=0,repeat=0,slow=0,received=0;
        int cadence=0,oldMode=-1,oldCrop=-1,lastTick=0,bypass=0;
        bool waiting=false,valid=false,showReal=false,queued=false,queueCut=false,oldLight=light;
        double lastInput=-1000,lastNew=-1000,lastTime=0,lastStats=0;
        var watch=Stopwatch.StartNew();
        var times=new List<double>(90);
        var pacer=new Pacer();
        double maximum=0;
        int similar=0;
        int vw=Math.Min(width,height*16/9),vh=vw*9/16;
        string line="Connecting…",notice="";
        string oldCaption="";
        while(!stop){
            double now=watch.Elapsed.TotalMilliseconds;
            if(!demo&&!usb&&!IsWindow(target))throw new Exception("PotPlayer closed. Open it again and reconnect.");
            int m=mode;
            bool changed=timed!=oldTimed||m!=oldMode||crop!=oldCrop;
            if(changed||oldLight!=light||resetLatency){
                resetLatency=false;normalMeter.Reset();directMeter.Reset();
            }
            if(changed||(usb&&oldLight!=light)){oldTimed=timed;timeline?.Clear();ResetFlow();pairs.Clear();detector.Reset();autoSynth=false;valid=queued=showReal=waiting=false;cadence=bypass=0;oldMode=m;oldCrop=crop;oldLight=light;}
            bool got;
            if(demo){
                int n=(int)(now*.03);
                gpu.Params(time:n/30f);gpu.Draw(raw,gpu.scene);got=true;
            }else if(usb){
                UpdateAudio();
                got=card.Next(gpu,ref raw,m!=2);
                if(now>5000&&lastInput<0)throw new Exception("No frames received. Stop capture in PotPlayer and check USB and the console signal.");
            }else got=feed.Next(gpu,ref raw);
            if(!usb)oldLight=light;
            if(got&&!demo)rawTime=usb?card.time:feed.time;
            bool usbAuto=usb&&m==0;
            if(usbAuto){
                if(got){
                    if(now-lastInput>95)detector.Reset();
                    bool nextMode=detector.Observe(card.luma);
                    if(autoSynth!=nextMode){
                        pairs.Clear();valid=queued=showReal=waiting=false;
                        autoSynth=nextMode;
                    }
                }
                m=autoSynth?1:2;
            }
            bool fresh=false,cut=false;
            if(got){received++;lastInput=now;waiting=true;}
            bool useTime=usb&&m==1&&oldTimed;
            if(wasTimed!=useTime){
                wasTimed=useTime;timeline?.Clear();ResetFlow();pairs.Clear();
                valid=showReal=queued=false;
            }
            // Automatic passthrough and interpolation have different fixed delays.
            Latency active=m==2?directMeter:normalMeter;
            if(meter!=active){meter=active;meter.Pause();}
            FrameTime shown=default(FrameTime);
            Tex output=null;
            bool synthesized=false,original=false;
            if(useTime){
                waiting=false;
                if(got&&timeline.NewImage(card.luma,tick)){
                    MakeFrame(timeline.Add(tick),0,0,0);news++;
                }
                int left,right;float phase;
                timeline.Resolve(tick,out left,out right,out phase);
                if(left>=0){
                    var a=timeline.frames[left];int start=timeline.stamps[left];
                    valid=true;output=a.full;shown=a.time;
                    if(right>=0){
                        var b=timeline.frames[right];int finish=timeline.stamps[right];
                        Changed(a.sample,b.sample,out cut);
                        if(!cut){
                            output=Interpolate(a,b,oldLight,phase,start,finish);
                            shown=FrameTime.Between(a.time,b.time,phase);
                            synthesized=true;
                            if(finish-start==3&&phase<.5f)longGaps++;
                        }else ResetFlow();
                    }
                    if(!synthesized){
                        original=timeline.lastShown!=start;timeline.lastShown=start;
                        if(tick-start>4)ResetFlow();
                    }
                }
            }else{
                if(m==1&&valid){
                    if(got){
                        int top,bottom,side;Crop(demo,out side,out top,out bottom);
                        MakeFrame(incoming,top,bottom,side);
                        pairs.Push(prev,ref incoming);
                    }
                    waiting=false;
                    fresh=pairs.Take(ref incoming,tick-lastTick);
                    if(fresh&&!Changed(incoming.sample,prev.sample,out cut))similar++;
                }else if(waiting){
                    waiting=false;
                    int top,bottom,side;Crop(demo,out side,out top,out bottom);
                    if(m==2&&usb){
                        fresh=true;
                    }else if(m==2){
                        gpu.Params((float)side/raw.w,(float)top/raw.h,1-2f*side/raw.w,1-(float)(top+bottom)/raw.h);
                        gpu.Draw(incoming.full,gpu.blit,raw);incoming.time=rawTime;fresh=true;
                    }else{
                        MakeFrame(incoming,top,bottom,side);
                        Frame reference=queued?spare:prev;
                        // This low-resolution comparison can miss local or equal-luma motion.
                        // Use it only for early acceptance in Auto and for scene cuts.
                        bool obvious=Changed(incoming.sample,reference.sample,out cut);
                        fresh=!valid||m==1||tick-lastTick>=2||obvious;
                        // Keep even the last subtle update if the source stops sending.
                        if(!fresh)waiting=true;

                    }
                }
                cadence=((cadence<<1)|(fresh?1:0))&63;
                if((cadence&31)==31)bypass=12;else if(bypass>0)bypass--;
                bool direct=m==2||(m==0&&bypass>0);
                bool stale=now-lastNew>95;
                if(fresh){news++;lastNew=now;lastTick=tick;}
                if(direct||!valid||stale){
                    queued=showReal=false;
                    if(fresh){var tmp=prev;prev=incoming;incoming=tmp;valid=true;original=true;}
                }else if(showReal){
                    original=true;showReal=false;
                    if(fresh){var tmp=spare;spare=incoming;incoming=tmp;queued=true;queueCut=cut;}
                }else if(fresh||queued){
                    Frame next=queued?spare:incoming;
                    if(!(queued?queueCut:cut)){
                        output=Interpolate(prev,next,light);shown=FrameTime.Between(prev.time,next.time,.5);synthesized=true;showReal=true;
                    }else{original=true;showReal=false;}
                    var tmp=prev;prev=next;
                    if(queued){
                        spare=tmp;queued=false;
                        if(fresh){tmp=spare;spare=incoming;incoming=tmp;queued=true;queueCut=cut;}
                    }else incoming=tmp;
                }
                if(output==null&&valid){
                    output=usb&&m==2?raw:prev.full;
                    shown=usb&&m==2?rawTime:prev.time;
                }
            }
            gpu.Black();gpu.Params();
            if(output!=null){
                bool smooth=aa&&m!=2;
                if(smooth)gpu.Params(1f/output.w,1f/output.h);
                gpu.Draw(gpu.screen,smooth?gpu.edge:gpu.blit,output,null,null,(width-vw)/2,(height-vh)/2,vw,vh);
                if(smooth)gpu.Params();
            }
            notice="";
            if(usb&&now-lastInput>1400&&now>1400)notice="No new frames from the card. Check the cable and console signal.";
            else if(!demo&&!usb&&IsIconic(target))notice="Restore PotPlayer. Capture pauses when the window is minimized.";
            else if(!demo&&now-lastInput>1400&&now>1400)notice="No new frames. Check PotPlayer playback and the video renderer.";
            if(usb&&notice.Length==0&&hud){
                if(audioError.Length>0)notice=audioError;
                else if(sound&&audio!=null)notice=audio.Warning;
            }
            string help=notice.Length>0?notice:(names[m]+(m==2?"":light?"  ·  540p":"  ·  720p")+"   C "+new[]{"auto","uncropped","panels"}[crop]+"   M mode   Q quality   H stats   F screen   Esc back");
            if(usb&&notice.Length==0)help=(usbAuto?"Auto · ":"")+names[m]+(m==2?"":light?" · 720p":" · 1080p")+"   M mode   Q quality   S "+(sound?"audio on":"audio off")+"   H stats   F screen   Esc back";
            if(notice.Length==0&&m!=2)help+=(aa?"   A on":"   A off")+(panOnly?"   B pan":"   B adapt")+(guard?"   G guard on":"   G guard off");
            if(notice.Length==0&&m!=2&&!panOnly)help+=contours?"   V edges on":"   V edges off";
            if(usb&&m==1&&notice.Length==0)help+=useTime?"   T timing on":"   T timing off";
            if(hud||notice.Length>0){
                string title=(usb?"USB "+card.format+"    ":demo?"TEST    ":"")+line;
                // Keep text rasterization off the expensive interpolation tick.
                if(oldCaption!=title+help&&(!synthesized||oldCaption.Length==0)){
                    Caption(title,help);oldCaption=title+help;
                }
                int bw=Math.Min(width-20,banner.w);gpu.Draw(gpu.screen,gpu.blit,banner,null,null,10,10,bw,banner.h*bw/banner.w);
            }
            if(!demo){
                if(output==null||now-lastInput>1400)meter.Pause();
                if(hud){
                    if((delayCaption!=meter.Text||delayWarning!=meter.Warning)&&(!synthesized||delayCaption==null||tick%15==0)){
                        DelayCaption(delayBar,meter);delayCaption=meter.Text;delayWarning=meter.Warning;
                    }
                    int bw=Math.Min(width-20,delayBar.w),bh=delayBar.h*bw/delayBar.w;
                    gpu.Draw(gpu.screen,gpu.blit,delayBar,null,null,10,height-bh-10,bw,bh);
                }
            }
            double submitted=FrameTime.Now;
            gpu.Present();
            if(!demo&&output!=null&&now-lastInput<=1400)meter.Sample(submitted,shown);
            double end=watch.Elapsed.TotalMilliseconds;
            int delay=pacer.Delay(end,lastTime);
            if(delay>0){Thread.Sleep(delay);end=watch.Elapsed.TotalMilliseconds;}
            if(lastTime>0)maximum=Math.Max(maximum,end-lastTime);
            if(end-lastTime>25)slow++;
            times.Add(end-lastTime);lastTime=end;tick++;
            if(synthesized)generated++;else if(original)reals++;else repeat++;
            double period=(end-lastStats)/1000;
            if(period>=1){
                line=string.Format("Input {0:0.0}   ·   Selected {1:0.0}   +   Generated {2:0.0}   ·   Output {3:0.0} FPS   ·   Repeats {4}   ·   >25 ms {5}   ·   Peak {6:0.0} ms",received/period,news/period,generated/period,(generated+reals)/period,repeat,slow,maximum);
                if(useTime)line+="   ·   3-tick gaps "+longGaps;
                else if(m==1)line+="   ·   Similar pairs "+similar;
                longGaps=0;
                maximum=0;similar=0;

                if(log!=null){
                    times.Sort();System.IO.File.AppendAllText(log,string.Format("{0:0.000} s   {1}    Present {2:0.00}   got {3}   p95 {4:0.00}   max {5:0.00} ms\r\n",end/1000,line+"   "+meter.Text,times.Count/period,received,times[(int)(.95*times.Count)],times[times.Count-1]));
                }
                times.Clear();news=generated=reals=repeat=slow=received=0;lastStats=end;
                if(testSeconds>0&&end>=1000*testSeconds)break;
            }
        }
    }
}
