using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Diagnostics;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Threading;

internal static class Book3Restore {
    const string Tool="FwUpdater_v1p6_407_CAPI.exe", Dll="ControlLib.dll", Vector="CL09_0102.vec";
    const string Arguments="/cfg /f "+Vector;
    const string Marker="Book3-0102.attempt";
    const string Old="SDC4184", New="SDC4187", Identity="07-E7-06-1D-02-03-E6-07";
    const string OldHash="bf022e390670fe91a3778bc6e67b3060f9da8b61d91d7ed9ee3fef50614324b4";
    const string NewHash="bb7746564c132d145a95152fb404f78c0223ee4374a30ea479438133823bd2c5";
    const string McuHash="d20a1f44f9d04d3a98ccaf5858c5b11160392f3a47df85bae08af0b2957cedcd";
    const string DllHash="8f451b2bcbbeef54c44aa2149f4c83948bc7d162c44b11132f20081dbeedc832";
    const string ToolHash="78e524e30a07267b703b2771da3984d6e36116622bc4e0c82742618ae09e00c4";
    const string VecHash="93997ab5e9bb1295b7e651ef20f819e8e0abbb6636825c1d1d1a096ab011ae16";
    static readonly PanelVersions V1=PanelVersions.FromObservation("0203","010B",Identity), V2=PanelVersions.FromObservation("0203","0102",Identity);
    static string folder,work,dll;
    static byte[] oldBytes,newBytes,mcu,oldEdid,newEdid;
    static readonly List<FileStream> locks=new List<FileStream>();
    static bool attempted;
    static string observedLibrary;
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint state);
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus([Out] byte[] status);
    static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    static void Note(string s){
        Console.WriteLine(s);
        if(folder!=null)File.AppendAllText(Path.Combine(folder,"STATUS.txt"),DateTime.Now.ToString("s")+" "+s+Environment.NewLine);
    }
    static byte[] Resource(string id, string hash){
        using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream(id))
        using(var b=new MemoryStream()){
            s.CopyTo(b);var data=b.ToArray();Need(OledRead.Hash(data)==hash,"Wrong embedded "+id);return data;
        }
    }
    static void Validate(){
        oldBytes=Resource("baseline",OldHash);newBytes=Resource("candidate",NewHash);
        mcu=Resource("mcu",McuHash);McuExtraction.ValidateContainer(mcu,0x0203);
        Resource("worker",ToolHash);Resource("legacy",DllHash);
        byte[] vec=Resource("vector",VecHash);
        Need(vec.Length==30302 && DirectRestoreReview.EncodeStockImage(newBytes).SequenceEqual(vec),"Vector or padding mismatch");
        var a=new Config("original",oldBytes,".bin");var b=new Config("candidate",newBytes,".bin");
        oldEdid=a.ReadPrimaryEdid();newEdid=b.ReadPrimaryEdid();
        Need(a.Valid && b.Valid && a.Version==0x10B && b.Version==0x102 &&
             Config.EdidProduct(oldEdid)==Old && Config.EdidProduct(newEdid)==New &&
             a.Tail.SequenceEqual(b.Tail) && b.Tail.Length==616 && b.Tail.All(x=>x==255) &&
             Enumerable.Range(0,8192).Count(i=>oldBytes[i]!=newBytes[i])==109,"Unexpected image layout");
        Need(Arguments=="/cfg /f CL09_0102.vec","Invalid invocation");
    }
    static string Stage(string name,string resource,string digest){
        string p=Path.Combine(work,name);
        byte[] bytes=Resource(resource,digest);
        using(var f=new FileStream(p,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes,0,bytes.Length);f.Flush(true);}
        var pin=File.Open(p,FileMode.Open,FileAccess.Read,FileShare.Read);
        locks.Add(pin);Need(OledRead.Hash(pin)==digest,"Unexpected staged file "+name);
        return p;
    }
    static void ConsoleOnly(){
        Need(Process.GetCurrentProcess().SessionId==WTSGetActiveConsoleSessionId(),"Use the physical Book3 console.");
    }
    static void Ready(){
        ConsoleOnly();
        var power=new byte[12];
        Need(GetSystemPowerStatus(power) && power[0]==1 && power[2]>=30 && power[2]<=100 && (power[1]&132)==0,
            "Connect AC with at least 30% battery and keep the lid open.");
        foreach(string name in new[]{"OledFirmwareUpdater","FwUpdater_v1p6_407_CAPI","Book3Check","OledRead","Reader","Intel_PSR_Tool"})
            Need(Process.GetProcessesByName(name).Length==0,"Other panel tool running: "+name);
        Need(new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace>64000000,"Insufficient log space.");
    }
    static void Binding(DisplayTopology.Target t,string id){
        Need((id==Old||id==New) && t.Active && t.Available && t.Id==0x800050 &&
            t.AdapterPath.StartsWith(@"\\?\PCI#VEN_8086&DEV_A7A0&SUBSYS_C1CA144D&REV_04#",StringComparison.OrdinalIgnoreCase) &&
            t.MonitorPath.StartsWith(@"\\?\DISPLAY#"+id+@"#4&2d8bc9d&0&UID8388688#",StringComparison.OrdinalIgnoreCase),
            "Unexpected internal panel, GPU or connector.");
    }
    static string Active(){
        var paths=DisplayTopology.Read(true);
        string id=paths.Any(t=>t.MonitorPath.StartsWith(@"\\?\DISPLAY#SDC4187#",StringComparison.OrdinalIgnoreCase))?New:Old;
        Binding(IgclInventory.RequireBook3Target(paths,id),id);return id;
    }
    static byte[] CheckEdid(DisplayTopology.Target t,string id){
        Binding(t,id);
        byte[] bytes=WindowsPanelEdid.Read(t);
        Need(bytes.SequenceEqual(id==Old?oldEdid:newEdid),"Unexpected active display EDID.");
        return bytes;
    }
    static void First(string log){
        var rows=Regex.Matches(log,@"ctlGetDisplayProperties adapter (\d+) output (\d+) -> 0x([\dA-Fa-f]+), encoder 0x([\dA-Fa-f]+)").Cast<Match>().ToArray();
        var count=Regex.Match(log,@"ctlEnumerateDisplayOutputs count (\d+)");
        Need(Regex.IsMatch(log,@"ctlEnumerateDevices count 1\b") && log.Contains("ctlClose -> 0x00000000") &&
            log.Contains("ctlInit reported supported version 0x00010000") &&
            count.Success && rows.Length>0 && int.Parse(count.Groups[1].Value)==rows.Length &&
            rows.All(r=>r.Groups[1].Value=="0" && r.Groups[3].Value=="00000000") &&
            rows.Count(r=>r.Groups[4].Value=="00800050")==1 && rows[0].Groups[2].Value=="0" &&
            rows[0].Groups[4].Value=="00800050","Internal panel must be unique Intel output 0.");
    }
    static void Inventory(string label){
        var t=IgclInventory.RequireBook3Target(DisplayTopology.Read(true),Old);Binding(t,Old);
        var err=Console.Error;
        using(var s=new StringWriter()){
            try {Console.SetError(s);IgclInventory.Run(dll,false);}
            finally {Console.SetError(err);File.WriteAllText(Path.Combine(folder,label+".log"),s.ToString());}
            First(s.ToString());
        }
        IgclInventory.RequireSameTarget(t,IgclInventory.RequireBook3Target(DisplayTopology.Read(true),Old));
    }
    static bool Readback(bool before){
        string dest=Path.Combine(folder,before?"before":"after");
        Directory.CreateDirectory(dest);
        string id=Active();
        if(before)Need(id==Old,"Expected Book3 010B. No repeat writes.");
        Book3Readback.Pass first=null;
        int version=0;
        using(var log=new StreamWriter(Path.Combine(dest,"verified.txt"))){
            log.AutoFlush=true;
            for(int i=1;i<=3;i++){
                Note("Independent "+(before?"baseline":"post-write")+" read "+i+"/3");
                var pass=new Book3Readback.Pass(i,dest,id,before?V1:V2,t=>CheckEdid(t,id),log,first,before?null:V1);
                IgclInventory.RunBook3Readback(dll,pass,before);
                version=pass.ConfirmContents(before?oldBytes:newBytes,mcu);
                if(first==null)first=pass;
            }
        }
        Note("3/3 exact configuration and MCU reads. Windows "+id+", runtime CFG "+version.ToString("X4"));
        return id==New && version==0x102;
    }
    static void Launch(){
        string tool=Stage(Tool,"worker",ToolHash);
        Stage(Vector,"vector",VecHash);
        Need(Directory.GetFiles(work).Length==3 && Directory.GetDirectories(work).Length==0,"Unexpected worker directory contents.");
        Ready();Inventory("last-binding");
        var info=new ProcessStartInfo(tool,Arguments){UseShellExecute=false,WorkingDirectory=work};
        Note("One Anapass configuration attempt. Do not interrupt, close, sleep, restart or change displays.");
        using(var f=new FileStream(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            byte[] b=Encoding.UTF8.GetBytes(folder+"\r\n"+NewHash);f.Write(b,0,b.Length);f.Flush(true);
        }
        attempted=true;
        using(var child=Process.Start(info)){
            string loaded=null;
            while(!child.WaitForExit(50)){
                if(loaded!=null)continue;
                try {
                    child.Refresh();
                    foreach(ProcessModule mod in child.Modules)
                        if(string.Equals(mod.ModuleName,Dll,StringComparison.OrdinalIgnoreCase))loaded=mod.FileName;
                }catch(Exception){ /* monitoring must not interrupt the worker */ }
            }
            child.WaitForExit();
            observedLibrary=loaded;
            Note("Worker exit "+child.ExitCode+". Observed ControlLib: "+(loaded??"unconfirmed"));
            Need(child.ExitCode==0,"Anapass reported failure.");
            Need(loaded==null || string.Equals(loaded,dll,StringComparison.OrdinalIgnoreCase),"Unexpected DLL path.");
            if(loaded==null)Note("DLL path not independently observed. Review logs.");
        }
    }
    static int Start(string mode){
        bool write=mode=="restore-0102";
        string home=AppDomain.CurrentDomain.BaseDirectory;
        Directory.SetCurrentDirectory(home);
        Need(new DriveInfo(Path.GetPathRoot(home)).DriveType==DriveType.Fixed,"Use the local Book3 disk.");
        ConsoleOnly();
        Need(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator),"Right-click the command file and run as administrator.");
        Need(!write || !File.Exists(Marker),"Previous attempt recorded. Do not repeat.");
        folder=Path.Combine(home,"Result-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Need(!Directory.Exists(folder),"Results folder exists.");
        Directory.CreateDirectory(folder);
        work=Path.Combine(folder,"worker-"+Guid.NewGuid().ToString("N").Substring(0,8));
        Directory.CreateDirectory(work);
        var trace=new StreamWriter(Path.Combine(folder,"trace.log"));trace.AutoFlush=true;Console.SetError(trace);
        Note("Results: "+folder);
        Ready();
        Need(SetThreadExecutionState(0x80000003)!=0,"Sleep prevention failed.");
        dll=Stage(Dll,"legacy",DllHash);
        if(write){
            Note("Book3 CL02 010B to CL09 0102. Verify baseline first. MCU stays 0203.");
            Note("Candidate SHA256 "+NewHash);
            Inventory("initial-binding");
            Readback(true);
            Launch();
            Thread.Sleep(2000);
        }
        bool live=Readback(false);
        Note(live?"Verified CL09 0102 contents and active identity. Check the physical image.":"CL09 contents confirmed, runtime or Windows identity still old. Do not retry.");
        Note("Keep AC connected. Save results before deciding on any reset.");
        if(write && observedLibrary==null)return 3;
        return live?0:2;
    }
    static int Main(string[] args){
        try {
            Validate();
            if(args.Length==3 && args[0]=="test"){
                string good=File.ReadAllText(args[1]);First(good);
                foreach(string bad in new[]{File.ReadAllText(args[2]),good.Replace("output 0 ->","output 9 ->"),
                    good.Replace("encoder 0x00800050","encoder 0x00001031"),good.Replace("ctlClose -> 0x00000000","ctlClose -> 0x00000001")}){
                    bool refused=false;try{First(bad);}catch(InvalidOperationException){refused=true;}
                    Need(refused,"Negative binding test failed.");
                }
                OfflineTests.RestoreReplay(oldBytes,newBytes,mcu,oldEdid,newEdid,V1,V2);
                Note("PASS embedded resources, binding tests and replay. No vendor program launched.");return 0;
            }
            if(args.Length==1 && args[0]=="inventory-only"){
                ConsoleOnly();
                folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Inventory-"+Guid.NewGuid().ToString("N"))).FullName;
                work=folder;
                dll=Stage(Dll,"legacy",DllHash);
                Inventory("inventory");
                Note("PASS: embedded library and Book3 output mapping. No mailbox or updater calls.");return 0;
            }
            if(args.Length!=1 || (args[0]!="restore-0102" && args[0]!="check-only"))return 64;
            using(var guard=new Mutex(false,@"Global\Book3_CL09_960QFG_0102")){
                Need(guard.WaitOne(0),"Already running.");
                return Start(args[0]);
            }
        }catch(Exception e){
            string msg="STOP: "+e.Message+(attempted?" Keep powered. No reset or retry. Preserve results.":" No programming started by this run.");
            try{Note(msg);if(folder!=null)File.WriteAllText(Path.Combine(folder,"error.txt"),e.ToString());}catch{Console.WriteLine(msg);}
            return 1;
        }finally{
            foreach(var f in locks)f.Dispose();
            if(folder!=null)SetThreadExecutionState(0x80000000);
        }
    }
}
