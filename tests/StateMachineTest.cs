using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using Controls=System.Windows.Controls;
using Color=System.Windows.Media.Color;
using Colors=System.Windows.Media.Colors;
using NAudio.Wave;
using Forms=System.Windows.Forms;
using R=System.Drawing.Rectangle;

class StateMachineTest {
    const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Instance;
    static int checks;
    static void Check(bool ok,string label){
        if(!ok)throw new Exception(label);
        checks++;
    }
    static T Get<T>(object obj,string name){
        return (T)obj.GetType().GetField(name,Fields).GetValue(obj);
    }
    static void Set(object obj,string name,object value){
        obj.GetType().GetField(name,Fields).SetValue(obj,value);
    }
    static void Call(object obj,string name,params object[] args){
        obj.GetType().GetMethod(name,Fields).Invoke(obj,args);
    }
    static CaptureTier Tier(){
        return (CaptureTier)typeof(Recorder).GetField("maxTier",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
    }
    static void Tiers(){
        Check(Tier()==CaptureTier.DdaNvenc,"initial tier");
        Recorder.DowngradeTier(CaptureTier.DdaNvenc);
        Check(Tier()==CaptureTier.DdaX264,"NVENC failure");
        Recorder.DowngradeTier(CaptureTier.DdaNvenc);
        Check(Tier()==CaptureTier.DdaX264,"duplicate failure");
        Recorder.DowngradeTier(CaptureTier.DdaX264);
        Check(Tier()==CaptureTier.GdiX264,"DDA failure");
        foreach(CaptureTier tier in Enum.GetValues(typeof(CaptureTier))){
            Recorder.DowngradeTier(tier);
            Check(Tier()==CaptureTier.GdiX264,"terminal tier");
        }
    }
    static void Moves(){
        var box=new R(10,10,120,80);
        foreach(bool live in new[]{false,true}){
            var m=new MoveSession(box,live);
            Check(m.Phase==(live?MovePhase.StoppingSegment:MovePhase.Previewing),"initial phase");
            Check(m.Target==box && !m.Drop.Task.IsCompleted,"pending drop");
            var initial=live?PostMoveAction.Resume:PostMoveAction.Pause;
            Check(m.AfterMove==initial,"default action");
            m.TogglePause();
            Check(m.AfterMove==(live?PostMoveAction.Pause:PostMoveAction.Resume),"toggle");
            m.TogglePause();
            Check(m.AfterMove==initial,"toggle back");
            m.RequestStop();
            m.TogglePause();
            Check(m.AfterMove==PostMoveAction.Stop,"stop priority");
            m.Drop.SetResult(box);
            m.BeginPreview();
            Check(m.Phase==MovePhase.Previewing,"preview after segment stop");
            m.TogglePause();
            Check(m.AfterMove==PostMoveAction.Stop && m.Drop.Task.Result==box,"early drop");
        }
    }
    class StubInput:IWaveIn {
        public int Stops,Disposals;
        public WaveFormat WaveFormat {get;set;}
        public event EventHandler<WaveInEventArgs> DataAvailable {add{} remove{}}
        public event EventHandler<StoppedEventArgs> RecordingStopped {add{} remove{}}
        public void StartRecording(){}
        public void StopRecording(){Stops++;}
        public void Dispose(){Disposals++;}
    }
    static void Audio(){
        var track=(AudioTrack)FormatterServices.GetUninitializedObject(typeof(AudioTrack));
        var input=new StubInput();
        using(var done=new ManualResetEventSlim(true)){
            Set(track,"source",input);
            Set(track,"done",done);
            Set(track,"writer",new WaveFileWriter(new MemoryStream(),new WaveFormat()));
            track.Stop();
            track.Stop();
            Check(input.Stops==1 && input.Disposals==1,"audio stopped exactly once");
        }
    }
    static void Grip(){
        int drops=0,moves=0;
        bool accept=true;
        using(var g=new RecordingGrip(()=>accept,b=>moves++,b=>drops++)){
            var timer=Get<Forms.Timer>(g,"dragTimer");
            var down=new Forms.MouseEventArgs(Forms.MouseButtons.Left,1,0,0,0);
            for(int i=0;i<3;i++){
                Call(g,"OnMouseDown",down);
                var p=Get<System.Drawing.Point>(g,"anchor");
                Call(g,"TrackPoint",p);
                Check(Get<GripState>(g,"state")==GripState.PendingThreshold && timer.Enabled,"pending");
                if(i>0){
                    accept=i==1;
                    p.Offset(Forms.SystemInformation.DragSize.Width,0);
                    Call(g,"TrackPoint",p);
                    Check(Get<GripState>(g,"state")== (accept?GripState.Dragging:GripState.Idle) && timer.Enabled==accept,"threshold");
                }
                g.FinishDrag();g.FinishDrag();
                Check(Get<GripState>(g,"state")==GripState.Idle && !timer.Enabled,"idle grip");
            }
            Check(moves==1 && drops==1,"single accepted drag");
        }
    }
    // Exercise the routed event without needing ownership of the interactive desktop.
    static void LoseCapture(Window s){
        s.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){
            RoutedEvent=Mouse.LostMouseCaptureEvent
        });
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint cmd);
    static IntPtr Handle(Window w){return new System.Windows.Interop.WindowInteropHelper(w).Handle;}
    // True when window a sits above window b in the desktop z-order.
    static bool Above(Window a,Window b){
        IntPtr target=Handle(b);
        for(IntPtr h=GetWindow(Handle(a),2);h!=IntPtr.Zero;h=GetWindow(h,2))if(h==target)return true;
        return false;
    }
    static void Pump(){Forms.Application.DoEvents();Thread.Sleep(50);Forms.Application.DoEvents();}
    static FrozenScreen TestScreen(){
        return FrozenScreen.Capture((g,v)=>{
            g.Clear(System.Drawing.Color.Teal);
            g.FillRectangle(System.Drawing.Brushes.White,20,20,5,5);
        });
    }
    static void Shapes(){
        var v=Forms.SystemInformation.VirtualScreen;
        var box=new R(v.X+20,v.Y+20,120,80);
        Func<int,int,Point> at=(x,y)=>new Point(box.X+x,box.Y+y);
        using(var shot=TestScreen())
        foreach(InkShape shape in new[]{InkShape.Arrow,InkShape.Box,InkShape.Circle}){
            var stroke=new InkStroke{Shape=shape,Color=System.Windows.Media.Colors.Red};
            stroke.Add(at(100,60));stroke.Add(at(100,60),true);
            Check(stroke.TinyShape&&!stroke.HitTest(at(100,60),1),"zero "+shape);
            using(var blank=shot.RenderCrop(box,new[]{stroke}))
                Check(blank.GetPixel(100,60).R==0,"no dot "+shape);
            stroke.Add(at(60,30),true);
            Vector delta=stroke.Points[1]-stroke.Points[0];
            Check(Math.Abs(delta.X-delta.Y)<0.001&&delta.X<0,"diagonal constraint "+shape);
            if(shape==InkShape.Arrow){
                Check(Math.Abs(delta.Length-50)<0.001&&stroke.HitTest(at(80,40),0),"snapped arrow");
                stroke.Add(at(20,60));
                Check(stroke.HitTest(at(60,60),0)&&stroke.HitTest(at(32,53),0)&&stroke.HitTest(at(32,67),0),"shaft and wings");
                Check(!stroke.HitTest(at(88,53),0)&&!stroke.HitTest(at(10,60),2),"no tail wings or extension");
            }else{
                Check(delta.X==-40&&stroke.HitTest(at(80,20),0)&&!stroke.HitTest(at(80,40),0),"equal sides "+shape);
                stroke.Add(at(20,20));
                Check(stroke.HitTest(at(60,20),0)&&stroke.HitTest(at(60,60),0)
                    &&stroke.HitTest(at(20,40),0)&&stroke.HitTest(at(100,40),0),"four edges "+shape);
                Check(!stroke.HitTest(at(60,40),5)&&!stroke.HitTest(at(15,10),2),"hollow "+shape);
                Check(stroke.HitTest(at(20,20),0)==(shape==InkShape.Box),"corner "+shape);
            }
            Check(stroke.Points.Count==2&&stroke.Points[0]==at(100,60)&&!stroke.TinyShape,"rubber band "+shape);
            using(var crop=shot.RenderCrop(box,new[]{stroke})){
                Check(crop.GetPixel(60,60).R>200,"visible "+shape);
                if(shape==InkShape.Arrow)
                    Check(crop.GetPixel(32,53).R>200&&crop.GetPixel(32,66).R>200&&crop.GetPixel(88,53).R==0,"head at drag end");
                else Check(crop.GetPixel(60,40).R==0&&crop.GetPixel(20,40).R>200
                    &&(crop.GetPixel(20,20).R>200)==(shape==InkShape.Box),"outline "+shape);
            }
        }
    }
    static void Annotations(){
        Shapes();
        Check(Bar.FormatHotkey(6,32)=="Ctrl + Shift + Space","default shortcut");
        Check(Bar.FormatHotkey(6,82)=="Ctrl + Shift + R"&&Bar.FormatHotkey(1,120)=="Alt + F9","custom shortcut");
        Check(Updater.IsNewer("V1.1.0","v1.10.0"),"numeric versions");
        const string release="{\"tag_name\":\"0.98\",\"assets\":[{\"name\":\"notes\"},{\"name\":\"SnipRec.exe\"}]}";
        Check(Updater.AvailableVersion("0.97",release)=="v0.98","normalized update with executable");
        Check(Updater.AvailableVersion("0.98",release)==null,"current release");
        Check(Updater.AvailableVersion("0.99",release)==null,"older release");
        Check(Updater.AvailableVersion("0.97",release.Replace("SnipRec.exe","other.exe"))==null,"missing executable");
        Check(Updater.AvailableVersion("0.97","{\"tag_name\":\"v0.98\"}")==null,"no release assets");
        Check(!Updater.IsNewer("1.1.0","v1.1.0")&&!Updater.IsNewer("1.1.0","bad")&&!Updater.IsNewer("v2.0","1.9"),"ignore older or invalid");
        var v=Forms.SystemInformation.VirtualScreen;
        var box=new R(v.X+20,v.Y+20,120,80);
        var stroke=new InkStroke{Color=System.Windows.Media.Colors.Red};
        stroke.Add(new Point(box.X+10,box.Y+10));
        stroke.Add(new Point(box.X+40,box.Y+10));
        var dot=new InkStroke{Color=System.Windows.Media.Colors.Blue};
        dot.Add(new Point(box.X+50,box.Y+50));
        Check(stroke.HitTest(new Point(box.X+25,box.Y+10),0),"horizontal segment");
        Check(dot.HitTest(dot.Points[0],0)&&!dot.HitTest(stroke.Points[0],10),"dot hit and miss");
        var diagonal=new InkStroke{Thickness=4};
        Check(!diagonal.HitTest(new Point(),10),"empty stroke");
        diagonal.Add(new Point(-20,-20));diagonal.Add(new Point(20,20));
        Check(diagonal.HitTest(new Point(),0)&&!diagonal.HitTest(new Point(40,40),5),"diagonal finite segment");
        Check(diagonal.HitTest(new Point(23,20),1),"radius includes stroke thickness");
        using(var shot=TestScreen())
        using(var crop=shot.RenderCrop(box,new[]{stroke,dot})){
            Check(crop.GetPixel(0,0).R==255&&crop.GetPixel(60,60).R==0,"source offset");
            Check(shot.GetBitmapSource(true)==shot.BitmapSource,"synthetic capture omits cursor");
            Check(shot.BitmapSource.IsFrozen&&crop.Size==box.Size,"frozen crop");
            Check(crop.GetPixel(25,10).R==255&&crop.GetPixel(25,10).G==0,"stroke offset");
            Check(crop.GetPixel(50,50).B==255&&crop.GetPixel(50,50).R==0,"dot");
        }
        var ink=new LiveInkOverlay();
        try{
            ink.SetBox(box,2);ink.Show();
            var h=new System.Windows.Interop.WindowInteropHelper(ink).Handle;
            Check(!ink.Tool.Active&&!ink.HasStrokes&&ink.Width==60&&(GetWindowLong(h,-20)&0x20)!=0,"click through");
            ink.SetTool(new InkToolState(InkInteraction.Draw,InkShape.Freehand));
            Check((GetWindowLong(h,-20)&0x20)==0,"drawing intercepts clicks");
            var list=Get<System.Collections.Generic.List<InkStroke>>(ink,"strokes");
            list.Add(stroke);list.Add(dot);
            int changes=0;
            ink.inkChanged=()=>changes++;
            ink.SetTool(new InkToolState(InkInteraction.Draw,InkShape.Circle));
            var tiny=new InkStroke{Shape=InkShape.Circle};
            Set(ink,"current",tiny);list.Add(tiny);
            Call(ink,"Append",new Point(10,10));Call(ink,"Append",new Point(10.5,10));LoseCapture(ink);
            Check(ink.Cursor==Cursors.Cross&&list.Count==2&&changes==0,"live tiny shape discarded");
            ink.SetTool(ink.Tool.With(InkInteraction.Erase));
            Call(ink,"StartErase",new Point(12.5,5));
            Check(ink.Cursor==Cursors.Cross&&list.Count==1&&list[0]==dot&&changes==0,"live erase only hit stroke");
            LoseCapture(ink);
            Check(changes==1,"live erase notifies on release");
            list.Add(stroke);ink.SetTool(ink.Tool.With(InkInteraction.PassThrough));
            Check(ink.HasStrokes&&(GetWindowLong(h,-20)&0x20)!=0,"visible passive ink");
            ink.Undo();Check(list.Count==1,"live undo");
            ink.Clear();Check(!ink.HasStrokes,"live clear");
        }finally{ink.Close();}
    }
    static void WaitClipboard(Bar bar){
        var copier=Get<ClipboardCopier>(bar,"clipboard");
        var limit=DateTime.UtcNow.AddSeconds(2);
        while(copier.State!=ClipboardCopyState.Idle&&DateTime.UtcNow<limit){Pump();Thread.Sleep(15);}
    }
    static System.Windows.Media.Imaging.BitmapSource ReadClipboard(Bar bar){
        WaitClipboard(bar);
        for(int i=0;;i++){
            try{return Clipboard.GetImage();}
            catch(System.Runtime.InteropServices.COMException){if(i>=9)throw;Forms.Application.DoEvents();Thread.Sleep(35);}
        }
    }
    static void ColorMath(){
        var gold=Color.FromRgb(250,188,54);
        foreach(Color c in new[]{Colors.Red,Colors.Lime,Colors.Blue,Colors.Yellow,Colors.Cyan,
            Colors.Magenta,Colors.White,Colors.Black,Colors.Gray,gold}){
            double h,s,v;
            ColorPickerPopover.ToHsv(c,out h,out s,out v);
            Check(h>=0&&h<=1&&s>=0&&s<=1&&v>=0&&v<=1,"HSV bounds "+c);
            Check(ColorPickerPopover.FromHsv(h,s,v)==c,"HSV round trip "+c);
        }
        Check(ColorPickerPopover.FromHsv(1,1,1)==Colors.Red,"hue wraps");
        Color parsed;
        foreach(string code in new[]{"#68E6C3","68e6c3"})
            Check(ColorPickerPopover.TryHex(code,out parsed)&&parsed==Color.FromRgb(104,230,195),"mint "+code);
        foreach(string code in new[]{null,"","#","123","12345","1234567","#12345678","GG0000"," 12345","##ABCDE","12345\0"})
            Check(!ColorPickerPopover.TryHex(code,out parsed),"invalid hex "+code);
    }
    static void PickerKey(ColorPickerPopover pop,Key key){
        pop.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(pop),Environment.TickCount,key){
            RoutedEvent=Keyboard.PreviewKeyDownEvent});
    }
    static void PickerBehavior(Bar bar,Selection selection){
        var overlay=new LiveInkOverlay();
        Set(bar,"liveInk",overlay);
        Action<Color> verify=c=>{
            var dot=(Controls.Border)Get<Controls.Border>(bar,"customRing").Child;
            Check(Get<Color>(bar,"customColor")==c&&Get<Color>(bar,"penColor")==c&&selection.PenColor==c
                &&Get<Color>(overlay,"color")==c&&((System.Windows.Media.SolidColorBrush)dot.Background).Color==c,
                "picker sync "+c);
        };
        Color gold=Color.FromRgb(250,188,54);
        ClickSwatch(bar,"Custom");
        verify(gold);
        Check(Get<ColorPickerPopover>(bar,"picker")==null,"first click selects");
        ClickSwatch(bar,"Custom");
        var pop=Get<ColorPickerPopover>(bar,"picker");
        Check(pop!=null&&pop.IsVisible&&pop.Owner==bar&&pop.Topmost&&Mouse.Captured==null
            &&Get<string>(bar,"openMenu")=="color","owned picker without capture");
        var field=Get<Controls.TextBox>(pop,"hex");
        Check(field.Text=="#FABC36","initial hex");
        Get<Controls.StackPanel>(pop,"swatches").Children[0].RaiseEvent(
            new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonUpEvent});
        verify(Color.FromRgb(104,230,195));
        Check(field.Text=="#68E6C3","quick pick formats hex");
        field.Text="abcdef";
        verify(Color.FromRgb(171,205,239));
        field.Text="#123";
        verify(Color.FromRgb(171,205,239));
        PickerKey(pop,Key.Escape);
        verify(gold);
        Check(!pop.IsVisible&&Get<string>(bar,"openMenu")==null,"escape closes picker");
        ClickSwatch(bar,"Red");
        Color red=selection.PenColor;
        Get<Controls.Border>(bar,"customRing").RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
            Environment.TickCount,MouseButton.Right){RoutedEvent=UIElement.MouseRightButtonUpEvent});
        pop=Get<ColorPickerPopover>(bar,"picker");
        Get<Controls.TextBox>(pop,"hex").Text="#FFFFFF";
        verify(Colors.White);
        PickerKey(pop,Key.Escape);
        Check(selection.PenColor==red&&Get<Color>(overlay,"color")==red&&!Get<bool>(bar,"customSelected")
            &&Get<Color>(bar,"customColor")==gold,"right-click escape restores original pen and custom");
        ClickSwatch(bar,"Custom");ClickSwatch(bar,"Custom");
        pop=Get<ColorPickerPopover>(bar,"picker");
        Get<Controls.TextBox>(pop,"hex").Text="#112233";
        PickerKey(pop,Key.Enter);
        verify(Color.FromRgb(17,34,51));
        Check(!pop.IsVisible,"enter closes picker");
        ClickSwatch(bar,"Custom");
        pop=Get<ColorPickerPopover>(bar,"picker");
        ClickSwatch(bar,"Custom");
        Check(!pop.IsVisible&&Get<ColorPickerPopover>(bar,"picker")==null,"selected custom toggles picker");
        ClickSwatch(bar,"Custom");
        pop=Get<ColorPickerPopover>(bar,"picker");
        Get<Controls.TextBox>(pop,"hex").Text="FABC36";
        var inputRow=(Controls.StackPanel)((Controls.Border)Get<Controls.TextBox>(pop,"hex").Parent).Parent;
        inputRow.Children[2].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,
            MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonUpEvent});
        Check(!pop.IsVisible&&Get<string>(bar,"openMenu")==null,"done closes picker");
        verify(gold);
        ClickSwatch(bar,"Custom");
        pop=Get<ColorPickerPopover>(bar,"picker");
        Call(bar,"Build");
        Check(!pop.IsVisible&&Get<string>(bar,"openMenu")==null,"rebuild closes picker");
        ClickSwatch(bar,"Custom");
        pop=Get<ColorPickerPopover>(bar,"picker");
        Call(bar,"ShapesMenu");
        Check(!pop.IsVisible&&Get<string>(bar,"openMenu")=="shapes","shapes replaces picker");
        Call(bar,"CloseMenu");
        ClickSwatch(bar,"Red");
        Set(bar,"liveInk",null);overlay.Close();
    }
    static void ClickSwatch(Bar bar,string name){
        foreach(FrameworkElement item in Get<Controls.StackPanel>(bar,"row").Children){
            if(!name.Equals(item.ToolTip)&&!(name=="Custom"&&item==Get<Controls.Border>(bar,"customRing")))continue;
            item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){
                RoutedEvent=UIElement.MouseLeftButtonUpEvent
            });
            return;
        }
        throw new Exception("Missing swatch "+name);
    }
    static T Prop<T>(object obj,string name){
        return (T)obj.GetType().GetProperty(name,Fields|BindingFlags.Public).GetValue(obj,null);
    }
    static System.Windows.Media.Imaging.BitmapSource Pixel(){
        return System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,System.Windows.Media.PixelFormats.Bgr32,null,new byte[4],4);
    }
    static void ClipboardStates(){
        int busy=0,writes=0;
        System.Windows.Media.Imaging.BitmapSource last=null,a=Pixel(),b=Pixel(),c=Pixel();
        Action during=null;
        var copier=new ClipboardCopier(image=>{
            writes++;
            if(during!=null){var run=during;during=null;run();}
            if(busy>0){busy--;throw new System.Runtime.InteropServices.COMException("busy");}
            last=image;
        });
        var log=new System.Collections.Generic.List<string>();
        Func<string,Action<Exception>> done=name=>(error=>log.Add(name+(error==null?"":":"+error.Message)));
        copier.Copy(a,done("a"));
        Check(copier.State==ClipboardCopyState.Idle&&last==a&&log.Count==1,"free clipboard copies synchronously");
        busy=1;copier.Copy(a,done("old"));
        Check(copier.State==ClipboardCopyState.Copying&&log.Count==1,"busy clipboard waits without blocking");
        copier.Copy(b,done("mid"));copier.Copy(c,done("new"));
        Check(copier.State==ClipboardCopyState.CopyPending,"newer copy pends");
        Call(copier,"Attempt");
        Check(copier.State==ClipboardCopyState.Idle&&last==c&&string.Join(",",log)=="a,new","only newest copy lands and reports");
        log.Clear();
        during=()=>copier.Copy(b,done("nested"));
        copier.Copy(a,done("outer"));
        Check(last==b&&string.Join(",",log)=="nested"&&copier.State==ClipboardCopyState.Idle,"re-entrant copy wins");
        log.Clear();writes=0;busy=100;
        copier.Copy(a,done("a"));
        for(int i=0;i<20;i++)Call(copier,"Attempt");
        Check(writes==8&&string.Join(",",log)=="a:busy"&&copier.State==ClipboardCopyState.Idle,"gives up once after eight attempts");
        log.Clear();busy=1;
        copier.Copy(c,done("timer"));
        var limit=DateTime.UtcNow.AddSeconds(5);
        while(log.Count==0&&DateTime.UtcNow<limit)Pump();
        Check(string.Join(",",log)=="timer"&&last==c,"timer retries");
    }
    static Selection ReadySnap(Bar bar,R box){
        bar.Begin();
        var s=Get<Selection>(bar,"sel");
        s.SetMode(SelectionMode.Adjust,box);s.changed();
        Check(Get<AppState>(bar,"state")==AppState.Ready,"snap ready");
        return s;
    }
    static void ClipboardSession(Bar bar,R box){
        var real=Get<ClipboardCopier>(bar,"clipboard");
        bool busy=false;
        var copier=new ClipboardCopier(image=>{if(busy)throw new System.Runtime.InteropServices.COMException("busy");});
        Set(bar,"clipboard",copier);
        Action<string> release=label=>{
            Check(copier.State!=ClipboardCopyState.Idle,"copy waiting: "+label);
            busy=false;Call(copier,"Attempt");
            Check(copier.State==ClipboardCopyState.Idle,"copy finished: "+label);
        };
        Action<AppState,string> expect=(next,label)=>Check(Get<AppState>(bar,"state")==next,label);
        ReadySnap(bar,box);
        busy=true;Call(bar,"DismissSnap");
        expect(AppState.Ready,"dismissal waits for the copy");
        release("dismiss");expect(AppState.Idle,"dismissal completes after the copy");

        ReadySnap(bar,box);
        busy=true;Call(bar,"CopyAndDismiss");Call(bar,"Cancel");bar.Begin();
        release("new capture");expect(AppState.Selecting,"late copy leaves a new capture alone");
        Call(bar,"Cancel");

        ReadySnap(bar,box);
        busy=true;Call(bar,"DismissSnap");Call(bar,"StartSnapDelay",5);
        release("delay");expect(AppState.Delay,"late copy leaves a countdown alone");
        Call(bar,"Cancel");

        ReadySnap(bar,box);
        busy=true;Call(bar,"DismissSnap");bar.SwitchMode(CaptureMode.Record);
        release("record");expect(AppState.Ready,"late copy leaves record mode alone");
        Call(bar,"Cancel");

        var s=ReadySnap(bar,box);
        busy=true;Call(bar,"DismissSnap");
        s.StartDrag(s.CreateDrag(new Point(150,100)));
        release("drawing");expect(AppState.Ready,"late copy does not interrupt a stroke");
        busy=true;Call(bar,"DismissSnap");LoseCapture(s);
        release("finished stroke");
        Check(s.HasStrokes,"finished stroke kept");
        Call(bar,"Cancel");expect(AppState.Idle,"clipboard session reset");
        Set(bar,"clipboard",real);
    }
    static void Gating(Bar bar,R box){
        Action<AppState,string> expect=(next,label)=>Check(Get<AppState>(bar,"state")==next,label);
        Set(bar,"dialogOpen",true);
        bar.Begin();expect(AppState.Idle,"dialog blocks second-launch capture");
        Call(bar,"Shortcut");expect(AppState.Idle,"dialog blocks tray capture");
        Check(!Prop<bool>(bar,"CanExit"),"dialog blocks exit");
        Set(bar,"dialogOpen",false);
        Check(Prop<bool>(bar,"CanExit"),"idle can exit");

        ReadySnap(bar,box);
        bar.SwitchMode(CaptureMode.Record);
        Set(bar,"dialogOpen",true);
        foreach(string command in new[]{"ConfirmSelection","Shortcut","Cancel","Open"}){
            Call(bar,command);expect(AppState.Ready,"dialog blocks "+command);
        }
        Set(bar,"dialogOpen",false);
        bar.SwitchMode(CaptureMode.Snap);
        Set(bar,"dialogOpen",true);
        Call(bar,"DismissSnap");expect(AppState.Ready,"dialog blocks dismissal");
        foreach(AppState live in new[]{AppState.Live,AppState.Paused,AppState.Moving}){
            Set(bar,"state",live);
            Check(!Prop<bool>(bar,"InputBlocked")&&!Prop<bool>(bar,"CanExit"),"dialog never blocks stopping "+live);
        }
        Set(bar,"state",AppState.Ready);
        Set(bar,"dialogOpen",false);

        foreach(BackgroundOperation operation in new[]{BackgroundOperation.CheckingUpdate,BackgroundOperation.ApplyingUpdate}){
            bar.SwitchMode(CaptureMode.Record);
            Set(bar,"background",operation);
            Call(bar,"ConfirmSelection");expect(AppState.Ready,operation+" blocks recording");
        }
        Call(bar,"Shortcut");expect(AppState.Idle,"updating still allows cancel");
        Call(bar,"Shortcut");expect(AppState.Idle,"updating blocks tray capture");
        bar.Begin();expect(AppState.Idle,"updating blocks second-launch capture");
        Check(!Prop<bool>(bar,"CanExit"),"updating blocks exit");
        Call(bar,"CheckUpdates");
        Check(Get<BackgroundOperation>(bar,"background")==BackgroundOperation.ApplyingUpdate,"update cannot restart itself");
        Set(bar,"background",BackgroundOperation.InstallingFfmpeg);
        Call(bar,"CheckUpdates");
        Check(Get<BackgroundOperation>(bar,"background")==BackgroundOperation.InstallingFfmpeg&&Prop<bool>(bar,"CanExit"),"install blocks update but not exit");
        Set(bar,"background",BackgroundOperation.None);

        bool inside=false,nested=false;
        Func<int> show=()=>{
            inside=Get<bool>(bar,"dialogOpen");
            Modal(bar,()=>1);
            nested=Get<bool>(bar,"dialogOpen");
            throw new IOException("dialog");
        };
        try{Modal(bar,show);}catch(TargetInvocationException){}
        Check(inside&&nested&&!Get<bool>(bar,"dialogOpen"),"nested and failed dialogs restore the gate");
    }
    static void Modal(Bar bar,Func<int> show){
        typeof(Bar).GetMethod("Modal",Fields).MakeGenericMethod(typeof(int)).Invoke(bar,new object[]{show});
    }
    static void LiveTools(Bar bar,LiveInkOverlay overlay){
        Action<InkInteraction,string> expect=(next,label)=>
            Check(Get<InkToolState>(bar,"tool").Interaction==next&&overlay.Tool.Interaction==next,label);
        foreach(AppState live in new[]{AppState.Live,AppState.Paused}){
            Set(bar,"state",live);
            Call(bar,"SelectShape",InkShape.Arrow);
            Call(bar,"ToggleEraser");expect(InkInteraction.Erase,"live eraser");
            Call(bar,"ToggleDraw");expect(InkInteraction.PassThrough,"draw off also turns the eraser off");
            Check(overlay.Cursor==Cursors.Arrow,"pass-through cursor");
            ClickSwatch(bar,"Blue");expect(InkInteraction.PassThrough,"color alone does not intercept clicks");
            Call(bar,"ToggleEraser");expect(InkInteraction.Erase,"first eraser click erases");
            Call(bar,"ToggleEraser");expect(InkInteraction.Draw,"eraser off returns to drawing");
            Check(overlay.Tool.Shape==InkShape.Arrow,"shape survives every toggle");
            ClickSwatch(bar,"Red");
        }
        Call(bar,"SelectShape",InkShape.Freehand);
    }
    static void MoveClosesPopups(Bar bar){
        foreach(string popup in new[]{"ShapesMenu","TogglePicker"}){
            Set(bar,"state",AppState.Paused);
            Call(bar,"Build");
            Call(bar,popup);
            Window open=popup=="ShapesMenu"?(Window)Get<DelayMenu>(bar,"menu"):Get<ColorPickerPopover>(bar,"picker");
            Check(open!=null&&open.IsVisible,popup+" open before move");
            Call(bar,"BeginMove");
            Check(!open.IsVisible&&Get<DelayMenu>(bar,"menu")==null&&Get<ColorPickerPopover>(bar,"picker")==null
                &&Get<string>(bar,"openMenu")==null&&Get<AppState>(bar,"state")==AppState.Moving&&!bar.IsVisible,"move closes "+popup);
        }
        Set(bar,"state",AppState.Paused);Call(bar,"Build");ClickSwatch(bar,"Red");
    }
    static void Lifecycle(){
        var bar=new Bar(TestScreen);
        Action<AppState> expect=next=>Check(Get<AppState>(bar,"state")==next,"expected "+next);
        expect(AppState.Idle);
        bar.Begin();
        expect(AppState.Selecting);
        var initial=Get<FrozenScreen>(bar,"frozen");
        int recordDelay=Get<int>(bar,"delay");
        Call(bar,"SnapDelayMenu");
        Call(bar,"StartSnapDelay",3);
        expect(AppState.Delay);
        Check(!bar.ShowActivated&&Get<Selection>(bar,"sel")==null&&Get<FrozenScreen>(bar,"frozen")==null
            &&initial.BitmapSource==null&&Get<DelayMenu>(bar,"menu")==null,"delay releases capture and menu");
        Call(bar,"FinishSnapDelay");
        expect(AppState.Selecting);
        Check(bar.ShowActivated&&Get<FrozenScreen>(bar,"frozen").BitmapSource!=null
            &&Get<Selection>(bar,"sel").box.IsEmpty,"delay recaptures without box");
        Call(bar,"StartSnapDelay",10);
        Call(bar,"Cancel");
        expect(AppState.Idle);
        Check(bar.ShowActivated&&Get<int>(bar,"delay")==recordDelay,"cancel restores activation and preserves recording delay");
        bar.Begin();
        Call(bar,"Countdown");
        expect(AppState.Selecting);
        Call(bar,"Cancel");
        expect(AppState.Idle);
        bar.Begin();
        var s=Get<Selection>(bar,"sel");
        Check(Get<SelectionMode>(s,"mode")==SelectionMode.Select,"select mode");
        var a=new Point(50,50);
        Set(s,"drag",s.CreateDrag(a));
        var drag=Get<SelectionDrag>(s,"drag");
        Check(drag!=null && drag.Kind==DragKind.Create,"create capture");
        Call(s,"UpdateDrag",a);
        Check(!drag.ThresholdCrossed && s.box.IsEmpty,"below threshold");
        Call(s,"UpdateDrag",new Point(151,51));
        Check(drag.ThresholdCrossed && s.box.IsEmpty,"minimum height");
        Call(s,"UpdateDrag",new Point(251,151));
        Check(Get<SelectionMode>(s,"mode")==SelectionMode.Adjust,"adjust mode");
        Check(s.box.Width>=16 && s.box.Height>=16 && ((s.box.Width|s.box.Height)&1)==0,"even dimensions");
        expect(AppState.Ready);
        LoseCapture(s);
        Check(!s.IsDragging && bar.IsVisible,"lost capture restores toolbar");
        var box=s.box;
        Check(Get<R>(bar,"captureBox")==box,"box synchronized");
        Check(Get<CaptureMode>(bar,"mode")==CaptureMode.Snap&&s.SnapDrawMode,"default snap");
        PickerBehavior(bar,s);
        WaitClipboard(bar);
        var toast=Get<Window>(bar,"copyToast");
        Check(toast!=null&&toast.IsVisible&&!toast.ShowActivated&&toast.Topmost,"copy toast shown");
        double k=s.scale;
        var boxDip=new Rect(s.box.X/k,s.box.Y/k,s.box.Width/k,s.box.Height/k);
        var toastRect=new Rect(toast.Left,toast.Top,toast.ActualWidth,toast.ActualHeight);
        Check(!toastRect.IntersectsWith(boxDip)&&!toastRect.IntersectsWith(new Rect(bar.Left,bar.Top,bar.ActualWidth,bar.ActualHeight)),"toast clear of snap and toolbar");
        int styles=GetWindowLong(new System.Windows.Interop.WindowInteropHelper(toast).Handle,-20);
        Check((styles&0x080000A0)==0x080000A0,"click-through toast");
        var copied=ReadClipboard(bar);
        Check(copied!=null&&copied.PixelWidth==box.Width&&copied.PixelHeight==box.Height,"auto-copy crop");
        var first=Get<FrozenScreen>(bar,"frozen");
        Check(first.BitmapSource==Get<System.Windows.Media.Imaging.BitmapSource>(s,"backdrop"),"snap backdrop");
        // Stand in for the Win32 cursor copy without depending on the desktop.
        var pointerPixels=(System.Drawing.Bitmap)Get<System.Drawing.Bitmap>(first,"pixels").Clone();
        Set(first,"pixelsWithCursor",pointerPixels);
        var screen=Forms.SystemInformation.VirtualScreen;
        pointerPixels.SetPixel(box.X-screen.X+5,box.Y-screen.Y+5,System.Drawing.Color.Red);
        string snapSettings=Path.Combine(Path.GetTempPath(),"sniprec-snap-pointer-"+Guid.NewGuid().ToString("N")+".txt");
        Set(bar,"settingsFile",snapSettings);
        Set(bar,"snapCursor",false);
        bool recordCursor=Get<bool>(bar,"cursor");
        var pointerSample=new Int32Rect(5,5,1,1);
        var pointerPixel=new byte[4];
        try{
            Call(bar,"ToggleSnapCursor");
            var preview=Get<System.Windows.Media.Imaging.BitmapSource>(s,"backdrop");
            Check(preview!=first.BitmapSource&&preview==first.GetBitmapSource(true)&&preview.IsFrozen,"pointer preview");
            ReadClipboard(bar).CopyPixels(pointerSample,pointerPixel,4,0);
            Check(pointerPixel[2]==255,"clipboard shows pointer");
            Call(bar,"ToggleSnapCursor");
            ReadClipboard(bar).CopyPixels(pointerSample,pointerPixel,4,0);
            Check(pointerPixel[2]==0&&Get<System.Windows.Media.Imaging.BitmapSource>(s,"backdrop")==first.BitmapSource
                &&Get<bool>(bar,"cursor")==recordCursor,"clean preview and clipboard preserve recording preference");
        }finally{File.Delete(snapSettings);File.Delete(snapSettings+".tmp");}
        var center=new Point(150,100);
        var draw=s.CreateDrag(center);
        Check(draw.Kind==DragKind.Draw&&s.CreateDrag(a).Kind==DragKind.Resize,"draw inside and resize edges");
        s.StartDrag(draw);
        Check(s.HasStrokes&&s.GetStrokes()[0].Points[0]==new Point((s.Left+150)*s.scale,(s.Top+100)*s.scale),"physical dot");
        Call(s,"UpdateDrag",new Point(151,101));LoseCapture(s);
        // Clicking a color activates the bar; clicking into the snap to draw activates the full-screen selection.
        bar.Activate();Pump();s.Activate();Pump();
        Check(bar.IsVisible&&Above(bar,s),"toolbar stays above snap when drawing");
        var anchor=s.GetStrokes()[0].Points[0];
        var sample=new Int32Rect((int)anchor.X-box.X,(int)anchor.Y-box.Y,1,1);
        var pixel=new byte[4];
        ReadClipboard(bar).CopyPixels(sample,pixel,4,0);
        Check(pixel[2]>200,"auto-copy ink");
        Check(s.GetStrokes()[0].Points.Count==2&&Get<System.Windows.Controls.Border>(bar,"undoButton").IsEnabled,"small stroke");
        s.StartDrag(s.CreateDrag(center));LoseCapture(s);
        s.UndoStroke();Check(s.GetStrokes().Count==1,"undo");
        s.StartDrag(s.CreateDrag(new Point(200,100)));LoseCapture(s);
        var untouched=s.GetStrokes()[1];
        Call(bar,"ToggleEraser");
        var erase=s.CreateDrag(new Point(120,100));
        Check(erase.Kind==DragKind.Erase&&s.CreateDrag(a).Kind==DragKind.Resize,"eraser preserves handles");
        s.StartDrag(erase);Call(s,"UpdateDrag",center);LoseCapture(s);
        Check(s.GetStrokes().Count==1&&s.GetStrokes()[0]==untouched,"snap erase only hit stroke");
        ReadClipboard(bar).CopyPixels(sample,pixel,4,0);
        Check(pixel[2]==0,"auto-copy erase");
        Call(bar,"ToggleEraser");
        s.ClearStrokes();Check(!s.HasStrokes&&!Get<System.Windows.Controls.Border>(bar,"undoButton").IsEnabled,"clear");
        ReadClipboard(bar).CopyPixels(sample,pixel,4,0);
        Check(pixel[2]==0,"auto-copy clear");
        Call(bar,"ToggleEraser");Call(bar,"ShapesMenu");
        var choices=(Controls.StackPanel)((Controls.Border)Get<DelayMenu>(bar,"menu").Content).Child;
        Check(choices.Children.Count==4,"four drawing tools");
        choices.Children[1].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){
            RoutedEvent=UIElement.MouseLeftButtonUpEvent
        });
        Check(!s.Tool.Erasing&&s.Tool.Shape==InkShape.Arrow&&s.CreateDrag(a).Kind==DragKind.Resize,"choose arrow and preserve handles");
        Call(bar,"ToggleEraser");Call(bar,"ToggleEraser");
        Call(s,"UpdateDrag",center);
        Check(!s.Tool.Erasing&&s.Tool.Shape==InkShape.Arrow&&s.Cursor==Cursors.Cross,"restore arrow");
        s.StartDrag(s.CreateDrag(center));LoseCapture(s);
        Check(!s.HasStrokes&&!Get<Controls.Border>(bar,"undoButton").IsEnabled,"tiny snap discarded");
        s.StartDrag(s.CreateDrag(center));Call(s,"UpdateDrag",new Point(190,100));LoseCapture(s);
        ReadClipboard(bar).CopyPixels(sample,pixel,4,0);
        Check(s.GetStrokes()[0].Shape==InkShape.Arrow&&pixel[2]>200&&Get<Controls.Border>(bar,"undoButton").IsEnabled,"copy arrow");
        s.UndoStroke();Call(bar,"SelectShape",InkShape.Freehand);
        s.StartDrag(s.CreateDrag(center));LoseCapture(s);
        bar.SwitchMode(CaptureMode.Record);
        Check(!toast.IsVisible,"record hides toast");
        Check(first.BitmapSource==null&&!s.SnapDrawMode&&!s.HasStrokes&&s.box==box,"record releases snap");
        bar.SwitchMode(CaptureMode.Snap);
        Check(Get<FrozenScreen>(bar,"frozen")!=first&&s.SnapDrawMode&&Get<R>(bar,"captureBox")==box,"fresh snap");
        s.StartDrag(s.CreateDrag(a));Call(s,"UpdateDrag",new Point(40,40));LoseCapture(s);
        Check(s.box.Width>box.Width&&ReadClipboard(bar).PixelWidth==s.box.Width,"resize refreshes clipboard");
        s.StartDrag(s.CreateDrag(center));LoseCapture(s);
        var keptBox=s.box;var realDismiss=s.dismiss;int dismissed=0;s.dismiss=()=>dismissed++;
        s.StartDrag(s.CreateDrag(new Point(10,10)));LoseCapture(s);
        Check(dismissed==1&&s.HasStrokes&&s.box==keptBox,"click outside dismisses and keeps ink");
        s.StartDrag(s.CreateDrag(new Point(10,10)));Call(s,"UpdateDrag",new Point(15,15));LoseCapture(s);
        Check(dismissed==1&&s.HasStrokes&&s.box==keptBox,"tiny outside drag keeps ink");
        s.dismiss=realDismiss;
        s.StartDrag(s.CreateDrag(new Point(10,10)));
        Check(s.HasStrokes,"crop waits for drag");
        Call(s,"UpdateDrag",new Point(110,110));
        Check(!s.HasStrokes,"new crop clears ink");
        LoseCapture(s);
        Check(ReadClipboard(bar).PixelWidth==s.box.Width,"new crop refreshes clipboard");
        s.SetMode(SelectionMode.Adjust,box);s.changed();
        Call(bar,"Settings");Check(Get<DelayMenu>(bar,"menu")!=null,"settings");
        var gear=Get<Controls.Border>(bar,"settingsGear");
        var dot=Get<Controls.Border>(bar,"updateDot");
        var button=Get<Controls.Border>(bar,"updateButton");
        var label=(Controls.TextBlock)button.Child;
        Check((string)gear.ToolTip=="Settings"&&dot.Visibility==Visibility.Collapsed,"ordinary settings gear");
        Check(label.Text=="Check for updates"&&button.Background!=Bar.Mint,"ordinary update button");
        Set(bar,"availableUpdateVersion","v0.98");Call(bar,"RefreshUpdateControls");
        Check((string)gear.ToolTip=="Settings (v0.98 available)"&&dot.Visibility==Visibility.Visible,"live gear refresh");
        Check(dot.Width==6&&dot.Height==6&&((System.Windows.Media.SolidColorBrush)dot.Background).Color==Color.FromRgb(239,68,68),"red update dot");
        Check(label.Text=="Update to v0.98"&&button.Background==Bar.Mint&&label.Foreground==Bar.Dark,"live update offer");
        Set(bar,"background",BackgroundOperation.CheckingUpdate);Call(bar,"UpdateStatus","Checking…");
        Check(label.Text=="Checking…"&&button.Background!=Bar.Mint,"manual check takes precedence");
        Set(bar,"background",BackgroundOperation.None);Set(bar,"availableUpdateVersion",null);Call(bar,"UpdateStatus","Check for updates");
        Check(dot.Visibility==Visibility.Collapsed&&(string)gear.ToolTip=="Settings"&&label.Text=="Check for updates","cleared update offer");
        Call(bar,"CloseMenu");
        bar.SwitchMode(CaptureMode.Record);
        Set(s,"drag",s.CreateDrag(new Point(150,100)));
        Check(Get<SelectionDrag>(s,"drag").Kind==DragKind.Move,"move");
        Call(s,"UpdateDrag",new Point(-500,-500));
        Check(s.box.Location==Forms.SystemInformation.VirtualScreen.Location,"clamp");
        LoseCapture(s);
        s.SetMode(SelectionMode.PausedHandles,box);
        Set(s,"drag",s.CreateDrag(new Point(150,100)));
        Check(!s.IsDragging,"paused interior");
        Set(s,"drag",s.CreateDrag(a));
        drag=Get<SelectionDrag>(s,"drag");
        Check(drag.Kind==DragKind.Resize && drag.Edges==(ResizeEdges.Left|ResizeEdges.Top),"corner");
        Call(s,"UpdateDrag",new Point(30,30));
        Check(s.box.Width>box.Width && Get<SelectionMode>(s,"mode")==SelectionMode.PausedHandles,"paused resize");
        LoseCapture(s);
        s.SetMode(SelectionMode.Adjust,box);
        s.changed();
        Call(bar,"Options");
        Check(Get<DelayMenu>(bar,"menu")!=null,"open menu");
        var menu=Get<DelayMenu>(bar,"menu");
        Set(menu,"state",MenuState.Dismissing);
        var up=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){
            RoutedEvent=Mouse.PreviewMouseUpEvent
        };
        menu.RaiseEvent(up);
        Check(up.Handled && Get<DelayMenu>(bar,"menu")==null,"dismissal consumes mouse up");
        Check(s.box==box && bar.IsVisible,"dismissal preserves selection");
        Call(bar,"MicMenu");
        Check(Get<DelayMenu>(bar,"menu")!=null && Get<string>(bar,"openMenu")=="mic","open mic menu");
        Check(Get<MicProbe>(bar,"barProbe")==null,"bar probe paused while mic menu open");
        Call(bar,"CloseMenu");
        Check(Get<DelayMenu>(bar,"menu")==null && ((System.Collections.ICollection)Get<object>(bar,"menuProbes")).Count==0,"mic menu closes and cleans probes");
        Call(bar,"Options");
        Call(bar,"ConfirmSelection");
        expect(AppState.Delay);
        Check(Get<Selection>(bar,"sel")==null && Get<R>(bar,"captureBox")==box,"independent selection");
        Check(Get<DelayMenu>(bar,"menu")==null && Mouse.Captured==null,"menu released");
        Call(bar,"Cancel");
        expect(AppState.Idle);
        Check(Get<R>(bar,"captureBox").IsEmpty,"cancel clears box");
        var overlay=new LiveInkOverlay();
        Set(bar,"liveInk",overlay);
        Set(bar,"rec",FormatterServices.GetUninitializedObject(typeof(Recorder)));
        Set(bar,"state",AppState.Live);
        Call(bar,"SelectShape",InkShape.Box);
        Check(overlay.Tool.Active&&overlay.Cursor==Cursors.Cross&&overlay.Tool.Shape==InkShape.Box,"live shape enables drawing");
        Call(bar,"ToggleEraser");
        ClickSwatch(bar,"Blue");
        Check(!overlay.Tool.Erasing&&overlay.Tool.Shape==InkShape.Box
            &&Get<System.Windows.Media.Color>(overlay,"color").B==246,"blue swatch restores box");
        ClickSwatch(bar,"Red");
        Set(bar,"state",AppState.Paused);
        Call(bar,"ToggleDraw");
        Check(!overlay.Tool.Active&&overlay.Tool.Shape==InkShape.Box,"draw off passes clicks through and keeps shape");
        Call(bar,"SelectShape",InkShape.Freehand);
        Check(overlay.Tool.Active&&overlay.Cursor==Cursors.Pen,"paused freehand enables drawing");
        LiveTools(bar,overlay);
        MoveClosesPopups(bar);
        Call(bar,"Reset");
        ClipboardSession(bar,box);
        Gating(bar,box);
        // Model a drop that arrived before the background encoder finished.
        var pending=new MoveSession(box,true);
        pending.Drop.SetResult(box);
        Set(bar,"move",pending);
        Set(bar,"state",AppState.Moving);
        Set(bar,"grip",new RecordingGrip(()=>true,b=>{},b=>{}));
        Call(bar,"Pause");
        Check(pending.AfterMove==PostMoveAction.Pause,"bar queues pause");
        Call(bar,"Stop");
        Call(bar,"Pause");
        Check(pending.AfterMove==PostMoveAction.Stop,"bar preserves queued stop");
        Call(bar,"Reset");
        Check(Get<MoveSession>(bar,"move")==null,"reset clears move");
        bar.Begin();
        Check(Get<CaptureMode>(bar,"mode")==CaptureMode.Snap,"reset to snap");
        Set(bar,"saveLocationKind",SaveLocationKind.Custom);
        Set(bar,"customSaveFolder",Path.GetTempPath());
        s=Get<Selection>(bar,"sel");
        s.SetMode(SelectionMode.Adjust,box);s.changed();
        WaitClipboard(bar);
        Check(toast.IsVisible&&toast==Get<Window>(bar,"copyToast"),"reuse copy toast");
        s.StartDrag(s.CreateDrag(center));LoseCapture(s);
        ReadClipboard(bar).CopyPixels(sample,pixel,4,0);
        Check(pixel[2]>200,"ink before delayed recapture");
        Call(bar,"StartSnapDelay",5);
        expect(AppState.Delay);
        Check(Get<R>(bar,"captureBox")==box&&!toast.IsVisible,"delay retains box and hides toast");
        Set(bar,"until",DateTime.UtcNow.AddSeconds(-1));Call(bar,"Tick");
        expect(AppState.Ready);
        s=Get<Selection>(bar,"sel");
        Check(s.SnapDrawMode&&s.box==box&&Get<R>(bar,"captureBox")==box,"delay restores box");
        ReadClipboard(bar).CopyPixels(sample,pixel,4,0);
        Check(pixel[2]==0&&toast.IsVisible,"delayed capture refreshes clipboard");
        Call(bar,"Cancel");
        Check(!toast.IsVisible,"cancel hides toast");
        bar.Begin();
        s=Get<Selection>(bar,"sel");
        s.SetMode(SelectionMode.Adjust,box);s.changed();
        Call(bar,"CopyAndDismiss");
        WaitClipboard(bar);
        expect(AppState.Idle);
        Check(toast.IsVisible,"Ctrl+C keeps toast after reset");
        var frame=new System.Windows.Threading.DispatcherFrame();
        var timeout=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
        timeout.Tick+=(sender,args)=>frame.Continue=false;
        DependencyPropertyChangedEventHandler hidden=(sender,args)=>{if(!toast.IsVisible)frame.Continue=false;};
        toast.IsVisibleChanged+=hidden;
        timeout.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        timeout.Stop();
        toast.IsVisibleChanged-=hidden;
        Check(!toast.IsVisible,"copy toast auto-hide");
        bar.Begin();
        s=Get<Selection>(bar,"sel");
        s.SetMode(SelectionMode.Adjust,box);s.changed();
        s.StartDrag(s.CreateDrag(center));LoseCapture(s);
        Call(bar,"DismissSnap");
        WaitClipboard(bar);
        expect(AppState.Idle);
        Check(!toast.IsVisible,"dismiss snap hides toast");
        ReadClipboard(bar).CopyPixels(sample,pixel,4,0);
        Check(pixel[2]>200,"dismiss snap keeps annotated clipboard");
        bar.Begin();
        s=Get<Selection>(bar,"sel");
        s.SetMode(SelectionMode.Adjust,box);s.changed();
        Call(bar,"ConfirmSelection");
        Check(!toast.IsVisible,"save hides toast");
        var png=Get<string>(bar,"last");
        try{
            using(var image=System.Drawing.Image.FromFile(png))Check(image.Size==box.Size&&png.EndsWith(".png"),"save snap");
        }finally{File.Delete(png);}
        expect(AppState.Idle);
        Check(!bar.IsVisible && Get<Selection>(bar,"sel")==null,"reset windows");
    }
    static void MicHelpers(){
        Check(AudioDevices.ToMeterLevel(0f)==0,"meter silence");
        Check(AudioDevices.ToMeterLevel(0.1f)>0.4 && AudioDevices.ToMeterLevel(0.1f)<0.8,"meter speech range");
        Check(AudioDevices.ToMeterLevel(1.0f)==1.0,"meter full scale");
        var pcm16=new byte[4];
        BitConverter.GetBytes((short)16384).CopyTo(pcm16,0);
        BitConverter.GetBytes((short)-8192).CopyTo(pcm16,2);
        float p16=AudioDevices.MeasurePeak(pcm16,4,new WaveFormat(48000,16,1));
        Check(Math.Abs(p16-0.5f)<0.01f,"pcm16 peak");
        var f32=BitConverter.GetBytes(-0.25f);
        float pf=AudioDevices.MeasurePeak(f32,4,WaveFormat.CreateIeeeFloatWaveFormat(48000,1));
        Check(Math.Abs(pf-0.25f)<0.001f,"float32 peak");
        var b=(Bar)FormatterServices.GetUninitializedObject(typeof(Bar));
        string tmp=Path.Combine(Path.GetTempPath(),"sniprec-mic-pref-"+Guid.NewGuid().ToString("N")+".txt");
        try{
            Set(b,"settingsFile",tmp);
            Set(b,"mic",true);Set(b,"system",false);Set(b,"cursor",true);Set(b,"fps",60);Set(b,"delay",3);Set(b,"showTray",true);
            Set(b,"micId","{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}");
            string custom=Path.GetFullPath("test-output/folder, with comma");
            Set(b,"saveLocationKind",SaveLocationKind.Custom);Set(b,"customSaveFolder",custom);
            Set(b,"snapCursor",true);
            Set(b,"hotkeyMods",1u);Set(b,"hotkeyVk",120u);
            Call(b,"SaveSettings");
            var b2=(Bar)FormatterServices.GetUninitializedObject(typeof(Bar));
            Set(b2,"settingsFile",tmp);
            Call(b2,"LoadSettings");
            Check(Get<string>(b2,"micId")=="{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}","micId round-trip");
            Check(Recorder.Folder==custom&&Get<SaveLocationKind>(b2,"saveLocationKind")==SaveLocationKind.Custom,"comma-safe folder");
            Check(Get<uint>(b2,"hotkeyMods")==1&&Get<uint>(b2,"hotkeyVk")==120,"saved shortcut");
            Check(Get<bool>(b2,"snapCursor"),"snap pointer round-trip");
            File.WriteAllLines(tmp,new[]{"True,False,True,60,3,True,,Custom,1,120",custom});
            Call(b2,"LoadSettings");
            Check(!Get<bool>(b2,"snapCursor")&&Get<bool>(b2,"cursor")&&Recorder.Folder==custom,"legacy independent pointer defaults");
            Set(b,"saveLocationKind",SaveLocationKind.Downloads);Call(b,"SaveSettings");Call(b2,"LoadSettings");
            Check(Recorder.Folder==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"),"downloads");
            // Verify backwards compatibility with legacy 6-field settings.txt
            File.WriteAllText(tmp,"True,False,True,30,0,True");
            Call(b2,"LoadSettings");
            Check(Get<string>(b2,"micId")=="","legacy settings default micId");
            Check(Recorder.Folder==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Snaps"),"legacy folder");
            File.WriteAllText(tmp,"True,False,True,30,0,True,device");Call(b2,"LoadSettings");
            Check(Get<string>(b2,"micId")=="device","seven fields");
            File.WriteAllText(tmp,"False,True,True,60,5");Call(b2,"LoadSettings");
            Check(Get<int>(b2,"fps")==60&&Get<bool>(b2,"showTray"),"five fields");
            File.WriteAllText(tmp,"invalid,settings");
            Call(b2,"LoadSettings");
            Check(!string.IsNullOrEmpty(Get<string>(b2,"startupWarning"))&&Get<int>(b2,"fps")==30,"invalid settings warning and defaults");
            Check(File.ReadAllText(tmp+".bak")=="invalid,settings","invalid settings backup");
        }finally{File.Delete(tmp);File.Delete(tmp+".bak");}
    }
    static void Errors(){
        var track=(AudioTrack)FormatterServices.GetUninitializedObject(typeof(AudioTrack));
        var first=new IOException("write failure");
        Call(track,"RecordFailure",first);
        Call(track,"RecordFailure",new Exception("stop failure"));
        Check(Get<Exception>(track,"failure")==first,"first audio error preserved");

        Check(Updater.ParseReleaseTag("v1.2.0")==new Version(1,2,0),"valid release");
        foreach(string tag in new string[]{null,"bad"}){
            try{Updater.ParseReleaseTag(tag);throw new Exception("accepted invalid release");}
            catch(IOException ex){Check(ex.Message.Contains("invalid version tag"),"invalid release");}
        }
        string folder=Recorder.Folder;
        Recorder.Folder=Path.GetTempPath();
        var recorder=new Recorder();
        try{
            var segments=Get<System.Collections.Generic.List<SegmentRecord>>(recorder,"segments");
            segments.Add(new SegmentRecord{AudioCount=2});
            File.WriteAllText(Path.Combine(recorder.dir,"0s.wav"),"");
            try{recorder.Save();throw new Exception("accepted missing WAV");}
            catch(FileNotFoundException ex){Check(ex.Message.Contains("segment 0, found 1"),"missing WAV");}
            string exe=Path.Combine(recorder.dir,"test.exe");
            Updater.CleanupOld(exe);
            Check(!File.Exists(exe+".old"),"absent old executable");
            using(File.Create(exe+".old")){
                try{Updater.CleanupOld(exe);throw new Exception("ignored locked executable");}
                catch(IOException){Check(File.Exists(exe+".old"),"locked old executable");}
            }
            string ff=Recorder.FindFfmpeg();
            Check(ff==null||File.Exists(ff),"FindFfmpeg returns null or existing exe");
            var ffField=typeof(Recorder).GetField("ffmpegPath",BindingFlags.Static|BindingFlags.NonPublic);
            string bogus=Path.Combine(recorder.dir,"missing-ffmpeg.exe");
            ffField.SetValue(null,bogus);
            string ff2=Recorder.FindFfmpeg();
            Check(ff2!=bogus&&(ff2==null||File.Exists(ff2)),"FindFfmpeg invalidates stale cached path");
        }finally{Recorder.Folder=folder;Directory.Delete(recorder.dir,true);}
    }
    [STAThread] static int Main(){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        try{
            Tiers();Moves();Audio();Errors();MicHelpers();Grip();Annotations();ColorMath();ClipboardStates();Lifecycle();
            Console.WriteLine("PASS: "+checks+" checks");
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{app.Shutdown();}
    }
}
