using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

public class Layer {
    public string name; public int x,y,w,h,px,py; public bool head;
    public BitmapSource texture;
}
public class Rig { public Layer[] layers; }
public class Pose { public double lift,squash,tilt,arm,ear,tail,eyes,mouth,dip,sway; }
public class Track { public string name; public Pose[] frames; }
public class Library { public int fps; public Track[] tracks; }
public class HostInfo { public string id,displayName; }
public class ModelInfo { public string family; }
public class Capabilities { public bool observe,express,takeover,ask,chat,resume,resolveUnknown; }
public class Cue {
    public HostInfo host;
    public ModelInfo model;
    public Capabilities capabilities;
    public string commandId,commandType,sceneLabel,actionLabel,summary,errorCode,errorMessage,note;
    public bool unknown,canResolve;
    public string session,mode,slot,cueId,questionId;
    // Text rhythm only. No audio, microphone or game events.
    public int[] lips=new int[0];
    public double duration=4;
    public void Prepare(){
        var samples=new List<int>();
        speech=speech??"";
        int n=0;
        var chars=System.Globalization.StringInfo.GetTextElementEnumerator(speech);
        while(chars.MoveNext()){
            char ch=chars.GetTextElement()[0];
            int pause="。！？…!?.；;".IndexOf(ch)>=0?10:"、，,:：".IndexOf(ch)>=0?6:Char.IsWhiteSpace(ch)?3:0;
            int count=pause>0?pause:ch<128?4:5+(n%3==0?1:0);
            int weight=65+(n*17)%31;
            for(int i=0;i<count;i++)
                samples.Add(pause>0?0:(int)(weight*Math.Sin(Math.PI*(i+.15)/count)));
            n++;
        }
        lips=samples.ToArray();
        duration=Math.Max(4,lips.Length/30.0+1.05);
    }
    public double Mouth(double age){
        double pos=Math.Max(0,age*30);
        int i=(int)pos;
        if(i>=lips.Length)return 0;
        double next=i+1<lips.Length?lips[i+1]:0;
        return (lips[i]+(next-lips[i])*(pos-i))*.01;
    }
    public string expression="idle", motion="idle", speech="", source="IDLE";
}
public sealed class Demeanor {
    public double gaze,up,smile,concern,curious,focus,bold,blink,breath,mouth;
    double previous=-1;
    public void Step(double t,double a,Cue cue){
        double dt=previous<0?.033:Math.Max(0,Math.Min(.25,t-previous));
        previous=t;
        double ease=1-Math.Exp(-dt*7);
        string e=cue.expression;
        smile+=((e=="happy" || cue.motion=="celebrate"?1:0)-smile)*ease;
        concern+=((e=="worried"?1:0)-concern)*ease;
        curious+=((e=="confused"?1:0)-curious)*ease;
        focus+=((e=="thinking"?1:0)-focus)*ease;
        bold+=((e=="confident"?1:0)-bold)*ease;
        double phase=t%13.7;
        double target=phase<3?-.31:phase<4.7?.13:phase<9?0:phase<11?-.17:.26;
        double direct=cue.speech.Length>0 && a<cue.lips.Length/30.0?.15:1;
        double follow=1-Math.Exp(-dt*13);
        gaze+=((target*direct+.32*focus-.12*concern)-gaze)*follow;
        up+=(.41*focus-.20*concern+.08*Math.Sin(.89*t)-up)*follow;
        double cycle=t%15.3;
        double distance=Math.Min(Math.Min(Math.Abs(cycle-2.2),Math.Abs(cycle-6.9)),
                                 Math.Min(Math.Abs(cycle-7.24),Math.Abs(cycle-11.65)));
        blink=Math.Min(1,distance*9);
        breath=Math.Sin(2.17*t+.23*Math.Sin(.68*t));
        mouth+=(cue.Mouth(a)-mouth)*(1-Math.Exp(-dt*36));
    }
}
public class Actor : FrameworkElement {
    readonly Demeanor pose=new Demeanor();
    readonly Rig rig;
    readonly Library library;
    readonly BitmapSource[,] lips=new BitmapSource[7,17];
    readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
    readonly string[] faces={"idle","thinking","confident","confused","worried","happy"};
    readonly Pen eye=new Pen(new SolidColorBrush(Color.FromRgb(82,37,57)),10);
    public Cue current=new Cue();
    public double start,lean,jaw;
    public double Age { get {return clock.Elapsed.TotalSeconds-start;} }
    public void Set(Cue cue){cue.Prepare();current=cue;start=clock.Elapsed.TotalSeconds;}
    public Actor(string folder){
        if(String.IsNullOrEmpty(folder))return;
        var json=new JavaScriptSerializer();
        rig=json.Deserialize<Rig>(File.ReadAllText(Path.Combine(folder,"rig.json")));
        library=json.Deserialize<Library>(File.ReadAllText(Path.Combine(folder,"motions.json")));
        foreach(var l in rig.layers) l.texture=Load(folder,l.name);
        var atlas=Load(folder,"LipPoses");
        for(int i=0;i<7;i++)for(int j=0;j<17;j++)
            lips[i,j]=new CroppedBitmap(atlas,new Int32Rect(104*j,80*i,104,80));
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
        eye.StartLineCap=eye.EndLineCap=PenLineCap.Round;eye.Freeze();
    }
    static BitmapImage Load(string root,string name){
        var b=new BitmapImage();
        b.BeginInit(); b.CacheOption=BitmapCacheOption.OnLoad;
        b.UriSource=new Uri(Path.Combine(root,name+".png"));b.EndInit();b.Freeze();return b;
    }
    protected override void OnRender(DrawingContext dc){
        double t=clock.Elapsed.TotalSeconds, a=Age;
        var e=current.expression; var m=current.motion;
        pose.Step(t,a,current);
        if(rig==null){ Beacon.Draw(dc,ActualWidth,ActualHeight,t,a,current,pose);return; }
        var p=new Pose();
        foreach(var tr in library.tracks)
            if(tr.name==m && a*library.fps<tr.frames.Length)p=tr.frames[(int)(a*library.fps)];
        double pulse=Math.Sin(Math.PI*Math.Min(1,a/1.8)), wave=m=="wave"?pulse:0;
        double z=-.055*pose.focus+.05*pose.curious-.04*pose.concern+.04*pose.gaze;
        z+=p.tilt+pulse*(m=="tilt"?-.05:m=="nod"?.04*Math.Sin(9*a):m=="shake"?.065*Math.Sin(14*a):0);
        lean+=(z-lean)*.35;
        jaw=current.lips.Length>0?pose.mouth:p.mouth;
        double blink=pose.blink;
        dc.PushTransform(new ScaleTransform(ActualWidth/1752,ActualHeight/2336));
        dc.PushTransform(new TranslateTransform(p.sway,-p.lift));
        dc.PushTransform(new ScaleTransform(1,1+.006*pose.breath-p.squash,876,2272));
        foreach(var l in rig.layers){
            var n=l.name; int side=n.EndsWith("L")?-1:1;
            double angle=0;
            if(n=="Tail")angle=.095*Math.Sin(2*t)+wave*.1*Math.Sin(9*a)+p.tail;
            if(n=="Hair")angle=.009*Math.Sin(2*t-.6);
            if(n.StartsWith("Ear"))angle=side*(.027*Math.Sin(4*t)+pulse*.09*Math.Sin(17*a)+(.12*pose.concern)+p.ear);
            if(n.StartsWith("Arm"))angle=-side*p.arm;
            if(n=="ArmR")angle-=wave*(.24+.09*Math.Sin(13*a));
            if(n.StartsWith("Brow"))angle=side*(.24*pose.concern-.19*pose.bold+.12*pose.focus);
            var mat=Matrix.Identity;
            bool closed=false;
            if(n.StartsWith("Eye")){
                double opening=Math.Min(blink,1-p.eyes);
                closed=opening<.16;
                if(!closed)mat.ScaleAt(opening>1?1.04:1,opening*(1-.28*pose.smile-.1*pose.concern)*(1-Math.Min(0,p.eyes)),l.px,l.py);
            }
            if(n.StartsWith("Brow"))mat.Translate(0,side*18*pose.curious-14*pose.smile);
            mat.RotateAt(angle*180/Math.PI,l.px,l.py);
            if(l.head){mat.RotateAt(lean*180/Math.PI,876,920);mat.Translate(0,p.dip);}
            dc.PushTransform(new MatrixTransform(mat));
            if(closed){
                var curve=new StreamGeometry();
                using(var g=curve.Open()){
                    g.BeginFigure(new Point(l.px-64,l.py+7),false,false);
                    g.QuadraticBezierTo(new Point(l.px,l.py+(e=="happy"?-40:39)),new Point(l.px+64,l.py+7),true,true);
                }
                dc.DrawGeometry(null,eye,curve);
            }else if(n=="Mouth"){
                int row=m=="surprise" && jaw>.12?6:Math.Max(0,Array.IndexOf(faces,e));
                dc.DrawImage(lips[row,Math.Max(0,Math.Min(16,(int)Math.Round(jaw*16)))],new Rect(l.px-52,l.py-19,104,80));
            }else dc.DrawImage(l.texture,new Rect(l.x,l.y,l.w,l.h));
            dc.Pop();
        }
        dc.Pop();dc.Pop();dc.Pop();
    }
}
