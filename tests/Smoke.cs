using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Diagnostics;
class Smoke {
 static Bar bar;
 static object Get(string name){return typeof(Bar).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(bar);}
 static void Call(string name){typeof(Bar).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(bar,null);}
 static void Snap(Window w,string file){
    w.UpdateLayout();
    var img=new RenderTargetBitmap((int)w.ActualWidth+1,(int)w.ActualHeight+1,96,96,PixelFormats.Pbgra32);
    img.Render(w);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
    using(var f=File.Create(file+".png"))png.Save(f);
 }
 static void Log(object msg){File.AppendAllText("test.log",msg+"\n");}
 [STAThread] static void Main(){
    File.WriteAllText("test.log","");
    try{
    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
    var sample=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Left=80,Top=80,Width=540,Height=380,Background=Brushes.Teal,Topmost=true,ShowInTaskbar=false};
    sample.Show();
    bar=new Bar();Recorder.Folder=Path.GetFullPath("test-output");bar.Begin();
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
      typeof(Bar).GetField("fps",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(bar,60);Call("Countdown");await Task.Delay(500);Log(Get("state"));await Task.Delay(1800);Log(Get("state"));Call("Pause");
      for(int i=0;i<50&&(AppState)Get("state")==AppState.Pausing;i++)await Task.Delay(100);
      Log(Get("state"));sample.Background=Brushes.OrangeRed;await Task.Delay(300);Call("Pause");await Task.Delay(1300);Log(Get("state"));Call("Stop");
      for(int i=0;i<60&&(AppState)Get("state")==AppState.Saving;i++)await Task.Delay(100);
      Log(Get("state"));      Log(Get("last"));
      var audio=new Recorder();
      File.Copy((string)Get("last"),Path.Combine(audio.dir,"0.mkv"));
      foreach(string name in new[]{"0s.wav","0m.wav"}){
        using(var w=new NAudio.Wave.WaveFileWriter(Path.Combine(audio.dir,name),NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000,2))){
           if(name=="0s.wav")for(int i=0;i<96000;i++)w.WriteSample((float)(0.2*Math.Sin(i*0.03)));
        }
      }
      var segments=(System.Collections.Generic.List<SegmentRecord>)typeof(Recorder).GetField("segments",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(audio);
      segments.Add(new SegmentRecord{Size=recordedBox.Size,Encoder="x264",AudioCount=2});
      Log(audio.Save());
    }catch(Exception ex){Log(ex);}
    app.Shutdown();
    }));app.Run();
    }catch(Exception ex){Log(ex);}
 }
}
