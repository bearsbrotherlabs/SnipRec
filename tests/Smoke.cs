using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.Threading.Tasks;
class Smoke {
 static Bar bar;
 static string outDir,logFile;
 static object Get(string name){return typeof(Bar).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(bar);}
 static void Call(string name){typeof(Bar).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(bar,null);}
 static void Check(bool ok,string label){if(!ok)throw new Exception("Smoke check failed: "+label);}
 static void Snap(Window w,string file){
    w.UpdateLayout();
    var img=new RenderTargetBitmap((int)w.ActualWidth+1,(int)w.ActualHeight+1,96,96,PixelFormats.Pbgra32);
    img.Render(w);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
    using(var f=File.Create(Path.Combine(outDir,file+".png")))png.Save(f);
 }
 static void Log(object msg){File.AppendAllText(logFile,msg+"\n");}
 [STAThread] static int Main(){
    outDir=Path.GetFullPath("test-output");
    Directory.CreateDirectory(outDir);
    logFile=Path.Combine(outDir,"smoke.log");
    File.WriteAllText(logFile,"");
    int exitCode=1;
    try{
    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
    var sample=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Left=80,Top=80,Width=540,Height=380,Background=Brushes.Teal,Topmost=true,ShowInTaskbar=false};
    sample.Show();
    bar=new Bar();Recorder.Folder=outDir;bar.Begin();
    bar.SwitchMode(CaptureMode.Record);
    app.Dispatcher.BeginInvoke(new Action(async ()=>{
    try{
      await Task.Delay(250);
      var sel=(Selection)Get("sel");Log(sel.scale+" "+sel.ActualWidth+" "+Get("excluded"));
      sel.SetMode(SelectionMode.Adjust,new System.Drawing.Rectangle((int)(100*sel.scale),(int)(100*sel.scale),400,240));
      Call("UpdateBox");
      var recordedBox=(System.Drawing.Rectangle)Get("captureBox");
      Snap(bar,"bar");Call("Options");Snap((DelayMenu)Get("menu"),"menu");Call("CloseMenu");
      typeof(Bar).GetField("delay",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(bar,1);
      typeof(Bar).GetField("fps",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(bar,60);
      Call("ToggleEraser");
      Call("Countdown");
      await Task.Delay(500);Log(Get("state"));
      await Task.Delay(1800);
      Check((AppState)Get("state")==AppState.Live,"expected Live after countdown");
      Check(!((InkToolState)Get("tool")).Active&&!((LiveInkOverlay)Get("liveInk")).Tool.Active,"recording starts click-through");
      Log(Get("state"));
      Call("Pause");
      for(int i=0;i<50&&(AppState)Get("state")==AppState.Pausing;i++)await Task.Delay(100);
      Check((AppState)Get("state")==AppState.Paused,"expected Paused");
      Log(Get("state"));
      sample.Background=Brushes.OrangeRed;await Task.Delay(300);
      Call("Pause");await Task.Delay(1300);
      Check((AppState)Get("state")==AppState.Live,"expected Live after resume");
      Log(Get("state"));
      Call("Stop");
      for(int i=0;i<60&&(AppState)Get("state")==AppState.Saving;i++)await Task.Delay(100);
      Check((AppState)Get("state")==AppState.Idle,"expected Idle after save");
      string saved=(string)Get("last");
      Check(!string.IsNullOrEmpty(saved)&&File.Exists(saved)&&new FileInfo(saved).Length>0,"recorded MP4 exists");
      Log(Get("state"));Log(saved);
      var audio=new Recorder();
      File.Copy(saved,Path.Combine(audio.dir,"0.mkv"));
      foreach(string name in new[]{"0s.wav","0m.wav"}){
        using(var w=new NAudio.Wave.WaveFileWriter(Path.Combine(audio.dir,name),NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000,2))){
           if(name=="0s.wav")for(int i=0;i<96000;i++)w.WriteSample((float)(0.2*Math.Sin(i*0.03)));
        }
      }
      var segments=(System.Collections.Generic.List<SegmentRecord>)typeof(Recorder).GetField("segments",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(audio);
      segments.Add(new SegmentRecord{Size=recordedBox.Size,Encoder="x264",AudioCount=2});
      string muxed=audio.Save();
      Check(!string.IsNullOrEmpty(muxed)&&File.Exists(muxed)&&new FileInfo(muxed).Length>0,"muxed MP4 exists");
      Log(muxed);
      Log("PASS");
      exitCode=0;
    }catch(Exception ex){Log(ex);}
    app.Shutdown();
    }));app.Run();
    }catch(Exception ex){Log(ex);}
    return exitCode;
 }
}
