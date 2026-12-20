using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Web.Script.Serialization;

// One instance per pipe. Only its background thread can serialize, write,
// flush or close the stream. The dispatcher never waits for a reader.
internal sealed class JsonPipe {
    readonly BlockingCollection<object> queue;
    readonly Func<StreamWriter> open;
    readonly bool ascii;
    volatile bool broken;
    long writing;

    public JsonPipe(int capacity,Func<StreamWriter> open,bool ascii=false){
        this.open=open;this.ascii=ascii;
        queue=new BlockingCollection<object>(capacity);
        new Thread(WriteLoop){IsBackground=true}.Start();
    }
    public bool Failed {
        get {
            long start=Interlocked.Read(ref writing);
            return broken || (start!=0 && Stopwatch.GetTimestamp()-start>3*Stopwatch.Frequency);
        }
    }
    public bool Post(object message){
        return !Failed && !queue.IsAddingCompleted && queue.TryAdd(message);
    }
    public void Stop(){queue.CompleteAdding();}
    void WriteLoop(){
        try{
            Interlocked.Exchange(ref writing,Stopwatch.GetTimestamp());
            var json=new JavaScriptSerializer();
            using(var writer=open()){
                Interlocked.Exchange(ref writing,0);
                foreach(var message in queue.GetConsumingEnumerable()){
                    Interlocked.Exchange(ref writing,Stopwatch.GetTimestamp());
                    string line=json.Serialize(message);
                    if(ascii)line=System.Text.RegularExpressions.Regex.Replace(
                        line,@"[^\x00-\x7f]",x=>"\\u"+((int)x.Value[0]).ToString("x4"));
                    writer.WriteLine(line);
                    writer.Flush();
                    Interlocked.Exchange(ref writing,0);
                }
            }
        }catch(Exception){broken=true;}
    }
}

public sealed class DesktopPet : Window {
    public sealed class PilotCue : Cue {
        public string generation,grantId,requestId;
    }
    public sealed class StepCue : Cue {
        public bool autoShow=true;
        public string resolutionHint,playerMessage,nextStep;
    }
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll")] static extern uint GetFileType(IntPtr handle);
    static StreamWriter OpenOutput(){
        // Framework Console streams can silently swallow a broken pipe.
        // Borrow the redirected stdout handle so disconnects surface as IO errors.
        IntPtr handle=GetStdHandle(-11); // STD_OUTPUT_HANDLE
        Stream stream=GetFileType(handle)==3 // FILE_TYPE_PIPE
            ? (Stream)new AnonymousPipeClientStream(PipeDirection.Out,new Microsoft.Win32.SafeHandles.SafePipeHandle(handle,false))
            : Console.OpenStandardOutput();
        return new StreamWriter(stream,new UTF8Encoding(false,true));
    }
    readonly JsonPipe output=new JsonPipe(64,OpenOutput);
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
    internal enum StepDisplay { Silent, Notice, Help }
    StepDisplay display;
    Cue failure;
    long cardVersion;
    void SetupHelp(){
        var content=new StackPanel{Margin=new Thickness(16)};
        content.Children.Add(new ScrollViewer{Content=detail,MaxHeight=240,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        content.Children.Add(decisions);
        pause.Click+=(s,e)=>help.Hide();
        content.Children.Add(pause);
        help.Content=content;
        help.Closing+=(s,e)=>{if(!quitting){e.Cancel=true;help.Hide();}};
        reopen.Visibility=Visibility.Collapsed;
        reopen.Click+=(s,e)=>ShowHelp();
    }
    void AddDecision(string label,string resolution,string commandId,long version){
        var b=ButtonOf(label,resolution);
        b.Margin=new Thickness(0,5,0,5);
        b.Click+=(s,e)=>{
            if(version!=cardVersion || !b.IsEnabled || !decisions.IsEnabled || resolving || quitting)return;
            resolving=true;decisions.IsEnabled=false;
            Publish(new {action="resolve",commandId=commandId,cardVersion=version,resolution=resolution});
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
    internal static StepDisplay DisplayFor(Cue c){
        if(c.unknown || c.errorCode=="OUTCOME_UNKNOWN" || c.errorCode=="RECONCILIATION_REQUIRED")
            return StepDisplay.Help;
        if(c.errorCode=="REWARD_PARTIAL_INVENTORY_FULL")return StepDisplay.Notice;
        var step=c as StepCue;
        if(c.errorCode=="HUMAN_CONTROL" || c.errorCode=="CANCELLED_BEFORE_SEND" || (step!=null && !step.autoShow))
            return StepDisplay.Silent;
        return StepDisplay.Help;
    }
    internal static string StepDetails(Cue c,bool resolveUnknown){
        var step=c as StepCue;
        string message=step==null?null:step.playerMessage;
        return (String.IsNullOrWhiteSpace(message)?"":message+"\n")+
            (c.unknown?"结果未知 · 禁止重试\n"+(c.canResolve && resolveUnknown?"请核实后选择。确认只解除此锁，不交还控制权。":
                step!=null && !String.IsNullOrEmpty(step.resolutionHint)?step.resolutionHint:
                "暂时无法人工确认。请保持暂停，在原会话核对回执，禁止重发。")+"\n":"")+
            (step==null || String.IsNullOrWhiteSpace(step.nextStep)?"":step.nextStep+"\n")+
            (c.summary??(c.sceneLabel+" · "+c.actionLabel))+"\n"+c.commandType+
            "\ncommandId  "+c.commandId+"\n"+c.errorCode+(c.errorMessage==message?"":"  "+c.errorMessage)+
            (String.IsNullOrEmpty(c.note)?"":"\nAgent  "+c.note);
    }
    void Step(Cue c){
        var next=DisplayFor(c);
        bool changed=failure==null || failure.commandId!=c.commandId || failure.unknown!=c.unknown || display!=next;
        display=next;
        // Invalidate detached controls even for A -> B -> A and same-id redraws.
        cardVersion++;
        decisions.Children.Clear();
        if(changed)resolving=false;
        failure=String.IsNullOrEmpty(c.commandId)?null:c;
        bool show=failure!=null && display==StepDisplay.Help;
        reopen.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        state.ToolTip=failure!=null && !show?StepDetails(c,caps.resolveUnknown):null;
        if(!show){help.Hide();Refresh();return;}
        detail.Text=StepDetails(c,caps.resolveUnknown);
        pause.Content=c.unknown?"保持暂停":"关闭";
        decisions.Visibility=c.unknown?Visibility.Visible:Visibility.Collapsed;
        if(c.unknown){
            AddDecision("已生效/已处理，继续","HUMAN_CONFIRMED_APPLIED",c.commandId,cardVersion);
            AddDecision("未生效，继续","HUMAN_CONFIRMED_NOT_APPLIED",c.commandId,cardVersion);
            AddDecision("接受当前局面继续","HUMAN_ACCEPTED_CURRENT_STATE",c.commandId,cardVersion);
        }
        Refresh();
        if(changed)ShowHelp();
    }
    bool pinned,hover;
    readonly DispatcherTimer hideControls=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1.25)};
    void ShowControls(){
        panel.Visibility=failure!=null || compact || pinned || hover || mode=="human" || mode=="draining" ||
            mode=="orphan" || mode=="mismatch" || mode=="readonly" || pending!="" || waiting
            ? Visibility.Visible : Visibility.Hidden;
    }
    readonly DispatcherTimer timer=new DispatcherTimer();
    readonly System.Collections.Generic.Queue<string> lines=new System.Collections.Generic.Queue<string>();
    bool quitting,quiet,waiting,queued,compact;
    string questionId,requestId,generation,grantId;
    bool uncertain;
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
    void Publish(object message){
        if(!quitting && !output.Post(message))RequestClose();
    }
    void Emit(string action,string question=""){
        if(action!="verify")requestId=Guid.NewGuid().ToString("N");
        Publish(new {action=action,question=question,questionId=questionId,
            requestId=requestId,generation=generation,slot=slot,grantId=grantId,
            confirmed=action=="recover",
            resumeRequested=action=="handback" && caps.resume && slot!="" && !String.IsNullOrEmpty(grantId),
            expiresAt=(long)(until-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalMilliseconds});
    }
    void Refresh(){
        ShowControls();
        var step=failure as StepCue;
        string message=step==null?null:step.playerMessage;
        bool human=mode=="human",busy=mode=="draining",ready=(human||mode=="agent") && pending=="";
        bool orphan=mode=="orphan";
        state.Text=mode=="mismatch"?"存档不符 · 已冻结，请切回原存档":mode=="readonly"?"只读 · 自动操作已锁定":
            uncertain?"控制权未知，正在核实…":pending!=""?"正在确认控制权…":busy?"等待当前动作结束":mode=="offline"?"连接中断":
            orphan?"其他会话已接管，请先确认原会话已退出":
            failure!=null && display==StepDisplay.Notice?(!String.IsNullOrWhiteSpace(message)?message:"背包满了，奖励只领取了一部分。"):
            failure!=null && display==StepDisplay.Silent?(!String.IsNullOrWhiteSpace(message)?message:(human?"你已接管 · ":"")+"本次操作未执行"):
            mode=="unbound"?"等待 "+host+" 观察游戏":human?"你已接管 · 游戏未暂停":
            failure!=null && failure.unknown?"结果未知 · 等待玩家核实":slot==""?"只读 · F8 查看授权":slot+"  ·  Agent 可操作";
        pilot.Content=orphan?"结束失效会话接管":human?(!caps.resume || slot=="" || String.IsNullOrEmpty(grantId)?"结束接管":"交还并续玩"):"我要接管";
        pilot.IsEnabled=caps.takeover && (ready || (orphan && pending=="")) && !waiting && !((human||orphan) && failure!=null && failure.unknown);
        decisions.IsEnabled=!resolving && caps.resolveUnknown && failure!=null && failure.unknown && failure.canResolve &&
            mode!="offline" && mode!="mismatch" && mode!="readonly";
        ask.Content=caps.ask?"提问":"对话";
        ask.Visibility=orphan?Visibility.Collapsed:Visibility.Visible;
        bool conversation=caps.ask || caps.chat;
        input.Visibility=submit.Visibility=conversation?Visibility.Visible:Visibility.Collapsed;
        submit.Content=caps.chat?"加入待回复队列":"发送到当前 "+host+" 会话";
        ask.IsEnabled=ready;input.IsReadOnly=waiting;
        submit.IsEnabled=conversation && human && ready && !waiting && input.Text.Trim().Length>0;
        hint.Text=mode=="mismatch"?"请切回原存档，已暂停提问和控制。":!conversation?"请回到当前会话继续对话":
            waiting?(caps.chat?"正在加入待回复队列…":"正在发给当前会话…"):
            queued?"已进入待回复队列（请在 AI 会话中继续）":
            human?(caps.chat?"桌宠无法唤醒空闲的 AI。提问后请在 AI 会话中继续。":"可以继续提问。关闭此窗口会保留接管。"):
            busy?"等待当前动作完成，游戏不会暂停。":"请等待游戏确认接管。";
    }
    void Switch(){
        if(!pilot.IsEnabled)return;
        if(mode=="orphan"){
            var before=generation;
            if(MessageBox.Show(this,"请确认原会话已退出或失联，并已核对当前游戏和存档。结束后保持只读，不会自动续玩。是否确认结束接管？",
                "结束失效会话接管",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes ||
                before!=generation || mode!="orphan" || !pilot.IsEnabled)return;
            pending="recover";
        }else pending=mode=="human"?"handback":"take";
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
            var update=c as PilotCue;
            if(update!=null){
                if(waiting && generation!=update.generation)waiting=false;
                generation=update.generation;grantId=update.grantId;
                if(pending!="" && update.requestId==requestId && c.mode!="offline" && c.mode!="unbound")
                    pending="";
            }
            mode=c.mode;slot=c.slot??"";
            if((pending=="take" && (mode=="human"||mode=="draining"))||
               (pending=="handback" && mode=="agent"))pending="";
            if(pending=="")uncertain=false;
            Refresh();return;
        }
        if(c.source=="DELIVERY"){
            if(!waiting || c.questionId!=questionId)return;
            waiting=false;
            bool accepted=caps.chat?c.mode=="queued" || c.mode=="ok":c.mode=="ok";
            if(accepted){
                queued=caps.chat;
                Remember("你   "+draft);input.Clear();if(caps.ask)dialog.Hide();
            }
            Refresh();
            if(!accepted)hint.Text="发送未确认，问题已保留。请检查 "+host+"。";
            return;
        }
        actor.Set(c);if(c.source!="NOTICE")avatar.Send(c);
        if(c.source=="AVATAR" && !String.IsNullOrWhiteSpace(c.speech)){
            Remember("Agent   "+c.speech);
            if(queued && c.cueId!=null){queued=false;Refresh();}
        }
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
            if(output.Failed){Close();return;}
            if(waiting && DateTime.UtcNow>=until)Receive(new Cue{source="DELIVERY",mode="failed",questionId=questionId});
            if(pending!="" && DateTime.UtcNow>=until){
                uncertain=true;until=DateTime.UtcNow.AddSeconds(3);Refresh();Emit("verify");
            }
            if(actor.current.source!="IDLE" && actor.Age>actor.current.duration)Receive(new Cue());
            avatar.Tick();
            if(!compact && actor.Visibility==Visibility.Visible)actor.InvalidateVisual();
        };
        timer.Start();Closed+=(s,e)=>{quitting=true;hideControls.Stop();timer.Stop();output.Stop();avatar.Dispose();help.Close();dialog.Close();};
    }
    void RequestClose(){
        try{
            Dispatcher.BeginInvoke(new Action(()=>{if(!quitting)Close();}));
        }catch(InvalidOperationException){ /* Dispatcher already shut down. */ }
    }
    // JavaScriptSerializer otherwise converts e.g. the string "true" into a
    // capability. Check wire types before constructing a Cue with defaults.
    static void CheckFields(IDictionary<string,object> fields,Type type){
        if(fields==null)throw new InvalidDataException();
        foreach(var pair in fields){
            var field=type.GetField(pair.Key);
            if(field==null || field.IsStatic)throw new InvalidDataException();
            var kind=field.FieldType;
            if(kind==typeof(string)){
                if(pair.Value!=null && !(pair.Value is string))throw new InvalidDataException();
            }else if(kind==typeof(bool)){
                if(!(pair.Value is bool))throw new InvalidDataException();
            }else if(kind==typeof(HostInfo) || kind==typeof(ModelInfo) || kind==typeof(Capabilities)){
                CheckFields(pair.Value as IDictionary<string,object>,kind);
            }else throw new InvalidDataException(); // lips and duration are generated locally.
        }
    }
    static bool OneOf(string value,params string[] allowed){return Array.IndexOf(allowed,value)>=0;}
    internal static Cue ParseCue(JavaScriptSerializer json,string line){
        var fields=json.DeserializeObject(line) as IDictionary<string,object>;
        string source=fields!=null && fields.ContainsKey("source")?fields["source"] as string:null;
        CheckFields(fields,source=="PILOT"?typeof(PilotCue):source=="STEP"?typeof(StepCue):typeof(Cue));
        Cue c=source=="PILOT"?(Cue)json.ConvertToType<PilotCue>(fields):
            source=="STEP"?json.ConvertToType<StepCue>(fields):json.ConvertToType<Cue>(fields);
        bool hasCommand=!String.IsNullOrWhiteSpace(c.commandId);
        if(c.cueId!=null && (c.source!="AVATAR" || String.IsNullOrWhiteSpace(c.cueId) || c.cueId.Length>128))
            throw new InvalidDataException();
        switch(c.source){
            case "HOST":
                if(c.host!=null && !String.IsNullOrWhiteSpace(c.host.displayName) &&
                   c.capabilities!=null && c.model!=null && !String.IsNullOrWhiteSpace(c.model.family))return c;
                break;
            case "PILOT":
                if(OneOf(c.mode,"agent","human","draining","unbound","offline","mismatch","readonly","orphan") &&
                   (String.IsNullOrEmpty(c.slot) || System.Text.RegularExpressions.Regex.IsMatch(c.slot,@"\ASave[1-9][0-9]*\z")))return c;
                break;
            case "STEP":
                if(hasCommand && fields.ContainsKey("unknown") && (!c.canResolve || c.unknown))return c;
                if(!fields.ContainsKey("commandId") && !c.unknown && !c.canResolve)return c;
                break;
            case "RESOLUTION_FAILED":
                if(hasCommand)return c;
                break;
            case "IDENTITY":
                if(OneOf(c.mode,"gemini","gpt","deepseek","custom"))return c;
                break;
            case "DELIVERY":
                if(!String.IsNullOrWhiteSpace(c.questionId) && OneOf(c.mode,"ok","failed","queued"))return c;
                break;
            case "AVATAR":
            case "NOTICE":
                if(c.speech!=null && c.speech.Length<=640 &&
                   OneOf(c.motion,"idle","tilt","nod","shake","wave","celebrate","defeat","surprise","bow") &&
                   OneOf(c.expression,"idle","thinking","confident","confused","worried","happy"))return c;
                break;
        }
        throw new InvalidDataException();
    }
    void Listen(){
        try{
            const int limit=65536;
            var json=new JavaScriptSerializer{MaxJsonLength=limit,RecursionLimit=8};
            using(var reader=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false,true),false)){
                var line=new StringBuilder();
                int ch;
                while((ch=reader.Read())!=-1){
                    if(ch!='\n'){
                        if(line.Length>=limit)throw new InvalidDataException();
                        line.Append((char)ch);
                        continue;
                    }
                    var c=ParseCue(json,line.ToString());
                    line.Clear();
                    Dispatcher.Invoke(new Action(()=>{
                        if(quitting)return;
                        Receive(c);
                        if(c.cueId!=null)Publish(new {ack=c.cueId,displayed=avatar.Displayed});
                    }));
                }
            }
        }catch(Exception){ /* Invalid input and broken pipes terminate this session. */ }
        finally{RequestClose();}
    }
    [STAThread] public static void Main(string[] args){
        var app=new Application();
        var pet=new DesktopPet(args.Length==0?"":args[0]);
        pet.Loaded+=(s,e)=>new Thread(pet.Listen){IsBackground=true}.Start();
        app.Run(pet);
    }
}
