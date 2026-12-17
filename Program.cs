using System;
using System.IO;
using System.Reflection;

// Entry point. NAudio.dll is embedded in SnipRec.exe as a resource so the app ships as a single file.
// A loose NAudio.dll next to the exe (older installs) still wins, since the runtime probes the folder first.
static class Program {
    const string NAudioResource="SnipRec.NAudio.dll";
    static Assembly naudio;

    [STAThread] static void Main(){
        AppDomain.CurrentDomain.AssemblyResolve+=ResolveEmbedded;
        Bar.Run();
    }

    static Assembly ResolveEmbedded(object sender,ResolveEventArgs args){
        if(new AssemblyName(args.Name).Name!="NAudio")return null;
        if(naudio!=null)return naudio;
        using(var stream=typeof(Program).Assembly.GetManifestResourceStream(NAudioResource)){
            if(stream==null)return null;
            using(var copy=new MemoryStream()){
                stream.CopyTo(copy);
                naudio=Assembly.Load(copy.ToArray());
            }
        }
        return naudio;
    }
}
