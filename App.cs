using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using P=System.IntPtr;

static class Program {
    [DllImport("user32")] static extern bool SetProcessDpiAwarenessContext(P c);
    [STAThread] public static void Main(string[] args){
        SetProcessDpiAwarenessContext((P)(-4));
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Home());
    }
}

class Home:Form {
    readonly Color bg=Color.FromArgb(15,20,28),muted=Color.FromArgb(167,181,198),
        bright=Color.FromArgb(96,238,178),panel=Color.FromArgb(29,38,51);
    Label status,hint;
    Button play,choice,quality;
    P current;
    int mode=1,crop=0;
    bool low=true,overlay=true,full=true,smoothing=true,panOnly=false,guard=true,contours=true,timed=true;
    bool direct=true,cardFound=false,cardChecked=false,cardSound=true;
    bool potLow=false,usbLow=true;
    Button usbButton,potButton,soundButton;
    int probes;
    System.Windows.Forms.Timer refresh=new System.Windows.Forms.Timer();
    [DllImport("user32")] static extern bool IsIconic(P h);
    [DllImport("user32")] static extern bool IsWindowVisible(P h);
    [DllImport("user32")] static extern bool ShowWindow(P h,int cmd);
    public Home(){
        Text="Xbox60   /   USB + PotPlayer   /   3.2";Font=new Font("Segoe UI",10);
        AutoScaleMode=AutoScaleMode.None;BackColor=bg;ForeColor=Color.White;
        FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new Size(680,526);
        LabelAt("Xbox60",30,19,250,51,32,Color.White,true);
        LabelAt("VERSION 3.2     /     DIRECT3D 11",376,32,268,26,12,bright,true,true);
        LabelAt("VIDEO SOURCE",32,85,300,21,12,muted,true);
        usbButton=Btn("Direct USB",32,112,208,44,false,()=>SelectInput(true));
        potButton=Btn("PotPlayer window",249,112,193,44,false,()=>SelectInput(false));
        soundButton=Btn("",452,112,196,44,false,()=>{cardSound=!cardSound;Labels();});
        status=LabelAt("",32,171,615,30,18,Color.White,true);
        hint=LabelAt("",32,201,610,45,14,muted);
        LabelAt("MODE",33,260,255,21,12,muted,true);
        LabelAt("PROCESSING RESOLUTION",353,260,295,21,12,muted,true);
        choice=Btn("",32,286,295,45,false,()=>{mode=(mode+1)%3;Labels();});
        quality=Btn("",352,286,296,45,false,()=>{low=!low;Labels();});
        play=Btn("",32,357,390,56,true,StartVideo);
        Btn("Motion test",437,357,211,56,false,()=>Start(P.Zero,false));
        LabelAt("M   Mode     Q   Quality     A   Smoothing     B   Camera     H   Stats     L   Reset latency",32,434,620,22,14,Color.White);
        LabelAt("T   Timing     G   HUD guard     V   Edges     S   USB audio     F   Fullscreen     Esc   Back",32,461,630,23,14,muted);
        AcceptButton=play;Labels();Scan();
        Shown+=(s,e)=>ProbeCard();
        refresh.Interval=950;refresh.Tick+=(s,e)=>{if(Visible){Scan();if(direct&&++probes%3==0)ProbeCard();}};refresh.Start();
        using(Graphics g=CreateGraphics()){
            float factor=Math.Min(g.DpiX/96f,Math.Min((Screen.PrimaryScreen.WorkingArea.Height-75)/526f,(Screen.PrimaryScreen.WorkingArea.Width-30)/680f));
            if(Math.Abs(factor-1)>.01){
                Scale(new SizeF(factor,factor));
                foreach(Control c in Controls)c.Font=new Font(c.Font.FontFamily,c.Font.Size*factor,c.Font.Style,GraphicsUnit.Pixel);
            }
        }
        FormClosed+=(s,e)=>refresh.Dispose();
    }
    bool busy;
    async void ProbeCard(){
        if(busy)return;busy=true;
        try{cardFound=await UsbFeed.Find()!=null;}catch{cardFound=false;}
        busy=false;cardChecked=true;if(!IsDisposed&&Visible)Scan();
    }
    void SelectInput(bool usb){
        if(direct)usbLow=low;else potLow=low;
        direct=usb;low=direct?usbLow:potLow;
        Labels();Scan();if(usb)ProbeCard();
    }
    void Labels(){
        usbButton.ForeColor=direct?bright:Color.White;potButton.ForeColor=direct?Color.White:bright;
        usbButton.FlatAppearance.BorderColor=potButton.FlatAppearance.BorderColor=bright;
        usbButton.FlatAppearance.BorderSize=direct?1:0;potButton.FlatAppearance.BorderSize=direct?0:1;
        soundButton.Text=direct?(cardSound?"USB audio on":"USB audio off"):"PotPlayer audio";
        soundButton.Enabled=direct;
        choice.Text=new[]{"Auto","30 → 60 FPS","Original"}[mode]+"     ↻";
        quality.Text=(direct?(low?"720p   ·   Performance":"1080p   ·   Detail"):(low?"540p   ·   Performance":"720p   ·   Standard"))+"     ↻";
        quality.Enabled=mode!=2;
    }
    Label LabelAt(string text,int x,int y,int w,int h,int size,Color color,bool bold=false,bool right=false){
        var c=new Label{Text=text,Bounds=new Rectangle(x,y,w,h),ForeColor=color,TextAlign=right?ContentAlignment.MiddleRight:ContentAlignment.MiddleLeft,
            Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel)};
        Controls.Add(c);return c;
    }
    Button Btn(string name,int x,int y,int w,int h,bool main,Action fn){
        Button b=new Button{Text=name,Bounds=new Rectangle(x,y,w,h),BackColor=main?bright:panel,
            ForeColor=main?bg:Color.White,Font=new Font("Segoe UI",16,FontStyle.Bold,GraphicsUnit.Pixel),
            FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
        b.FlatAppearance.BorderSize=0;b.FlatAppearance.MouseOverBackColor=main?Color.FromArgb(153,255,209):Color.FromArgb(44,59,76);
        b.Click+=(s,e)=>fn();Controls.Add(b);return b;
    }
    void Scan(){
        P found=P.Zero;int count=0;
        foreach(string name in new[]{"PotPlayerMini64","PotPlayerMini","PotPlayer64","PotPlayer"}){
            foreach(var p in Process.GetProcessesByName(name))using(p){
                try{P hwnd=p.MainWindowHandle;if(hwnd!=P.Zero&&IsWindowVisible(hwnd)){
                    if(found==P.Zero||IsIconic(found))found=hwnd;count++;
                }}catch{}
            }
        }
        current=found;bool ok=found!=P.Zero;
        if(direct){
            status.ForeColor=cardFound?bright:Color.White;
            status.Text=!cardChecked?"Looking for a capture card…":cardFound?"●   USB3 .0 Video detected":"Connect a supported USB capture card";
            hint.Text=!cardFound?"Direct USB requires VID 345F / PID 2130. For other cards, try the PotPlayer window.":ok?
                "Stop capture and close PotPlayer first. Two players may compete for the same device.":
                mode==1?"For 30 FPS games. Try Original or Auto for menus and 60 FPS games.":mode==0?"Xbox60 checks for repeated frames and enables interpolation when needed.":"Display the captured frames without interpolation.";
            play.Text="Play via USB";play.Enabled=cardFound;return;
        }
        status.ForeColor=ok?bright:Color.White;
        status.Text=ok?"●   PotPlayer window detected":"Open the console feed in PotPlayer";
        hint.Text=ok?(count>1?"Close other PotPlayer windows and keep the console feed open.":"Check that the game is visible. Leave PotPlayer open behind Xbox60."):"Select your capture card in PotPlayer. Come back here once the game is visible.";
        play.Text=ok?"Play via PotPlayer":"Open PotPlayer";play.Enabled=count<=1;
    }
    void StartVideo(){
        Scan();if(!play.Enabled)return;
        if(direct){Start(P.Zero,true);return;}
        if(current!=P.Zero){if(IsIconic(current))ShowWindow(current,9);Start(current);return;}
        foreach(string root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)})
            foreach(string rel in new[]{@"DAUM\PotPlayer\PotPlayerMini64.exe",@"DAUM\PotPlayer\PotPlayerMini.exe"}){
                string f=Path.Combine(root,rel);if(File.Exists(f)){Process.Start(f);return;}
            }
        MessageBox.Show(this,"Start PotPlayer from the Start menu. Xbox60 will detect its window.","Xbox60");
    }
    void Start(P hwnd,bool usb=false){
        bool demo=!usb&&hwnd==P.Zero;
        var engine=new Engine{target=hwnd,usb=usb,sound=usb&&cardSound,mode=mode,light=demo?false:low,hud=overlay,crop=crop,aa=smoothing,panOnly=panOnly,guard=guard,contours=contours,timed=timed};
        var screen=Screen.FromControl(this);
        Hide();
        using(var view=new Player(engine,screen,full)){
            view.ShowDialog();full=view.full;
            mode=engine.mode;if(!demo)low=engine.light;if(usb)cardSound=engine.sound;
            overlay=engine.hud;crop=engine.crop;smoothing=engine.aa;panOnly=engine.panOnly;guard=engine.guard;contours=engine.contours;timed=engine.timed;
            Show();Activate();Labels();Scan();
            if(view.problem!=null)MessageBox.Show(this,view.problem,"Xbox60",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }
}

class Player:Form {
    readonly Engine engine;
    readonly Screen screen;
    bool done,hiddenPointer;
    public string problem;
    public bool full;
    public Player(Engine e,Screen scr,bool startFull){
        engine=e;screen=scr;Text="Xbox60   ·   Esc to return";full=startFull;
        StartPosition=FormStartPosition.Manual;BackColor=Color.Black;KeyPreview=true;MaximizeBox=false;
        LayoutWindow();
        DoubleClick+=(s,args)=>{full=!full;LayoutWindow();};
    }
    void LayoutWindow(){
        if(full){FormBorderStyle=FormBorderStyle.None;Bounds=screen.Bounds;}
        else{
            FormBorderStyle=FormBorderStyle.FixedSingle;
            var a=screen.WorkingArea;
            int w=Math.Min(1280,Math.Min(a.Width-60,(a.Height-100)*screen.Bounds.Width/screen.Bounds.Height));
            ClientSize=new Size(w,w*screen.Bounds.Height/screen.Bounds.Width);Location=new Point(a.Left+(a.Width-Width)/2,a.Top+(a.Height-Height)/2);
        }
        if(full!=hiddenPointer){if(full)Cursor.Hide();else Cursor.Show();hiddenPointer=full;}
    }
    protected override void OnPaintBackground(PaintEventArgs e){}
    protected override void OnShown(EventArgs e){
        base.OnShown(e);engine.window=Handle;
        engine.width=screen.Bounds.Width;engine.height=screen.Bounds.Height;
        engine.fail=message=>problem=message;
        Thread render=new Thread(()=>{
            engine.Run();
            if(IsHandleCreated)BeginInvoke(new Action(()=>{done=true;Close();}));
        });
        render.IsBackground=true;render.Name="Xbox60 Direct3D";render.Start();
    }
    protected override void OnKeyDown(KeyEventArgs e){
        switch(e.KeyCode){
            case Keys.Escape:Close();break;
            case Keys.M:engine.mode=(engine.mode+1)%3;engine.hud=true;break;
            case Keys.L:engine.resetLatency=true;engine.hud=true;break;
            case Keys.H:engine.hud=!engine.hud;break;
            case Keys.T:if(engine.usb&&engine.mode!=2){engine.timed=!engine.timed;engine.hud=true;}break;
            case Keys.V:if(engine.mode!=2&&!engine.panOnly){engine.contours=!engine.contours;engine.hud=true;}break;
            case Keys.G:if(engine.mode!=2){engine.guard=!engine.guard;engine.hud=true;}break;
            case Keys.S:if(engine.usb){engine.sound=!engine.sound;engine.hud=true;}break;
            case Keys.B:if(engine.mode!=2){engine.panOnly=!engine.panOnly;engine.hud=true;}break;
            case Keys.A:if(engine.mode!=2){engine.aa=!engine.aa;engine.hud=true;}break;
            case Keys.Q:engine.light=!engine.light;engine.hud=true;break;
            case Keys.C:if(!engine.usb){engine.crop=(engine.crop+1)%3;engine.hud=true;}break;
            case Keys.F:case Keys.F11:full=!full;LayoutWindow();break;
        }
        base.OnKeyDown(e);
    }
    protected override void OnFormClosing(FormClosingEventArgs e){
        if(!done){engine.stop=true;e.Cancel=true;}else if(hiddenPointer){Cursor.Show();hiddenPointer=false;}
        base.OnFormClosing(e);
    }
}
