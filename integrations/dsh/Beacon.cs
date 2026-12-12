using System;
using System.Windows;
using System.Windows.Media;

// An independent vector companion for installations without a model.
static class Beacon {
    static SolidColorBrush Brush(string hex){
        var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze();return b;
    }
    static readonly Brush navy=Brush("#10223C"),mint=Brush("#6BE3D1"),gold=Brush("#FFD384"),
        white=Brush("#F7FAFF"),shade=Brush("#B6CFDE"),pink=Brush("#FA9D99");
    static readonly Pen line=new Pen(navy,4), wire=new Pen(mint,4);
    public static void Draw(DrawingContext d,double w,double h,double t,double a,Cue c,Demeanor pose){
        double pulse=Math.Sin(Math.PI*Math.Min(1,a/1.8)), bob=4*pose.breath;
        double turn=c.motion=="tilt"?-13:c.motion=="shake"?9*Math.Sin(a*16):c.motion=="wave"?7:0;
        double dip=c.motion=="bow"?20:c.motion=="nod"?10*Math.Abs(Math.Sin(a*5)):c.motion=="celebrate"?-18*Math.Abs(Math.Sin(a*7)):c.motion=="surprise"?-12:0;
        d.PushTransform(new ScaleTransform(w/220,h/220));
        d.DrawEllipse(new SolidColorBrush(Color.FromArgb(50,7,18,41)),null,new Point(110,202),52+bob,6);
        d.PushTransform(new TranslateTransform(0,bob+dip*pulse));
        d.DrawRoundedRectangle(shade,line,new Rect(73,120,74,62),26,26);
        d.DrawRoundedRectangle(white,null,new Rect(78,125,64,47),20,20);
        d.DrawEllipse(navy,null,new Point(110,151),14,14);
        d.DrawEllipse(mint,null,new Point(110,151),7+Math.Sin(t*3),7+Math.Sin(t*3));
        for(int i=-1;i<=1;i+=2){
            double wave=c.motion=="wave" && i==1?pulse:0;
            d.PushTransform(new RotateTransform(-i*(27+wave*(103+22*Math.Sin(a*16))),110+i*39,137));
            d.DrawRoundedRectangle(white,line,new Rect(98+i*39,134,24,39),12,12); d.Pop();
        }
        d.PushTransform(new RotateTransform(turn*pulse+8*pose.curious-5*pose.focus+4*pose.gaze,110,118));
        d.DrawLine(line,new Point(110,60),new Point(119,29));
        d.DrawEllipse(gold,line,new Point(119,29),9,9);
        d.DrawRoundedRectangle(mint,line,new Rect(24,78,172,38),14,14);
        d.DrawRoundedRectangle(white,line,new Rect(35,47,150,90),40,40);
        d.DrawRoundedRectangle(navy,null,new Rect(45,61,130,66),30,30);
        double eye=pose.blink;
        for(int i=-1;i<=1;i+=2){
            double x=110+i*28+16*pose.gaze, y=91-11*pose.up;
            if(pose.smile>.5){
                d.DrawLine(wire,new Point(x-8,y+3),new Point(x,y-5*pose.smile));
                d.DrawLine(wire,new Point(x,y-5*pose.smile),new Point(x+8,y+3));
            }else d.DrawEllipse(c.expression=="worried"?gold:mint,null,new Point(x,y),6,1+10*eye*(1-.3*pose.bold-.6*pose.smile));
            d.DrawEllipse(pink,null,new Point(110+i*44,105),6,2.5);
        }
        d.DrawEllipse(white,null,new Point(110,108),5,2+6*pose.mouth);
        d.Pop();d.Pop();d.Pop();
    }
}
