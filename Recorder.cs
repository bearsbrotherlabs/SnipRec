#define TRACE
using NAudio.CoreAudioApi;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using R = System.Drawing.Rectangle;

class MicDevice {
    public string Id;
    public string Name;
    public bool IsDefault;
}

static class AudioDevices {
    public static List<MicDevice> ListMics(){
        var list=new List<MicDevice>();
        using(var enumerator=new MMDeviceEnumerator()){
            MMDevice def=null;
            try{def=enumerator.GetDefaultAudioEndpoint(DataFlow.Capture,Role.Multimedia);}
            catch(COMException ex){if(ex.ErrorCode!=NotFound)throw;}
            string defaultId;
            using(def)defaultId=def==null?null:def.ID;
            foreach(var d in enumerator.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active)){
                using(d)list.Add(new MicDevice{Id=d.ID,Name=d.FriendlyName,IsDefault=d.ID==defaultId});
            }
        }
        return list;
    }
    const int NotFound=unchecked((int)0x80070490);
    public static MMDevice ResolveMic(string micId){
        bool fellBack;
        return ResolveMic(micId,out fellBack);
    }
    public static MMDevice ResolveMic(string micId,out bool fellBack){
        fellBack=false;
        using(var enumerator=new MMDeviceEnumerator()){
            if(!string.IsNullOrEmpty(micId)){
                MMDevice dev=null;
                try{dev=enumerator.GetDevice(micId);}
                catch(COMException ex){if(ex.ErrorCode!=NotFound)throw;}
                if(dev!=null){
                    try{if(dev.State==DeviceState.Active)return dev;}
                    catch{dev.Dispose();throw;}
                    dev.Dispose();
                }
                fellBack=true;
            }
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture,Role.Multimedia);
        }
    }
    public static float MeasurePeak(byte[] buffer,int bytesRecorded,WaveFormat fmt){
        if(bytesRecorded<=0 || fmt==null)return 0f;
        float peak=0f;
        if(fmt.Encoding==WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample==32){
            for(int i=0;i+3<bytesRecorded;i+=4){
                float v=Math.Abs(BitConverter.ToSingle(buffer,i));
                if(v>peak)peak=v;
            }
        }else if(fmt.BitsPerSample==16){
            for(int i=0;i+1<bytesRecorded;i+=2){
                float v=Math.Abs(BitConverter.ToInt16(buffer,i)/32768f);
                if(v>peak)peak=v;
            }
        }else if(fmt.BitsPerSample==24){
            for(int i=0;i+2<bytesRecorded;i+=3){
                int s=(buffer[i]|(buffer[i+1]<<8)|((sbyte)buffer[i+2]<<16));
                float v=Math.Abs(s/8388608f);
                if(v>peak)peak=v;
            }
        }else if(fmt.BitsPerSample==32){
            for(int i=0;i+3<bytesRecorded;i+=4){
                float v=Math.Abs(BitConverter.ToInt32(buffer,i)/2147483648f);
                if(v>peak)peak=v;
            }
        }
        return peak>1f?1f:peak;
    }
    public static double ToMeterLevel(float peak){
        if(peak<=0.0005f)return 0;
        double db=20.0*Math.Log10(peak);
        double norm=(db+52.0)/50.0;
        return norm<0?0:(norm>1?1:norm);
    }
}

class MicProbe:IDisposable {
    MMDevice device;
    WasapiCapture capture;
    volatile float peak;
    volatile bool failed;
    volatile string error;
    public string Error {get{return error;}}
    public Task Disposing {get;private set;}
    int disposed;
    public bool Failed {get{return failed;}}
    public float ConsumePeak(){
        float p=peak;
        peak=0f;
        return p;
    }
    public MicProbe(string micId){
        try {
            device=AudioDevices.ResolveMic(micId);
            capture=new WasapiCapture(device);
            var fmt=capture.WaveFormat;
            capture.DataAvailable+=(s,e)=>{
                float p=AudioDevices.MeasurePeak(e.Buffer,e.BytesRecorded,fmt);
                if(p>peak)peak=p;
            };
            capture.RecordingStopped+=(s,e)=>{if(e.Exception!=null){error=e.Exception.Message;failed=true;}};
            capture.StartRecording();
        } catch(Exception ex){
            error=ex.Message;
            failed=true;
            Dispose();
        }
    }
    public void Dispose(){
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        var cap=capture;capture=null;
        var dev=device;device=null;
        if(cap==null && dev==null)return;
        Disposing=Task.Run(()=>{
            try{if(cap!=null)cap.StopRecording();}catch(Exception ex){Trace.WriteLine(ex);}
            try{if(cap!=null)cap.Dispose();}catch(Exception ex){Trace.WriteLine(ex);}
            try{if(dev!=null)dev.Dispose();}catch(Exception ex){Trace.WriteLine(ex);}
        });
    }
}

class AudioTrack {
    MMDevice ownedDevice;
    IWaveIn source;
    WaveFileWriter writer;
    ManualResetEventSlim done = new ManualResetEventSlim();
    Exception failure;
    void RecordFailure(Exception ex){Interlocked.CompareExchange(ref failure,ex,null);}
    public bool FellBack {get;private set;}
    Stopwatch clock;
    public AudioTrack(bool system,string file, Stopwatch timer,string micId=null) {
        clock=timer;
        if(system){
            source=new WasapiLoopbackCapture();
        }else{
            bool fellBack;
            ownedDevice=AudioDevices.ResolveMic(micId,out fellBack);
            FellBack=fellBack;
            source=new WasapiCapture(ownedDevice);
        }
        try {
            writer=new WaveFileWriter(file,source.WaveFormat);
            source.DataAvailable+=(s,e)=>{
                try {
                    // Loopback sends no packets during silence. Restore those gaps.
                    var fmt=source.WaveFormat;
                    long missing=(long)(clock.Elapsed.TotalSeconds*fmt.AverageBytesPerSecond)-writer.Length-e.BytesRecorded;
                    if(missing>0 && (writer.Length==0 || missing>fmt.AverageBytesPerSecond/12)) {
                        missing-=missing%fmt.BlockAlign;
                        byte[] zero=new byte[fmt.BlockAlign*4096];
                        while(missing>0) {
                            int count=(int)Math.Min(zero.Length,missing);
                            writer.Write(zero,0,count); missing-=count;
                        }
                    }
                    writer.Write(e.Buffer,0,e.BytesRecorded);
                } catch(Exception ex){
                    RecordFailure(ex);
                    try{source.StopRecording();}catch(Exception stopEx){Trace.WriteLine(stopEx);}
                }
            };
            source.RecordingStopped+=(s,e)=>{if(e.Exception!=null)RecordFailure(e.Exception);done.Set();};
            source.StartRecording();
        } catch {source.Dispose();if(ownedDevice!=null)ownedDevice.Dispose();if(writer!=null)writer.Dispose();throw;}
    }
    bool stopped;
    public void Stop(){
        if(stopped)return;
        stopped=true;
        try{
            source.StopRecording();
            if(!done.Wait(5000))RecordFailure(new Exception("Audio device timed out."));
        }catch(Exception ex){RecordFailure(ex);}
        try{source.Dispose();}catch(Exception ex){RecordFailure(ex);}
        try{if(ownedDevice!=null)ownedDevice.Dispose();}catch(Exception ex){RecordFailure(ex);}
        try{writer.Dispose();}catch(Exception ex){RecordFailure(ex);}
        var error=Interlocked.CompareExchange(ref failure,null,null);
        if(error!=null)throw error;
    }
}
enum CaptureTier { DdaNvenc, DdaX264, GdiX264 }

class SegmentRecord {
    public System.Drawing.Size Size;
    public string Encoder;
    public double AudioOffset;
    public int AudioCount;
    public TimeSpan Elapsed;
}

class Recorder {
    public static string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"SnipRec");
    public string dir;
    static CaptureTier maxTier=CaptureTier.DdaNvenc;
    readonly List<SegmentRecord> segments=new List<SegmentRecord>();
    ActiveSegment current;
    TimeSpan previous;
    public TimeSpan Elapsed {get{return previous+(current!=null?current.Elapsed:TimeSpan.Zero);}}
    public bool Exited {get{return current!=null && current.Exited;}}

    internal static void DowngradeTier(CaptureTier failed){
        if(failed==CaptureTier.DdaX264)maxTier=CaptureTier.GdiX264;
        else if(failed==CaptureTier.DdaNvenc && maxTier==failed)maxTier=CaptureTier.DdaX264;
    }
    public Recorder(){
        Directory.CreateDirectory(Folder);
        dir=Directory.CreateDirectory(Path.Combine(Folder,".session-"+Guid.NewGuid().ToString("N"))).FullName;
    }
    public string StartWarning {get;private set;}
    public string CleanupWarning {get;private set;}
    readonly object logLock=new object();
    void Log(string line){
        lock(logLock){
            try{File.AppendAllText(Path.Combine(dir,"errors.txt"),line+Environment.NewLine);}
            catch(IOException ex){Trace.WriteLine(ex);}
            catch(UnauthorizedAccessException ex){Trace.WriteLine(ex);}
        }
    }
    static string ffmpegPath;
    // Looks next to SnipRec, on the live Machine/User PATH (so a fresh install counts without a restart),
    // and in winget's Links and Gyan.FFmpeg package folders (per-user and machine-wide).
    public static string FindFfmpeg(){
        if(ffmpegPath!=null&&File.Exists(ffmpegPath))return ffmpegPath;
        ffmpegPath=null;
        var dirs=new List<string>{AppDomain.CurrentDomain.BaseDirectory};
        foreach(var scope in new[]{EnvironmentVariableTarget.Process,EnvironmentVariableTarget.User,EnvironmentVariableTarget.Machine}){
            string path=null;
            try{path=Environment.GetEnvironmentVariable("PATH",scope);}catch(System.Security.SecurityException){}
            if(path!=null)dirs.AddRange(path.Split(';'));
        }
        var roots=new[]{
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Microsoft\WinGet"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WinGet")
        };
        foreach(var root in roots)dirs.Add(Path.Combine(root,"Links"));
        foreach(var dir in dirs){
            string d=Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'));
            if(d.Length==0)continue;
            try{string exe=Path.Combine(d,"ffmpeg.exe");if(File.Exists(exe))return ffmpegPath=exe;}
            catch(ArgumentException){}
        }
        foreach(var root in roots){
            try{
                string packages=Path.Combine(root,"Packages");
                if(!Directory.Exists(packages))continue;
                foreach(var pkg in Directory.GetDirectories(packages,"Gyan.FFmpeg*"))
                    foreach(var exe in Directory.GetFiles(pkg,"ffmpeg.exe",SearchOption.AllDirectories))return ffmpegPath=exe;
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return null;
    }
    class EncoderProcess:Process {
        public readonly Queue<string> Tail=new Queue<string>();
    }
    EncoderProcess Run(string args,Action<string> observe=null){
        var info=new ProcessStartInfo(FindFfmpeg()??"ffmpeg.exe","-hide_banner -nostats -loglevel "+((observe!=null)?"info ":"error ")+args){
            WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardError=true
        };
        var p=new EncoderProcess{StartInfo=info};
        try {p.Start();}
        catch(System.ComponentModel.Win32Exception ex){
            p.Dispose();
            if(ex.NativeErrorCode!=2 && ex.NativeErrorCode!=3)throw;
            throw new FileNotFoundException("SnipRec could not find ffmpeg.exe. Press Record again to install it, or add FFmpeg's bin folder to PATH.",ex);
        }
        p.ErrorDataReceived+=(s,e)=>{
            if(observe!=null)observe(e.Data);
            if(string.IsNullOrWhiteSpace(e.Data))return;
            lock(p.Tail){
                if(p.Tail.Count==5)p.Tail.Dequeue();
                p.Tail.Enqueue(e.Data);
            }
            Log(e.Data);
        };
        p.BeginErrorReadLine();
        return p;
    }
    static void Finish(EncoderProcess p){
        using(p){
            if(!p.WaitForExit(120000)){p.Kill();throw new Exception("Encoder timed out.");}
            p.WaitForExit();
            if(p.ExitCode!=0){
                string last="exit code "+p.ExitCode;
                lock(p.Tail)foreach(string line in p.Tail)last=line;
                throw new Exception("FFmpeg failed: "+last+"\nCheck errors.txt in the session folder.");
            }
        }
    }
    class ActiveSegment {
        readonly Stopwatch clock=new Stopwatch();
        readonly List<AudioTrack> tracks=new List<AudioTrack>();
        readonly System.Drawing.Size size;
        CaptureTier tier=CaptureTier.GdiX264;
        readonly Recorder owner;
        EncoderProcess video;
        double firstFrame,segmentEpoch,ddaOffset;
        public TimeSpan Elapsed {get{return clock.Elapsed;}}
        public bool Exited {get{return video.HasExited;}}

        void ObserveGdi(string line){
            if(line==null || !line.Contains("Duration:"))return;
            // gdigrab reports Unix seconds before timestamp normalization.
            var match=System.Text.RegularExpressions.Regex.Match(line,@"start:\s*(\d+\.\d+)");
            if(match.Success)firstFrame=double.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);
        }
        void DowngradeTier(CaptureTier failed){
            owner.Log("Downgrading capture tier from "+failed);
            Recorder.DowngradeTier(failed);
        }
        bool TryStartDda(string args,bool measure){
            // Each attempt owns its signal. Drain failed attempts before measuring the next.
            var ddaReady=new TaskCompletionSource<bool>();
            ddaOffset=-1;
            video=owner.Run(args,line=>{
                bool output=line!=null && line.Contains("Output #0,");
                if(measure && ddaOffset<0 && line!=null && (line.Contains("Duration:") || output))
                    ddaOffset=clock.Elapsed.TotalSeconds;
                if(output || line==null)ddaReady.TrySetResult(output);
            });
            bool ready=ddaReady.Task.Wait(2000);
            if(!ready){
                owner.Log("ddagrab timed out after 2000ms");
                if(!video.HasExited)video.Kill();
            }else if(ddaReady.Task.Result && !video.HasExited)return true;
            video.WaitForExit();
            video.Dispose();
            video=null;
            return false;
        }
        public ActiveSegment(Recorder owner,int parts,R r,int fps,bool cursor,bool system,bool mic,string micId=null){
            this.owner=owner;
            size=r.Size;
            var dir=owner.dir;
            segmentEpoch=(DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;
            clock.Restart();

            try{
                if(system)tracks.Add(new AudioTrack(true,Path.Combine(dir,parts+"s.wav"),clock));
                if(mic){
                    var track=new AudioTrack(false,Path.Combine(dir,parts+"m.wav"),clock,micId);
                    tracks.Add(track);
                    if(track.FellBack)owner.StartWarning="Selected microphone is unavailable; using Windows default microphone.";
                }
                bool measure=tracks.Count>0;
                R primary=System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                if(maxTier!=CaptureTier.GdiX264 && primary.Contains(r)){
                    int lx=r.X-primary.X, ly=r.Y-primary.Y;
                    string ddaBase=string.Format(CultureInfo.InvariantCulture,
                        "ddagrab=output_idx=0:framerate={0}:offset_x={1}:offset_y={2}:video_size={3}x{4}:draw_mouse={5}",
                        fps,lx,ly,r.Width,r.Height,cursor?1:0);
                    // Tier 1: zero-copy GPU capture + NVENC encode when available and above NVENC min dimensions.
                    if(maxTier==CaptureTier.DdaNvenc && r.Width>=160 && r.Height>=64){
                        if(!TryStartDda("-y -f lavfi -i \""+ddaBase+"\" -an -c:v h264_nvenc -preset p1 -rc vbr -cq 20 -r "+fps+" "+parts+".mkv",measure)){
                            DowngradeTier(CaptureTier.DdaNvenc);
                        }else tier=CaptureTier.DdaNvenc;
                    }
                    // Tier 2: GPU capture + CPU libx264 encode.
                    if(video==null){
                        if(!TryStartDda("-y -f lavfi -i \""+ddaBase+",hwdownload,format=bgra\" -an -c:v libx264 -preset ultrafast -crf 18 -pix_fmt yuv420p -r "+fps+" "+parts+".mkv",measure)){
                            DowngradeTier(CaptureTier.DdaX264);
                        }else tier=CaptureTier.DdaX264;
                    }
                }
                // Tier 3: universal gdigrab fallback (cross-monitor, secondary display, or no DDA).
                if(video==null){
                    video=owner.Run("-y -f gdigrab -framerate "+fps+" -draw_mouse "+(cursor?1:0)+
                        " -offset_x "+r.X+" -offset_y "+r.Y+" -video_size "+r.Width+"x"+r.Height+
                        " -i desktop -an -c:v libx264 -preset ultrafast -crf 18 -pix_fmt yuv420p -r "+fps+" "+parts+".mkv",measure?(Action<string>)ObserveGdi:null);
                }
            }catch{foreach(var t in tracks)try{t.Stop();}catch(Exception ex){owner.Log(ex.ToString());} throw;}
        }
        public SegmentRecord Stop(){
            clock.Stop();
            var errors=new List<Exception>();
            try{if(!video.HasExited)video.StandardInput.WriteLine("q");}catch(IOException ex){owner.Log(ex.Message);}
            foreach(var t in tracks)try{t.Stop();}catch(Exception ex){errors.Add(ex);}
            try{Finish(video);}catch(Exception ex){errors.Insert(0,ex);}
            if(errors.Count==1)throw errors[0];
            if(errors.Count>1)throw new AggregateException(errors[0].Message,errors);
            double offset=tier==CaptureTier.GdiX264 ? firstFrame-segmentEpoch : ddaOffset;
            if(tracks.Count>0 && (offset<=0 || offset>=Elapsed.TotalSeconds))
                owner.Log("Warning: AudioOffset fell back to 0 (measured "+offset+"s, elapsed "+Elapsed.TotalSeconds+"s)");
            return new SegmentRecord{
                Size=size,Encoder=tier==CaptureTier.DdaNvenc?"nvenc":"x264",
                AudioOffset=offset>0 && offset<Elapsed.TotalSeconds ? offset : 0,
                AudioCount=tracks.Count,Elapsed=Elapsed
            };
        }
    }

    public void Start(R r,int fps,bool cursor,bool system,bool mic,string micId=null){
        if(current!=null)throw new InvalidOperationException("Already recording.");
        StartWarning=null;
        current=new ActiveSegment(this,segments.Count,r,fps,cursor,system,mic,micId);
    }
    public void End(){
        if(current==null)return;
        var segment=current;
        current=null;
        var record=segment.Stop();
        previous+=record.Elapsed;
        segments.Add(record);
    }
    public string Save(){
        int width=0,height=0;
        foreach(var segment in segments){
            var size=segment.Size;
            width=Math.Max(width,size.Width);
            height=Math.Max(height,size.Height);
        }
        bool resized=segments.Exists(s=>s.Size.Width!=width||s.Size.Height!=height);
        bool mixedEncoders=segments.Exists(s=>s.Encoder!=segments[0].Encoder);
        // Use one frame size and compatible H.264 stream parameters for the MP4.
        string videoOptions=resized
            ? "-vf \"pad="+width+":"+height+":(ow-iw)/2:(oh-ih)/2\" -c:v libx264 -preset ultrafast -crf 18 -pix_fmt yuv420p"
            : (mixedEncoders ? "-c:v libx264 -preset ultrafast -crf 18 -pix_fmt yuv420p" : "-c:v copy");
        var list=new List<string>();
        for(int i=0;i<segments.Count;i++){
            int audioCount=segments[i].AudioCount;
            var file=i+".mkv";
            if(audioCount>0){
                int found=0;
                string inputs="";
                string seek=" -ss "+segments[i].AudioOffset.ToString("F6",CultureInfo.InvariantCulture);
                foreach(string suffix in new[]{"s","m"}){
                    var name=i+suffix+".wav";
                    if(File.Exists(Path.Combine(dir,name))){inputs+=seek+" -i "+name;found++;}
                }
                if(found!=audioCount)throw new FileNotFoundException("Expected "+audioCount+" audio track(s) for segment "+i+", found "+found+" in "+dir);
                string mix=audioCount==2?"[1:a][2:a]amix=inputs=2:normalize=0,alimiter=limit=0.96,apad[a]":"[1:a]apad[a]";
                Finish(Run("-i "+file+inputs+" -filter_complex \""+mix+"\" -map 0:v -map \"[a]\" "+videoOptions+" -c:a aac -ar 48000 -ac 2 -shortest "+i+".mp4"));
                file=i+".mp4";
            }else if(resized || mixedEncoders){
                Finish(Run("-i "+file+" "+videoOptions+" -an "+i+".mp4"));
                file=i+".mp4";
            }
            list.Add("file '"+file+"'");
        }
        File.WriteAllLines(Path.Combine(dir,"clips.txt"),list);
        Finish(Run("-f concat -safe 0 -i clips.txt -c copy -movflags +faststart result.mp4"));
        string output=Path.Combine(Folder,"SnipRec "+DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff")+".mp4");
        File.Move(Path.Combine(dir,"result.mp4"),output);
        string warning="Saved MP4, but could not delete "+dir+": ";
        try{Directory.Delete(dir,true);}
        catch(IOException ex){CleanupWarning=warning+ex.Message;}
        catch(UnauthorizedAccessException ex){CleanupWarning=warning+ex.Message;}
        return output;
    }
}
