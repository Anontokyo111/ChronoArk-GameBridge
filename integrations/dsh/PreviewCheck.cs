using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
// Exercise the real controls in an isolated WPF window without a game or a DSH account.
partial class Preview {
 static BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
 static DesktopPet w;
 static T Get<T>(string name){return (T)typeof(DesktopPet).GetField(name,flags).GetValue(w);}
 static void Send(Cue c){typeof(DesktopPet).GetMethod("Receive",flags).Invoke(w,new object[]{c});}
 static void Click(string n){var b=Get<Button>(n);if(!b.IsEnabled)throw new Exception(n);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
 static void Assert(bool ok){if(!ok)throw new Exception("UI assertion");}
 static void Capture(string name){
  Get<Actor>("actor").InvalidateVisual();w.UpdateLayout();var b=new RenderTargetBitmap((int)w.ActualWidth,(int)w.ActualHeight,96,96,PixelFormats.Pbgra32);
  b.Render(w);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(b));using(var f=File.Create(name+".png"))enc.Save(f);
 }
 [STAThread] static void Main(){
  var phrase=new Cue{speech="嗯，等一下。"};
  phrase.Prepare();
  Assert(phrase.Mouth(.1)>.4 && phrase.Mouth(.3)==0 && phrase.Mouth(5)==0);
  var longPhrase=new Cue{speech=new string('嗯',32)};
  longPhrase.Prepare();
  Assert(longPhrase.duration>longPhrase.lips.Length/30.0+1);
  var app=new Application();
  w=(DesktopPet)Activator.CreateInstance(typeof(DesktopPet),flags,null,new object[]{""},null);
#if CHECK_ICON
  Assert(w.Icon!=null && Get<Window>("dialog").Icon==w.Icon && Get<Window>("help").Icon==w.Icon);
#endif
  Assert(w.AllowsTransparency && ((SolidColorBrush)w.Background).Color.A==0);
  Assert(Get<Border>("panel").Visibility==Visibility.Hidden);
  w.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0){RoutedEvent=UIElement.MouseEnterEvent});
  Assert(Get<Border>("panel").Visibility==Visibility.Visible);
  typeof(DesktopPet).GetField("hover",flags).SetValue(w,false);
  w.Show();
  foreach(var name in new[]{"Codex","Antigravity","MCP"}){
   Send(new Cue{source="HOST",host=new HostInfo{id=name.ToLowerInvariant(),displayName=name},
        model=new ModelInfo{family="gemini"},capabilities=new Capabilities{takeover=true,resolveUnknown=true}});
   Send(new Cue{source="PILOT",mode="unbound"});
   Assert(Get<TextBlock>("state").Text=="等待 "+name+" 观察游戏");
   Send(new Cue{source="PILOT",mode="human",slot="Save3"});
   Assert(Get<Button>("pilot").IsEnabled && Get<Button>("submit").Visibility==Visibility.Collapsed);
   Assert(Get<TextBlock>("hint").Text=="请回到当前会话继续对话");
   Assert(!Get<Button>("submit").Content.ToString().Contains("DSH"));
  }
  Send(new Cue{source="HOST",host=new HostInfo{displayName="Codex"},
       capabilities=new Capabilities{chat=true,takeover=true,resolveUnknown=true}});
  Send(new Cue{source="PILOT",mode="agent"});
  Click("ask");
  Assert(Get<TextBox>("input").Visibility==Visibility.Visible && !Get<Button>("submit").IsEnabled);
  Send(new Cue{source="PILOT",mode="human"});
  Get<TextBox>("input").Text="为何换牌？";Click("submit");
  Send(new Cue{source="DELIVERY",mode="ok",questionId=Get<string>("questionId")});
  Send(new Cue{source="AVATAR",speech="保留费用",motion="nod",expression="happy"});
  Assert(Get<Window>("dialog").IsVisible && Get<TextBlock>("history").Text.Contains("为何换牌？")
      && Get<TextBlock>("history").Text.Contains("保留费用") && Get<TextBlock>("speech").Text=="保留费用");
  Get<Window>("dialog").Hide();
  var step=new Cue{source="STEP",commandId="cmd",unknown=true,summary="Stage1_1 大地图 · 使用技能书",errorCode="TIMEOUT"};
  Send(step);
  Assert(Get<Window>("help").IsVisible && !Get<StackPanel>("decisions").IsEnabled);
  step.canResolve=true;Send(step);
  Assert(Get<StackPanel>("decisions").IsEnabled && Get<TextBlock>("detail").Text.Contains(step.summary));
  Assert(!Get<Button>("pilot").IsEnabled);
  Click("pause");Assert(!Get<Window>("help").IsVisible && !Get<Button>("pilot").IsEnabled);
  Click("reopen");
  foreach(Button b in Get<StackPanel>("decisions").Children){
   b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Assert(!b.IsEnabled);
   Send(new Cue{source="RESOLUTION_FAILED",commandId="cmd"});
   Assert(b.IsEnabled);
  }
  Send(new Cue{source="STEP"});
  Send(new Cue{source="HOST",host=new HostInfo{id="dsh",displayName="DSH"},
       capabilities=new Capabilities{ask=true,resume=true,takeover=true,resolveUnknown=true}});
  Assert(Get<Button>("submit").Content.ToString()=="发送到当前 DSH 会话");
  Send(new Cue{source="PILOT",mode="agent",slot="Save3"});
  Send(new Cue{source="AVATAR",speech="这回合我想先留一点法力，等你看完再出牌。",expression="happy",motion="wave"});
  Capture("bridge");
  Click("ask");
  Send(new Cue{source="PILOT",mode="draining"});
  Assert(Get<Border>("panel").Visibility==Visibility.Visible);
  var input=Get<TextBox>("input");input.Text="测试问题";
  Assert(!Get<Button>("submit").IsEnabled);
  Send(new Cue{source="PILOT",mode="human",slot="Save3"});
  Click("submit");Assert(!Get<Button>("pilot").IsEnabled);
  Send(new Cue{source="DELIVERY",mode="failed",questionId=Get<string>("questionId")});
  Assert(input.Text=="测试问题");
  Click("submit");
  Send(new Cue{source="DELIVERY",mode="ok",questionId="old"});
  Assert(input.Text=="测试问题");
  Send(new Cue{source="DELIVERY",mode="ok",questionId=Get<string>("questionId")});
  Assert(input.Text=="");
  Send(new Cue{source="AVATAR",expression="thinking",speech="莉安只剩 13/27 体力，我会优先照顾她。"});
  Capture("human");Click("pilot");
  Send(new Cue{source="PILOT",mode="agent",slot=""});
  Assert(Get<TextBlock>("state").Text.Contains("只读"));
  w.Close();Console.WriteLine("PASS");
 }
}
