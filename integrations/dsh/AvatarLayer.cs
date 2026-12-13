using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed class AvatarLayer : IDisposable {
    const int W=384, H=512, Size=W*H*4;
    readonly Actor fallback;
    readonly TextBlock caption;
    readonly Image image;
    readonly string script, python;
    readonly MenuItem[] options=new MenuItem[5];
    readonly string[] roles={"auto","gemini","gpt","deepseek","custom"};
    readonly string[] labels={"跟随 Agent","双子星","GPT","DeepSeek","本地 Live2D"};
    readonly byte[] frame=new byte[Size];
    readonly WriteableBitmap pixels=new WriteableBitmap(W,H,96,96,PixelFormats.Pbgra32,null);
    MemoryMappedFile map;
    MemoryMappedViewAccessor memory;
    Process worker;
    string reported="gemini",selected="auto",running;
    int sequence;
    DateTime updated;
    readonly string defaultName;
    public string Displayed { get { return Ready?"live2d:"+running:defaultName; } }
    public AvatarLayer(Grid grid, Actor actor,TextBlock title,ContextMenu menu,string name){
        defaultName=labels[1]=name;
        fallback=actor;caption=title;
        script=Environment.GetEnvironmentVariable("GB_CUBISM_SCRIPT");
        python=Environment.GetEnvironmentVariable("GB_CUBISM_PYTHON");
        image=new Image{Source=pixels,VerticalAlignment=VerticalAlignment.Bottom,Stretch=Stretch.Fill,
            Visibility=Visibility.Hidden,RenderTransformOrigin=new Point(.5,.5),RenderTransform=new ScaleTransform(1,-1)};
        grid.Children.Insert(1,image);
        for(int i=0;i<roles.Length;i++){
            var role=roles[i];
            var item=options[i]=new MenuItem{Header=labels[i],IsCheckable=true};
            item.Click+=(s,e)=>Select(role);
            menu.Items.Add(item);
        }
        var choose=new MenuItem{Header="载入本地模型…"};
        choose.Click+=(s,e)=>{
            var pick=new Microsoft.Win32.OpenFileDialog{Title="选择可信的 Live2D 模型",Filter="Live2D 模型|*.model3.json"};
            if(pick.ShowDialog()!=true)return;
            Environment.SetEnvironmentVariable("GB_MODEL_CUSTOM",pick.FileName);
            if(running=="custom")Dispose();
            Select("custom");
        };
        menu.Items.Add(choose);
        menu.Items.Add(new Separator());
        selected=Environment.GetEnvironmentVariable("GB_AVATAR")??"auto";
        Report(Environment.GetEnvironmentVariable("GB_AGENT_ROLE"));
        Select(selected);
    }
    // A host update changes only the automatic choice. Preserve a manual avatar.
    public void ReportModel(ModelInfo model){
        if(model!=null)Report(model.family);
    }
    public void Report(string role){
        reported=Array.IndexOf(roles,role)>0?role:"gemini";
        options[0].Header="跟随 Agent  ·  "+labels[Array.IndexOf(roles,reported)];
        if(selected=="auto" && running!=reported)Select("auto");
    }
    public void Select(string choice){
        selected=Array.IndexOf(roles,choice)<0?"auto":choice;
        for(int i=0;i<roles.Length;i++)options[i].IsChecked=roles[i]==selected;
        string role=selected=="auto"?reported:selected;
        if(role==running)return;
        options[0].Header="跟随 Agent  ·  "+labels[Array.IndexOf(roles,reported)];
        Dispose();
        running=role;
        caption.Text="✦  "+defaultName;
        if(role=="gemini")return;
        if(String.IsNullOrEmpty(Environment.GetEnvironmentVariable("GB_MODEL_"+role.ToUpperInvariant()))){
            options[0].Header="未配置模型 · 使用"+defaultName;
            if(role=="custom")fallback.Set(new Cue{source="ERROR",expression="confused"});
            return;
        }
        try{
            string tag="GBPet"+Guid.NewGuid().ToString("N");
            map=MemoryMappedFile.CreateNew(tag,Size+8);
            memory=map.CreateViewAccessor();
            var info=new ProcessStartInfo(python,"\""+script+"\" "+role+" "+tag){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(script)
            };
            info.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
            info.EnvironmentVariables["PYTHONUTF8"]="1";
            worker=Process.Start(info);
            worker.BeginOutputReadLine();worker.BeginErrorReadLine();
            sequence=0;updated=DateTime.UtcNow;
            Send(fallback.current);
        }catch(Exception){Failed();}
    }
    void Failed(){
        Dispose();
        caption.Text="✦  "+defaultName;
        fallback.Set(new Cue{source="ERROR",expression="confused"});
        options[0].Header="模型未载入 · 检查运行库和素材";
        var window=Window.GetWindow(fallback) as DesktopPet;
        if(window!=null)window.Notice("模型未载入，已使用"+defaultName+"。请检查运行库和素材。");
    }
    public void Send(Cue c){
        if(worker==null)return;
        try{
            var line=new JavaScriptSerializer().Serialize(c);
            worker.StandardInput.WriteLine(System.Text.RegularExpressions.Regex.Replace(
                line,@"[^\x00-\x7f]",x=>"\\u"+((int)x.Value[0]).ToString("x4")));
            worker.StandardInput.Flush();
        }catch(Exception){Failed();}
    }
    public void Tick(){
        if(worker==null)return;
        if(worker.HasExited || (DateTime.UtcNow-updated).TotalSeconds>12){Failed();return;}
        int next=memory.ReadInt32(0);
        if((next&1)!=0 || next==sequence)return;
        memory.ReadArray<byte>(8,frame,0,Size);
        if(memory.ReadInt32(0)!=next)return;
        pixels.WritePixels(new Int32Rect(0,0,W,H),frame,W*4,0);
        image.Height=fallback.Height;image.Width=fallback.Height*.75;image.Margin=fallback.Margin;
        image.Visibility=Visibility.Visible;fallback.Visibility=Visibility.Hidden;
        caption.Text="✦  "+labels[Array.IndexOf(roles,running)];
        sequence=next;updated=DateTime.UtcNow;
    }
    public bool Ready {get{return sequence!=0 && worker!=null;}}
    public void Dispose(){
        if(worker!=null){
            var old=worker;worker=null;
            try{old.StandardInput.Close();}catch(Exception){}
            System.Threading.ThreadPool.QueueUserWorkItem(_=>{
                try{if(!old.WaitForExit(3000))old.Kill();}catch(Exception){}finally{old.Dispose();}
            });
        }
        if(memory!=null){memory.Dispose();memory=null;}
        if(map!=null){map.Dispose();map=null;}
        image.Visibility=Visibility.Hidden;fallback.Visibility=Visibility.Visible;running=null;
    }
}
