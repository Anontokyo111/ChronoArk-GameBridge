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
  Assert(w.AllowsTransparency && ((SolidColorBrush)w.Background).Color.A==0);
  Assert(Get<Border>("panel").Visibility==Visibility.Hidden);
  w.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0){RoutedEvent=UIElement.MouseEnterEvent});
  Assert(Get<Border>("panel").Visibility==Visibility.Visible);
  typeof(DesktopPet).GetField("hover",flags).SetValue(w,false);
  w.Show();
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
