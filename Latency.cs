using System;
using System.Diagnostics;

// Keep capture and delivery times attached to the pixels, including queued pairs.
struct FrameTime {
    public double source,received;
    public static double Now {get{return Stopwatch.GetTimestamp()*(1000.0/Stopwatch.Frequency);}}
    public FrameTime(TimeSpan? stamp,double arrival){
        received=arrival;
        double t=stamp.GetValueOrDefault().TotalMilliseconds;
        source=t>0&&t<=arrival?t:0;
    }
    public static FrameTime Between(FrameTime a,FrameTime b,double phase){
        return new FrameTime{
            source=a.source>0&&b.source>=a.source?a.source+(b.source-a.source)*phase:0,
            received=a.received+(b.received-a.received)*phase
        };
    }
}

sealed class Latency {
    // At most one second of samples plus five one-second medians.
    readonly double[] total=new double[512],local=new double[512],start=new double[5];
    int count,good,seconds,high;
    double since,baseline,peak;
    public string Text {get;private set;}
    public bool Warning {get{return high>=3;}}
    public Latency(){Reset();}
    public void Pause(){
        count=good=high=0;since=0;
        Text="Video latency   ·   Waiting for frames…";
    }
    public void Reset(){Pause();seconds=0;baseline=peak=0;}
    static double Median(double[] values,int n){
        Array.Sort(values,0,n);
        return (values[(n-1)/2]+values[n/2])*.5;
    }
    public void Sample(double now,FrameTime frame){
        if(frame.received<=0||frame.received>now){Pause();return;}
        if(since==0||now-since>1500){since=now;count=good=0;high=0;}
        if(count<local.Length){
            local[count++]=now-frame.received;
            if(frame.source>0&&frame.source<=frame.received)total[good++]=now-frame.source;
        }
        if(now-since<1000)return;
        double inside=Median(local,count);
        if(good==0||good*2<count){
            high=0;
            Text=string.Format("In player  {0:0} ms   ·   No capture timestamp",inside);
        }else{
            double age=Median(total,good);
            if(seconds<7){
                if(seconds>=2)start[seconds-2]=age;
                if(++seconds==7){baseline=Median(start,start.Length);peak=start[start.Length-1];}
            }
            string comparison;
            if(seconds<7)comparison="Baseline sample  "+seconds+" / 7";
            else{
                peak=Math.Max(peak,age);
                double delta=Math.Round(age)-Math.Round(baseline);
                high=delta>=33?Math.Min(high+1,3):0;
                comparison=string.Format("Baseline  {0:0} ms   ·   Change  {1:+0;-0;0} ms   ·   Max  {2:0} ms",Math.Round(baseline),delta,peak);
            }
            Text=string.Format("Video latency  ≈ {0:0} ms   |   {1}   |   In player  {2:0} ms",Math.Round(age),comparison,inside);
        }
        since=now;count=good=0;
    }
}
