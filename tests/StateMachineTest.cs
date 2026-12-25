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
    static Rect FaceBounds(Window w){
        var face=(Controls.Border)w.Content;
        var origin=face.TranslatePoint(new Point(),w);
        return new Rect(w.Left+origin.X,w.Top+origin.Y,face.ActualWidth,face.ActualHeight);
    }
    static void Grip(){
        int drops=0,moves=0;
        bool accept=true;
        using(var g=new RecordingGrip(()=>accept,b=>moves++,b=>drops++)){
            var screen=Forms.Screen.PrimaryScreen.Bounds;
            var box=new R(screen.Left+100,screen.Top+100,160,120);
            using(var outline=new RecordingOutline(box)){
                outline.Show();g.MoveTo(box);
                outline.UpdateLayout();g.UpdateLayout();
                var ring=Get<Controls.Border>(outline,"ring");
                Check(ring.BorderBrush==Bar.Coral&&ring.Effect==Bar.OutlineBloom,"recording outline");
                foreach(Window overlay in new Window[]{outline,g}){
                    var clip=((Controls.Canvas)overlay.Content).Clip;
                    var inside=overlay.PointFromScreen(new Point(box.Left+80,box.Top+1));
                    Check(!clip.FillContains(inside)&&clip.FillContains(overlay.PointFromScreen(
                        new Point(box.Left+80,box.Top-1))),"recording glow excludes capture");
                }
                g.Hide();
            }
            var timer=Get<Forms.Timer>(g,"dragTimer");
            Check(Get<Controls.Border>(g,"pill").Effect==Bar.Bloom,"grip glow");
            for(int i=0;i<3;i++){
                Call(g,"BeginPress");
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
        const string release="{\"tag_name\":\"0.98\",\"assets\":[{\"name\":\"notes\"},{\"name\":\"SnapJaw.exe\"}]}";
        Check(Updater.AvailableVersion("0.97",release)=="v0.98","normalized update with executable");
        Check(Updater.AvailableVersion("0.98",release)==null,"current release");
        Check(Updater.AvailableVersion("0.99",release)==null,"older release");
        Check(Updater.AvailableVersion("0.97",release.Replace("SnapJaw.exe","other.exe"))==null,"missing executable");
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
        foreach(string code in new[]{"#E0F2FE","e0f2fe"})
            Check(ColorPickerPopover.TryHex(code,out parsed)&&parsed==Color.FromRgb(224,242,254),"ice white "+code);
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
        verify(Color.FromRgb(224,242,254));
        Check(field.Text=="#E0F2FE","quick pick formats hex");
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
        CheckShapeIcons(bar,gold);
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
    // Samples the rendered selection, then moves the box and checks which layers repaint.
    static void Layers(Selection s,bool snap){
        var box=s.box;
        var original=box;
        var screen=Forms.SystemInformation.VirtualScreen;
        var root=(Controls.Grid)s.Content;
        var baseLayer=Get<SelectionLayer>(s,"baseLayer");
        Func<int,int,byte[]> at=(x,y)=>{
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap(screen.Width,screen.Height,96*s.scale,96*s.scale,System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(root);
            var p=new byte[4];
            image.CopyPixels(new Int32Rect(x-screen.X,y-screen.Y,1,1),p,4,0);
            return p;
        };
        Func<R,byte[]> inside=r=>at(r.X+r.Width/2,r.Y+r.Height/2);
        Func<R,byte[]> outside=r=>at(r.Right+60,r.Bottom+60);
        Action<R,string> verify=(r,when)=>{
            byte[] i=inside(r),o=outside(r);
            // TestScreen is teal: BGR 128,128,0.
            if(snap)Check(i[0]==128&&i[3]==255&&o[0]<100&&o[3]==255,"snap crop clear and surroundings shaded "+when);
            else Check(i[3]==1&&o[3]==0x76,"record hole clear and surroundings shaded "+when);
        };
        s.UpdateLayout();verify(box,"before move");
        int repaints=0;
        var draw=Get<Action<System.Windows.Media.DrawingContext>>(baseLayer,"draw");
        Set(baseLayer,"draw",new Action<System.Windows.Media.DrawingContext>(d=>{repaints++;draw(d);}));
        var tool=s.SnapDrawMode;s.SnapDrawMode=false;
        double cx=(box.X+box.Width/2)/s.scale-s.Left,cy=(box.Y+box.Height/2)/s.scale-s.Top;
        Set(s,"drag",s.CreateDrag(new Point(cx,cy)));
        Call(s,"UpdateDrag",new Point(cx+200,cy+150));
        s.UpdateLayout();
        Check(s.box!=box,"layer test moved box");
        verify(s.box,"after move");
        Check(snap?repaints==0:repaints>0,"only the record shade repaints with the box");
        Set(baseLayer,"draw",draw);
        Call(s,"UpdateDrag",new Point(cx,cy));
        s.SnapDrawMode=tool;LoseCapture(s);
        Check(s.box==original,"layer test restored box");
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
    static Controls.Border ModeButton(Bar bar,CaptureMode mode){
        var pill=(Controls.Border)Get<Controls.StackPanel>(bar,"row").Children[0];
        return (Controls.Border)((Controls.StackPanel)pill.Child).Children[(int)mode];
    }
    static string ModeText(Controls.Border button){
        var line=((Controls.StackPanel)button.Child).Children;
        return ((Controls.TextBlock)line[line.Count-1]).Text;
    }
    static Controls.StackPanel MenuItems(Bar bar){
        return (Controls.StackPanel)((Controls.Border)Get<DelayMenu>(bar,"menu").Content).Child;
    }
    static void CheckShapeIcons(Bar bar,Color color){
        var rows=MenuItems(bar);
        var names=new[]{"Freehand (Pen)","Arrow","Box","Circle"};
        Check(rows.Children.Count==names.Length,"four drawing tools");
        for(int i=0;i<names.Length;i++){
            var line=(Controls.DockPanel)((Controls.Border)rows.Children[i]).Child;
            var icon=(Controls.Canvas)line.Children[0];
            var path=(System.Windows.Shapes.Path)icon.Children[icon.Children.Count-1];
            var check=(Controls.TextBlock)line.Children[1];
            Check(((System.Windows.Media.SolidColorBrush)path.Stroke).Color==color
                &&path.StrokeThickness==2&&!path.Data.Bounds.IsEmpty,"pen tint "+names[i]);
            Check(((Controls.TextBlock)line.Children[2]).Text==names[i]&&Controls.DockPanel.GetDock(check)==Controls.Dock.Right
                &&check.IsVisible==((InkShape)i==Get<Selection>(bar,"sel").Tool.Shape),"shape label and check "+names[i]);
        }
    }
    static Controls.TextBox EditDelay(Bar bar,bool snap,out Controls.Border action){
        Call(bar,snap?"SnapDelayMenu":"Options");
        var rows=MenuItems(bar).Children;
        Check(((Controls.Border)rows[rows.Count-3]).Height==1,"delay divider");
        Click(rows[rows.Count-2]);Pump();
        var editor=(Controls.StackPanel)rows[rows.Count-1];
        var field=(Controls.Border)editor.Children[0];
        var input=(Controls.TextBox)((Controls.StackPanel)field.Child).Children[0];
        action=(Controls.Border)editor.Children[1];
        Check(field.CornerRadius.TopLeft==8&&action.CornerRadius.TopLeft==8&&action.Background==Bar.Mint
            &&((Controls.TextBlock)action.Child).Text==(snap?"Go":"Set"),"rounded delay controls");
        Check(input.SelectedText==input.Text&&input.Text.Length>0,"custom delay selects value");
        return input;
    }
    static void DelayKey(Controls.TextBox input,Key key){
        input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(input),Environment.TickCount,key){
            RoutedEvent=Keyboard.PreviewKeyDownEvent});
    }
    static void RecordDelays(Bar bar){
        string file=Get<string>(bar,"settingsFile");
        string temp=Path.GetTempFileName();
        int original=Get<int>(bar,"delay");
        try{
            Set(bar,"settingsFile",temp);
            Controls.Border action;
            var input=EditDelay(bar,false,out action);
            input.Text="300";Click(action);
            Check(Get<int>(bar,"delay")==300&&File.ReadAllLines(temp)[0].Split(',')[4]=="300","record saves custom delay");
            Call(bar,"Options");
            var rows=MenuItems(bar).Children;
            var trigger=(Controls.StackPanel)((Controls.Border)rows[rows.Count-2]).Child;
            Check(((Controls.TextBlock)trigger.Children[0]).Text=="\uE73E"
                &&((Controls.TextBlock)trigger.Children[1]).Text=="Custom (300s)","checked custom delay");
            Call(bar,"CloseMenu");
            input=EditDelay(bar,false,out action);
            input.Text="0";DelayKey(input,Key.Enter);
            Check(Get<int>(bar,"delay")==0,"record accepts zero");
        }finally{
            Set(bar,"settingsFile",file);Set(bar,"delay",original);File.Delete(temp);Call(bar,"Build");
        }
    }
    static void Click(UIElement target){
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){
            RoutedEvent=UIElement.MouseLeftButtonUpEvent});
    }
    static void Press(UIElement target,int clicks){
        var down=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){
            RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent};
        typeof(MouseButtonEventArgs).GetProperty("ClickCount").GetSetMethod(true).Invoke(down,new object[]{clicks});
        target.RaiseEvent(down);
        Click(target);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,[System.Runtime.InteropServices.Out] int[] rect);
    // Physical pixels: Window.Left reports either the requested value or the pixel-rounded one.
    static int LeftPixel(Window w){
        var rect=new int[4];
        GetWindowRect(Handle(w),rect);
        return rect[0];
    }
    static bool Near(double a,double b){return Math.Abs(a-b)<0.01;}
    static void MorphingPill(Bar bar){
        Action<AppState,CaptureMode,string> expect=(state,mode,label)=>
            Check(Get<AppState>(bar,"state")==state&&Get<CaptureMode>(bar,"mode")==mode,label);
        bar.Begin();
        int left=LeftPixel(bar);
        double rec=ModeButton(bar,CaptureMode.Record).ActualWidth;
        Check(ModeText(ModeButton(bar,CaptureMode.Record))=="Rec"&&ModeButton(bar,CaptureMode.Snap).Background==Bar.Mint,"snap active before box");
        Click(ModeButton(bar,CaptureMode.Record));
        expect(AppState.Selecting,CaptureMode.Record,"rec switches mode before box");
        var button=ModeButton(bar,CaptureMode.Record);
        Check(ModeText(button)=="Rec"&&button.Background==Bar.Mint&&button.Effect==Bar.Bloom,"rec highlighted before box");
        Check(LeftPixel(bar)==left&&Near(button.ActualWidth,rec),"left edge stable before box");
        Click(button);
        expect(AppState.Selecting,CaptureMode.Record,"rec without a box does not record");
        Click(ModeButton(bar,CaptureMode.Snap));
        expect(AppState.Selecting,CaptureMode.Snap,"snap switches back before box");
        Check(LeftPixel(bar)==left,"left edge restored before box");
        Call(bar,"Cancel");

        var area=Forms.Screen.PrimaryScreen.WorkingArea;
        var middle=new R(area.Left+area.Width/2-60,area.Top+100,120,80);
        ReadySnap(bar,middle);
        left=LeftPixel(bar);
        double k=Get<double>(bar,"dpiScale");
        Check(Math.Abs(left+bar.ActualWidth*k/2-(middle.Left+middle.Width/2))<=2,"new box centers toolbar");
        Check(ModeText(ModeButton(bar,CaptureMode.Record))=="Rec","snap mode keeps rec label with a box");
        double snapWidth=bar.ActualWidth;
        for(int i=0;i<2;i++){
            Click(ModeButton(bar,CaptureMode.Record));
            expect(AppState.Ready,CaptureMode.Record,"rec switches mode with a box");
            button=ModeButton(bar,CaptureMode.Record);
            Check(ModeText(button)=="Start"&&Near(button.ActualWidth,rec),"start keeps rec width");
            Check(!Near(bar.ActualWidth,snapWidth)&&LeftPixel(bar)==left,"left edge stable snap to rec");
            Click(ModeButton(bar,CaptureMode.Snap));
            expect(AppState.Ready,CaptureMode.Snap,"snap switches back from start");
            Check(ModeText(ModeButton(bar,CaptureMode.Record))=="Rec"&&LeftPixel(bar)==left,"left edge stable rec to snap");
        }
        var moved=new R(middle.X-100,middle.Y,middle.Width,middle.Height);
        var s=Get<Selection>(bar,"sel");
        s.SetMode(SelectionMode.Adjust,moved);s.changed();
        Check(Math.Abs(LeftPixel(bar)-(left-100))<=1,"moved box re-centers toolbar");
        bar.SwitchMode(CaptureMode.Record);
        button=ModeButton(bar,CaptureMode.Record);
        Press(button,2);
        expect(AppState.Ready,CaptureMode.Record,"double-click on rec does not start recording");
        Press(button,1);
        expect(AppState.Delay,CaptureMode.Record,"start begins recording");
        Call(bar,"Cancel");
        Check(Get<AppState>(bar,"placedState")==AppState.Idle,"reset clears toolbar anchor");
    }
    static void StableWidths(Bar bar,R box){
        Func<double> width=()=>{Call(bar,"Build");bar.UpdateLayout();return Bar.FaceSize(bar).Width;};
        var tool=Get<InkToolState>(bar,"tool");
        ReadySnap(bar,box);
        double expected=width();
        foreach(InkInteraction use in new[]{InkInteraction.Draw,InkInteraction.Erase})
            foreach(InkShape shape in Enum.GetValues(typeof(InkShape))){
                Call(bar,"SetTool",new InkToolState(use,shape));
                Check(Near(width(),expected),"shapes width "+use+" "+shape);
            }
        Call(bar,"SetTool",new InkToolState(InkInteraction.Erase,InkShape.Arrow));width();
        var shapeLine=(Controls.StackPanel)Get<Controls.Border>(bar,"shapesButton").Child;
        Check(((Controls.TextBlock)shapeLine.Children[0]).Text.StartsWith("Arrow"),"eraser keeps shape label");
        Call(bar,"SetTool",tool);
        Call(bar,"Cancel");

        bar.Begin();bar.SwitchMode(CaptureMode.Record);
        bool mic=Get<bool>(bar,"mic");int delay=Get<int>(bar,"delay");
        expected=width();
        foreach(bool on in new[]{false,true}){Set(bar,"mic",on);Check(Near(width(),expected),"mic width "+on);}
        foreach(int seconds in new[]{0,1,3,5,10}){Set(bar,"delay",seconds);Check(Near(width(),expected),"countdown width "+seconds);}
        Set(bar,"mic",mic);

        Set(bar,"state",AppState.Delay);
        Set(bar,"until",DateTime.UtcNow.AddSeconds(9.9));expected=width();
        Check(Get<Controls.TextBlock>(bar,"time").Text=="Starting in 10s","two-digit countdown");
        Set(bar,"until",DateTime.UtcNow.AddSeconds(8.9));Check(Near(width(),expected),"countdown digits width");
        Set(bar,"delay",delay);

        Set(bar,"rec",FormatterServices.GetUninitializedObject(typeof(Recorder)));
        Set(bar,"captureBox",box);
        Set(bar,"state",AppState.Live);expected=width();int left=LeftPixel(bar);double height=Bar.FaceSize(bar).Height;
        Set(bar,"state",AppState.Paused);
        Check(Near(width(),expected)&&LeftPixel(bar)==left,"pause keeps toolbar width and left edge");
        Set(bar,"state",AppState.Saving);width();
        Check(Near(Bar.FaceSize(bar).Height,height),"saving keeps toolbar height");
        Call(bar,"Reset");

        bar.Begin();Call(bar,"Settings");
        var menu=Get<DelayMenu>(bar,"menu");
        var items=(Controls.StackPanel)((Controls.Border)menu.Content).Child;
        var tabs=(Controls.Panel)((Controls.Border)items.Children[0]).Child;
        var bodies=(Controls.Grid)items.Children[2];
        var size=Bar.FaceSize(menu);
        Check(bodies.Children[0].Visibility==Visibility.Visible&&bodies.Children[1].Visibility==Visibility.Hidden,"settings tab first");
        Click(tabs.Children[1]);menu.UpdateLayout();
        Check(bodies.Children[0].Visibility==Visibility.Hidden&&bodies.Children[1].Visibility==Visibility.Visible
            &&Bar.FaceSize(menu)==size,"help tab keeps popup size");
        Call(bar,"CloseMenu");Call(bar,"Cancel");
    }
    static void ModeHandoff(Bar bar){
        bool original=Get<bool>(bar,"excluded");
        var clipboard=Get<ClipboardCopier>(bar,"clipboard");
        int copies=0;
        Set(bar,"clipboard",new ClipboardCopier(image=>copies++));
        bar.Begin();
        var box=R.Empty;
        foreach(string scenario in new[]{"empty","boxed","bar","overlay","menu","toast","stale"}){
            var snap=Get<Selection>(bar,"sel");
            if(scenario=="boxed"){
                box=new R(30,30,120,80);
                snap.SetMode(SelectionMode.Adjust,box);snap.changed();
            }
            var old=Get<FrozenScreen>(bar,"frozen");
            bool overlap=false;
            snap.Closing+=(sender,args)=>{
                var incoming=Get<Selection>(bar,"sel");
                overlap=incoming!=null&&incoming!=snap&&incoming.IsVisible&&Above(bar,incoming);
                bar.SwitchMode(CaptureMode.Snap);
            };
            bar.SwitchMode(CaptureMode.Record);
            var rec=Get<Selection>(bar,"sel");
            Check(overlap&&rec.AllowsTransparency&&rec.box==box&&old.BitmapSource==null,"Record overlap and re-entry "+scenario);
            Set(bar,"excluded",scenario!="bar");
            rec.Excluded=scenario!="overlay";
            if(scenario=="menu")Call(bar,"Options");
            if(scenario=="toast")Call(bar,"ShowCopyToast");
            bool visible=scenario=="empty"||scenario=="boxed"||scenario=="stale";
            bool barVisible=false,recVisible=false,closedAfterShow=false;
            int captures=0,before=copies;
            bool popupVisible=false;
            captureProbe=()=>{
                captures++;barVisible=bar.IsVisible;recVisible=rec.IsVisible;
                var toast=Get<Window>(bar,"copyToast");
                popupVisible=Get<DelayMenu>(bar,"menu")!=null||(toast!=null&&toast.IsVisible);
            };
            rec.Closing+=(sender,args)=>{
                var incoming=Get<Selection>(bar,"sel");
                closedAfterShow=incoming!=null&&incoming!=rec&&incoming.IsVisible;
            };
            bar.SwitchMode(CaptureMode.Snap);
            captureProbe=null;
            var next=Get<Selection>(bar,"sel");
            Check(captures==1&&!popupVisible&&barVisible==visible&&recVisible==visible,"capture visibility "+scenario);
            Check(closedAfterShow&&!next.AllowsTransparency&&Above(bar,next)&&next.box==box
                &&Get<FrozenScreen>(bar,"frozen")!=old&&next.SnapDrawMode==!box.IsEmpty,"Snap handoff "+scenario);
            Check(copies==before,"switch defers copy "+scenario);
            if(scenario=="stale")bar.SwitchMode(CaptureMode.Record);
            Pump();
            Check(copies==before+(box.IsEmpty||scenario=="stale"?0:1),"deferred session copy "+scenario);
        }
        Call(bar,"Cancel");
        Set(bar,"excluded",original);Set(bar,"clipboard",clipboard);
    }
    static Action captureProbe;
    static void Lifecycle(){
        var bar=new Bar(()=>{if(captureProbe!=null)captureProbe();return TestScreen();});
        ModeHandoff(bar);
        Action<AppState> expect=next=>Check(Get<AppState>(bar,"state")==next,"expected "+next);
        expect(AppState.Idle);
        bar.Begin();
        expect(AppState.Selecting);
        var initial=Get<FrozenScreen>(bar,"frozen");
        int recordDelay=Get<int>(bar,"delay");
        Controls.Border go;
        var input=EditDelay(bar,true,out go);
        DelayKey(input,Key.Escape);
        Check(Get<DelayMenu>(bar,"menu")==null,"escape closes editor");
        input=EditDelay(bar,true,out go);
        foreach(string invalid in new[]{"","0","301"}){
            input.Text=invalid;Click(go);
            Check(((Controls.Border)((Controls.StackPanel)input.Parent).Parent).BorderBrush==Bar.Coral
                &&Get<DelayMenu>(bar,"menu")!=null,"invalid snap delay "+invalid);
        }
        input.Text="3";DelayKey(input,Key.Enter);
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
        var glow=Get<System.Windows.Shapes.Rectangle>(s,"frame");
        var grips=Get<Controls.Border[]>(s,"handles");
        Check(glow.Effect==null&&Array.TrueForAll(grips,g=>g.Effect==null)&&glow.StrokeDashArray==null,"plain frame while dragging");
        Check(s.box.Width>=16 && s.box.Height>=16 && ((s.box.Width|s.box.Height)&1)==0,"even dimensions");
        expect(AppState.Ready);
        LoseCapture(s);
        Check(!s.IsDragging && bar.IsVisible,"lost capture restores toolbar");
        Check(glow.Effect==Bar.FrameBloom&&Array.TrueForAll(grips,g=>g.Effect==Bar.Bloom)
            &&glow.StrokeDashArray.Count==2&&glow.StrokeDashArray[0]==3&&glow.StrokeDashArray[1]==2,"glow and dashes return after drag");
        var box=s.box;
        Check(Get<R>(bar,"captureBox")==box,"box synchronized");
        Check(Get<CaptureMode>(bar,"mode")==CaptureMode.Snap&&s.SnapDrawMode,"default snap");
        PickerBehavior(bar,s);
        WaitClipboard(bar);
        var toast=Get<Window>(bar,"copyToast");
        Check(toast!=null&&toast.IsVisible&&!toast.ShowActivated&&toast.Topmost,"copy toast shown");
        double k=s.scale;
        var boxDip=new Rect(s.box.X/k,s.box.Y/k,s.box.Width/k,s.box.Height/k);
        var toastRect=FaceBounds(toast);
        Check(!toastRect.IntersectsWith(boxDip)&&!toastRect.IntersectsWith(FaceBounds(bar)),"toast clear of snap and toolbar");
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
        string snapSettings=Path.Combine(Path.GetTempPath(),"snapjaw-snap-pointer-"+Guid.NewGuid().ToString("N")+".txt");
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
        CheckShapeIcons(bar,Get<Color>(bar,"penColor"));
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
        Check(!s.AllowsTransparency&&s.Background==System.Windows.Media.Brushes.Black,"snap window opaque");
        var snapWindow=s;
        bar.SwitchMode(CaptureMode.Record);
        s=Get<Selection>(bar,"sel");
        Check(s!=snapWindow&&!snapWindow.IsVisible&&s.IsVisible&&s.AllowsTransparency,"record gets its own transparent window");
        Layers(s,false);
        Check(!toast.IsVisible,"record hides toast");
        Check(first.BitmapSource==null&&!s.SnapDrawMode&&!s.HasStrokes&&s.box==box,"record releases snap");
        var recordWindow=s;
        bar.SwitchMode(CaptureMode.Snap);
        s=Get<Selection>(bar,"sel");
        Check(s!=recordWindow&&!recordWindow.IsVisible&&s.IsVisible&&!s.AllowsTransparency,"snap gets its own opaque window");
        Layers(s,true);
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
        var toolbar=(Controls.Border)bar.Content;
        var settings=(Controls.Border)Get<DelayMenu>(bar,"menu").Content;
        Check(toolbar.Background.ToString()=="#FF06080C"&&settings.Background==toolbar.Background,"obsidian surfaces");
        Check(toolbar.BorderBrush.ToString()=="#FF2A3548"&&settings.BorderBrush==toolbar.BorderBrush,"ice borders");
        Check(Bar.Mint.ToString()=="#FFE0F2FE"&&Bar.Dark.ToString()=="#FF05070B","ice accent contrast");
        Check(Bar.Sky.ToString()=="#FF38BDF8"&&Bar.Coral.ToString()=="#FFFF4554","selection and record accents");
        var gear=Get<Controls.Border>(bar,"settingsGear");
        var dot=Get<Controls.Border>(bar,"updateDot");
        var button=Get<Controls.Border>(bar,"updateButton");
        var label=(Controls.TextBlock)button.Child;
        Check((string)gear.ToolTip=="Settings"&&dot.Visibility==Visibility.Collapsed,"ordinary settings gear");
        Check(Controls.ToolTipService.GetInitialShowDelay(gear)==250&&
            Controls.ToolTipService.GetBetweenShowDelay(button)==100,"toolbar and menu tooltip timing");
        var tip=new Controls.ToolTip{Content=gear.ToolTip};
        tip.ApplyTemplate();
        var tipFace=(Controls.Border)System.Windows.Media.VisualTreeHelper.GetChild(tip,0);
        Check(tipFace.Background==Bar.Surface&&tipFace.BorderBrush==Bar.Edge&&
            tipFace.BorderThickness==new Thickness(1)&&tipFace.CornerRadius==new CornerRadius(8)&&
            tipFace.Padding==new Thickness(8,5,8,5)&&tip.Foreground==Bar.Pale&&tip.FontSize==12,
            "Ice Bloom tooltip template");
        Check(label.Text=="Check for updates"&&button.Background.ToString()=="#FF0D1118","ordinary update button");
        Set(bar,"availableUpdateVersion","v0.98");Call(bar,"RefreshUpdateControls");
        Check((string)gear.ToolTip=="Settings (v0.98 available)"&&dot.Visibility==Visibility.Visible,"live gear refresh");
        Check(dot.Width==8&&dot.Height==8&&((System.Windows.Media.SolidColorBrush)dot.Background).Color==Color.FromRgb(239,68,68),"red update dot");
        Check(label.Text=="Update to v0.98"&&button.Background==Bar.Mint&&label.Foreground==Bar.Dark,"live update offer");
        Check(button.Effect==Bar.Bloom&&Bar.Bloom.IsFrozen&&Bar.Bloom.ShadowDepth==0&&
            Bar.Bloom.BlurRadius==14&&Bar.Bloom.Opacity==0.55&&Bar.Bloom.Color==Color.FromRgb(147,197,253),"ice update glow");
        Check(toolbar.Effect==Bar.SurfaceBloom&&settings.Effect==toolbar.Effect&&toolbar.Margin.Left>=Bar.SurfaceBloom.BlurRadius
            &&settings.Margin.Bottom>=20&&Bar.SurfaceBloom.IsFrozen,"padded surface glow");
        Check(gear.Background==Bar.Inset&&gear.BorderBrush==Bar.Edge&&gear.BorderThickness.Left==1,"recessed gear");
        Check(dot.Effect==Bar.AlertBloom&&Bar.AlertBloom.BlurRadius==8&&Bar.AlertBloom.Opacity==0.85,"update dot glow");
        Check(Get<System.Windows.Shapes.Rectangle>(s,"frame").Effect==Bar.FrameBloom&&Bar.FrameBloom.BlurRadius==16,"crop glow");
        foreach(var handle in Get<Controls.Border[]>(s,"handles"))Check(handle.Background==Bar.Mint&&handle.Effect==Bar.Bloom,"ice handle");
        Set(bar,"background",BackgroundOperation.CheckingUpdate);Call(bar,"UpdateStatus","Checking…");
        Check(label.Text=="Checking…"&&button.Background!=Bar.Mint,"manual check takes precedence");
        Set(bar,"background",BackgroundOperation.None);Set(bar,"availableUpdateVersion",null);Call(bar,"UpdateStatus","Check for updates");
        Check(dot.Visibility==Visibility.Collapsed&&(string)gear.ToolTip=="Settings"&&label.Text=="Check for updates","cleared update offer");
        Call(bar,"CloseMenu");
        bar.SwitchMode(CaptureMode.Record);
        s=Get<Selection>(bar,"sel");
        foreach(FrameworkElement element in Get<Controls.StackPanel>(bar,"row").Children)
            Check(element.Effect!=Bar.RecordBloom,"no separate record button");
        var recButton=ModeButton(bar,CaptureMode.Record);
        Check(recButton.Effect==Bar.RecordBloom&&recButton.Background.ToString()=="#29FF4554"&&recButton.BorderBrush==Bar.Coral,"record pill");
        var recLine=(Controls.StackPanel)recButton.Child;
        var play=(Controls.TextBlock)recLine.Children[0];
        Check(play.Text=="\uE768"&&play.Foreground==Bar.Coral&&play.Effect==Bar.RecordBloom&&ModeText(recButton)=="Start"&&
            ((Controls.TextBlock)recLine.Children[1]).Foreground.ToString()=="#FFFFE4E6","play icon and label");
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
        Check(Array.TrueForAll(Get<Controls.Border[]>(s,"handles"),g=>g.Effect==Bar.Bloom),"paused handles glow after resize");
        s.SetMode(SelectionMode.Adjust,box);
        s.changed();
        RecordDelays(bar);
        Call(bar,"Options");
        Check(Get<DelayMenu>(bar,"menu")!=null,"open menu");
        var menu=Get<DelayMenu>(bar,"menu");
        Check(((Controls.Border)menu.Content).Effect==Bar.SurfaceBloom,"delay glow");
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
        MorphingPill(bar);
        StableWidths(bar,box);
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
        string tmp=Path.Combine(Path.GetTempPath(),"snapjaw-mic-pref-"+Guid.NewGuid().ToString("N")+".txt");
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
