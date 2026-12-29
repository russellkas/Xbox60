using System;
using System.Globalization;
class TestMeter {
    static double clock=1600000000;
    static Latency m=new Latency();
    static void Check(bool test){if(!test){Console.WriteLine("FAIL "+m.Text);Environment.Exit(1);}}
    static void Run(int seconds,int age,bool stamp=true){
        for(int i=0;i<seconds*60;i++){
            clock+=1000.0/60;
            m.Sample(clock,new FrameTime{source=stamp?clock-age:0,received=clock-age+17});
        }
    }
    static void Main(){
        System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        FrameTime a=new FrameTime{source=clock,received=clock+17};
        FrameTime b=new FrameTime{source=clock+48,received=clock+65};
        Check(FrameTime.Between(a,b,1.0/3).source==clock+16);
        Check(FrameTime.Between(a,b,.5).received==clock+41);
        Check(FrameTime.Between(a,default(FrameTime),.5).source==0);
        Run(8,61);Check(m.Text.Contains("Baseline  61"));
        Run(1,161);Run(3,61);Check(!m.Warning);
        Run(7200,61);Check(!m.Warning&&m.Text.Contains("Change  0 ms"));
        Console.WriteLine(m.Text);
        Run(5,161);Check(m.Warning&&m.Text.Contains("Change  +100 ms"));
        Console.WriteLine(m.Text);
        Run(3,61);Check(!m.Warning&&m.Text.Contains("Max  161"));
        m.Pause();Run(2,61,false);Check(m.Text.Contains("No capture timestamp"));
        Run(2,67);Check(m.Text.Contains("Change  +6 ms"));
        m.Reset();Run(9,115);Check(m.Text.Contains("Baseline  115")&&m.Text.Contains("Max  115"));
        Console.WriteLine("Latency checks passed.");
    }
}
