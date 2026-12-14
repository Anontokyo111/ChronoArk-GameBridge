using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Web.Script.Serialization;

public sealed class DesktopPet : Window {
    readonly StreamWriter output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
    readonly Grid grid=new Grid();
    readonly StackPanel body=new StackPanel();
    readonly Actor actor;
    readonly AvatarLayer avatar;
    readonly TextBlock title=Label("",12,"#385A74"),speech=Label("",15,"#112840"),
        state=Label("连接中",12,"#89E4D6"),hint=Label("",13,"#486077"),history=Label("",13,"#213F58");
    readonly Button ask=ButtonOf("提问","GameBridgeAsk"),pilot=ButtonOf("连接中","GameBridgePilot"),
        submit=ButtonOf("发送到当前会话","GameBridgeSubmit");
    readonly TextBox input=new TextBox{MaxLength=320,MinHeight=68,MaxHeight=145,TextWrapping=TextWrapping.Wrap,
        Padding=new Thickness(8),FontSize=14,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly Window dialog=new Window{Title="GameBridge · 随时提问",Width=338,ShowInTaskbar=false,
        Topmost=true,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize};
    readonly Border bubble,panel;
    string host="宿主";
    Capabilities caps=new Capabilities();
    readonly Window help=new Window{Title="GameBridge · 需要帮助",Width=385,Topmost=true,
        ShowActivated=false,ShowInTaskbar=false,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize};
    readonly TextBlock detail=Label("",15,"#213F58");
    readonly StackPanel decisions=new StackPanel();
    readonly Button reopen=ButtonOf("查看受阻步骤","GameBridgeHelp");
    readonly Button pause=ButtonOf("保持暂停","GameBridgePause");
    bool resolving;
    Cue failure;
    void SetupHelp(){
        var content=new StackPanel{Margin=new Thickness(16)};
        content.Children.Add(new ScrollViewer{Content=detail,MaxHeight=240,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        content.Children.Add(decisions);
        AddDecision("已生效/已处理，继续","HUMAN_CONFIRMED_APPLIED");
        AddDecision("未生效，继续","HUMAN_CONFIRMED_NOT_APPLIED");
        AddDecision("接受当前局面继续","HUMAN_ACCEPTED_CURRENT_STATE");
        pause.Click+=(s,e)=>help.Hide();
        content.Children.Add(pause);
        help.Content=content;
        help.Closing+=(s,e)=>{if(!quitting){e.Cancel=true;help.Hide();}};
        reopen.Visibility=Visibility.Collapsed;
        reopen.Click+=(s,e)=>ShowHelp();
    }
    void AddDecision(string label,string resolution){
        var b=ButtonOf(label,resolution);
        b.Margin=new Thickness(0,5,0,5);
        b.Click+=(s,e)=>{
            if(!b.IsEnabled || failure==null || !failure.unknown || !failure.canResolve)return;
            resolving=true;decisions.IsEnabled=false;
            output.WriteLine(new JavaScriptSerializer().Serialize(new {action="resolve",
                commandId=failure.commandId,resolution=resolution}));
        };
        decisions.Children.Add(b);
    }
    void ShowHelp(){
        if(failure==null)return;
        if(help.Owner==null)help.Owner=this;
        var r=SystemParameters.WorkArea;
        help.Left=Math.Max(r.Left,Math.Min(r.Right-help.Width,Left>r.Left+help.Width?Left-help.Width-10:Left+Width+10));
        help.Top=Math.Max(r.Top,Math.Min(r.Bottom-475,Top));
        help.Show();
    }
    void Step(Cue c){
        bool changed=failure==null || failure.commandId!=c.commandId || failure.unknown!=c.unknown;
        if(changed)resolving=false;
        failure=String.IsNullOrEmpty(c.commandId)?null:c;
        reopen.Visibility=failure==null?Visibility.Collapsed:Visibility.Visible;
        if(failure==null){help.Hide();Refresh();return;}
        detail.Text=(c.summary??(c.sceneLabel+" · "+c.actionLabel))+"\n"+c.commandType+
            "\ncommandId  "+c.commandId+"\n"+(c.unknown?"结果未知 · 禁止重试\n":"")+
            c.errorCode+"  "+c.errorMessage+(String.IsNullOrEmpty(c.note)?"":"\nAgent  "+c.note)+
            (c.unknown?"\n请核实后选择。确认只解除此锁，不交还控制权。":"")+"\n";
        pause.Content=c.unknown?"保持暂停":"关闭";
        decisions.Visibility=c.unknown?Visibility.Visible:Visibility.Collapsed;
        Refresh();
        if(changed)ShowHelp();
    }
    bool pinned,hover;
    readonly DispatcherTimer hideControls=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1.25)};
    void ShowControls(){
        panel.Visibility=failure!=null || compact || pinned || hover || mode=="human" || mode=="draining" || pending!="" || waiting
            ? Visibility.Visible : Visibility.Hidden;
    }
    readonly DispatcherTimer timer=new DispatcherTimer();
    readonly System.Collections.Generic.Queue<string> lines=new System.Collections.Generic.Queue<string>();
    bool quitting,quiet,waiting,compact;
    string questionId;
    string mode="offline",slot="",pending="",draft="";
    DateTime until;
    static Brush Ink(string hex){return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));}
    static TextBlock Label(string text,double size,string ink){
        return new TextBlock{Text=text,FontSize=size,Foreground=Ink(ink),TextWrapping=TextWrapping.Wrap};
    }
    static Button ButtonOf(string name,string id){
        var b=new Button{Content=name,Cursor=Cursors.Hand,FontSize=13,Padding=new Thickness(7,5,7,5),
            Background=Ink("#CCF4EC"),Foreground=Ink("#102740"),BorderThickness=new Thickness(0)};
        AutomationProperties.SetAutomationId(b,id);return b;
    }
    static Border Card(UIElement child,string hex,int pad){
        return new Border{Child=child,CornerRadius=new CornerRadius(15),Background=Ink(hex),Padding=new Thickness(pad)};
    }
    void Emit(string action,string question=""){
        output.WriteLine(new JavaScriptSerializer().Serialize(new {action=action,question=question,questionId=questionId}));
    }
    void Refresh(){
        ShowControls();
        bool human=mode=="human",busy=mode=="draining",ready=(human||mode=="agent") && pending=="";
        state.Text=pending!=""?"正在确认控制权…":busy?"等待当前动作结束":mode=="offline"?"连接中断":
            mode=="unbound"?"等待 "+host+" 观察游戏":human?"你已接管 · 游戏未暂停":
            failure!=null && failure.unknown?"结果未知 · 等待玩家核实":slot==""?"只读 · F8 查看授权":slot+"  ·  Agent 可操作";
        pilot.Content=human?(!caps.resume || slot==""?"结束接管":"交还并继续"):"我要接管";
        pilot.IsEnabled=caps.takeover && ready && !waiting && !(human && failure!=null && failure.unknown);
        decisions.IsEnabled=!resolving && caps.resolveUnknown && failure!=null && failure.canResolve && mode!="offline";
        ask.Content=caps.ask?"提问":"对话";
        bool conversation=caps.ask || caps.chat;
        input.Visibility=submit.Visibility=conversation?Visibility.Visible:Visibility.Collapsed;
        submit.Content="发送到当前 "+host+" 会话";
        ask.IsEnabled=ready;input.IsReadOnly=waiting;
        submit.IsEnabled=conversation && human && ready && !waiting && input.Text.Trim().Length>0;
        hint.Text=!conversation?"请回到当前会话继续对话":waiting?"正在发给当前会话…":human?"可以继续提问。关闭此窗口会保留接管。":
            busy?"等待当前动作完成，游戏不会暂停。":"请等待游戏确认接管。";
    }
    void Switch(){
        if(!pilot.IsEnabled)return;
        pending=mode=="human"?"handback":"take";
        until=DateTime.UtcNow.AddSeconds(5);
        if(pending=="handback")dialog.Hide();
        Refresh();Emit(pending);
    }
    void Remember(string text){
        lines.Enqueue(text);while(lines.Count>5)lines.Dequeue();
        history.Text=String.Join("\n\n",lines.ToArray());
    }
    void Ask(){
        if(!ask.IsEnabled)return;
        if((caps.ask || caps.chat) && mode=="agent")Switch();
        if(dialog.Owner==null)dialog.Owner=this;
        var r=SystemParameters.WorkArea;
        dialog.Left=Math.Max(r.Left,Math.Min(r.Right-dialog.Width,Left>r.Left+dialog.Width?Left-dialog.Width-10:Left+Width+10));
        dialog.Top=Math.Max(r.Top,Math.Min(r.Bottom-470,Top+20));
        dialog.Show();dialog.Activate();input.Focus();
    }
    public void Notice(string message){
        Receive(new Cue{source="NOTICE",speech=message,expression="confused"});
    }
    void Receive(Cue c){
        if(c.source=="HOST"){
            host=c.host==null || String.IsNullOrWhiteSpace(c.host.displayName)?"宿主":c.host.displayName;
            caps=c.capabilities??new Capabilities();
            avatar.ReportModel(c.model);
            Refresh();return;
        }
        if(c.source=="RESOLUTION_FAILED"){
            if(failure!=null && failure.commandId==c.commandId){
                resolving=false;
                Refresh();Notice("未解锁，请核对授权、存档和原始回执。");
            }
            return;
        }
        if(c.source=="STEP"){Step(c);return;}
        if(c.source=="IDENTITY"){avatar.Report(c.mode);return;}
        if(c.source=="PILOT"){
            mode=c.mode;slot=c.slot??"";
            if((pending=="take" && (mode=="human"||mode=="draining"))||
               (pending=="handback" && mode=="agent"))pending="";
            Refresh();return;
        }
        if(c.source=="DELIVERY"){
            if(!waiting || c.questionId!=questionId)return;
            waiting=false;
            if(c.mode=="ok"){
                Remember("你   "+draft);input.Clear();if(caps.ask)dialog.Hide();
            }
            Refresh();
            if(c.mode=="ok" && caps.chat)hint.Text="已发送，等待 "+host+" 读取并回复。接管会保留到你交还。";
            if(c.mode!="ok")hint.Text="发送未确认，问题已保留。请检查 "+host+"。";
            return;
        }
        actor.Set(c);if(c.source!="NOTICE")avatar.Send(c);
        if(c.source=="AVATAR" && !String.IsNullOrWhiteSpace(c.speech))Remember("Agent   "+c.speech);
        if(c.source=="NOTICE" && !String.IsNullOrWhiteSpace(c.speech))Remember("提示   "+c.speech);
        speech.Text=caps.chat && c.speech!=null && c.speech.Length>48?c.speech.Substring(0,Char.IsHighSurrogate(c.speech[39])?39:40)+"…":c.speech;
        bubble.Visibility=(quiet && c.source!="NOTICE") || String.IsNullOrEmpty(c.speech)?Visibility.Hidden:Visibility.Visible;
    }
    void SizePet(double width){
        Width=width;actor.Height=compact?0:width*(actorIsBeacon?1:4.0/3);
        Height=actor.Height+222;
        bubble.Margin=new Thickness(3,0,3,actor.Height+88);
    }
    readonly bool actorIsBeacon;
    void SetIcons(){
        try{
            using(var stream=typeof(DesktopPet).Assembly.GetManifestResourceStream("pet.ico")){
                if(stream==null)return;
                var icon=System.Windows.Media.Imaging.BitmapFrame.Create(stream,
                    System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                icon.Freeze();
                Icon=dialog.Icon=help.Icon=icon;
            }
        }catch(Exception){ /* Optional artwork must never block takeover controls. */ }
    }
    DesktopPet(string folder){
        SetIcons();
        Title="GameBridge · Companion";WindowStyle=WindowStyle.None;AllowsTransparency=true;
        Background=Brushes.Transparent;Topmost=true;ResizeMode=ResizeMode.NoResize;ShowActivated=false;ShowInTaskbar=true;
        FontFamily=new FontFamily("Microsoft YaHei UI");
        try{actor=new Actor(folder);actorIsBeacon=String.IsNullOrEmpty(folder);}
        catch(Exception){actor=new Actor("");actorIsBeacon=true;}
        actor.VerticalAlignment=VerticalAlignment.Bottom;actor.Margin=new Thickness(0,0,0,88);
        grid.Children.Add(actor);Content=grid;
        var words=new StackPanel();words.Children.Add(title);words.Children.Add(speech);
        title.FontWeight=FontWeights.Bold;title.Margin=new Thickness(0,0,0,4);
        bubble=Card(words,"#FAF7FCFF",12);bubble.Visibility=Visibility.Hidden;
        bubble.VerticalAlignment=VerticalAlignment.Bottom;grid.Children.Add(bubble);
        var dock=new StackPanel();
        state.HorizontalAlignment=HorizontalAlignment.Center;state.Margin=new Thickness(0,0,0,8);
        AutomationProperties.SetAutomationId(state,"GameBridgeStatus");
        dock.Children.Add(state);
        var buttons=new DockPanel();
        ask.Width=64;ask.Background=Ink("#FFE2A8");ask.Margin=new Thickness(6,0,0,0);
        DockPanel.SetDock(ask,Dock.Right);buttons.Children.Add(ask);buttons.Children.Add(pilot);
        dock.Children.Add(buttons);
        SetupHelp();dock.Children.Add(reopen);
        panel=Card(dock,"#F311263E",10);
        panel.VerticalAlignment=VerticalAlignment.Bottom;grid.Children.Add(panel);
        AutomationProperties.SetAutomationId(input,"GameBridgeQuestion");
        history.Margin=new Thickness(0,0,0,10);
        var scroll=new ScrollViewer{Content=history,MaxHeight=145,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        scroll.ScrollChanged+=(s,e)=>{if(e.ExtentHeightChange>0)scroll.ScrollToEnd();};
        hint.Margin=new Thickness(0,0,0,10);submit.Margin=new Thickness(0,10,0,0);submit.IsDefault=true;
        body.Margin=new Thickness(16);body.Children.Add(scroll);body.Children.Add(hint);body.Children.Add(input);body.Children.Add(submit);
        dialog.Content=body;dialog.Background=Ink("#F7FBFE");
        dialog.Closing+=(s,e)=>{if(!quitting){e.Cancel=true;dialog.Hide();}};
        dialog.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape)dialog.Hide();};
        input.TextChanged+=(s,e)=>Refresh();
        submit.Click+=(s,e)=>{
            if(!submit.IsEnabled)return;
            questionId=Guid.NewGuid().ToString("N");waiting=true;until=DateTime.UtcNow.AddSeconds(30);draft=input.Text.Trim();Refresh();Emit("question",draft);
        };
        pilot.Click+=(s,e)=>Switch();ask.Click+=(s,e)=>Ask();
        MouseLeftButtonDown+=(s,e)=>{if(e.ClickCount==2)Ask();else DragMove();};
        var menu=new ContextMenu();ContextMenu=menu;
        avatar=new AvatarLayer(grid,actor,title,menu,actorIsBeacon?"小桥":"双子星");
        var pin=new MenuItem{Header="始终显示控制栏",IsCheckable=true};
        pin.Click+=(s,e)=>{pinned=pin.IsChecked;ShowControls();};menu.Items.Add(pin);
        // Allow travel across transparent pixels between the character and buttons.
        MouseEnter+=(s,e)=>{hideControls.Stop();hover=true;ShowControls();};
        MouseLeave+=(s,e)=>hideControls.Start();
        hideControls.Tick+=(s,e)=>{hideControls.Stop();hover=IsMouseOver;ShowControls();};
        var mute=new MenuItem{Header="只看动作",IsCheckable=true};
        mute.Click+=(s,e)=>{quiet=mute.IsChecked;bubble.Visibility=Visibility.Hidden;};menu.Items.Add(mute);
        var mini=new MenuItem{Header="收起形象",IsCheckable=true};
        mini.Click+=(s,e)=>{double bottom=Top+Height;compact=mini.IsChecked;ShowControls();SizePet(Width);Top=Math.Max(0,bottom-Height);};
        menu.Items.Add(mini);
        foreach(int w in new[]{208,248,308}){
            var item=new MenuItem{Header="尺寸  "+w};
            item.Click+=(s,e)=>{double bottom=Top+Height;SizePet(w);Top=Math.Max(0,bottom-Height);};menu.Items.Add(item);
        }
        var exit=new MenuItem{Header="退出桌宠"};exit.Click+=(s,e)=>Close();menu.Items.Add(exit);
        SizePet(248);Refresh();
        Left=SystemParameters.WorkArea.Right-Width-22;Top=Math.Max(0,SystemParameters.WorkArea.Bottom-Height-16);
        timer.Interval=TimeSpan.FromMilliseconds(34);
        timer.Tick+=(s,e)=>{
            if(waiting && DateTime.UtcNow>=until)Receive(new Cue{source="DELIVERY",mode="failed",questionId=questionId});
            if(pending!="" && DateTime.UtcNow>=until){pending="";Refresh();}
            if(actor.current.source!="IDLE" && actor.Age>actor.current.duration)Receive(new Cue());
            avatar.Tick();
            if(!compact && actor.Visibility==Visibility.Visible)actor.InvalidateVisual();
        };
        timer.Start();Closed+=(s,e)=>{quitting=true;hideControls.Stop();timer.Stop();avatar.Dispose();help.Close();dialog.Close();};
    }
    void Listen(){
        var json=new JavaScriptSerializer();
        using(var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8)){
            string line;
            while((line=input.ReadLine())!=null){
                var c=json.Deserialize<Cue>(line);
                Dispatcher.Invoke(new Action(()=>{
                    Receive(c);
                    if(!String.IsNullOrEmpty(c.cueId))output.WriteLine(json.Serialize(new {ack=c.cueId,displayed=avatar.Displayed}));
                }));
            }
        }
        Dispatcher.BeginInvoke(new Action(Close));
    }
    [STAThread] public static void Main(string[] args){
        var app=new Application();
        var pet=new DesktopPet(args.Length==0?"":args[0]);
        pet.Loaded+=(s,e)=>new Thread(pet.Listen){IsBackground=true}.Start();
        app.Run(pet);
    }
}
