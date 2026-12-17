using System;
using System.IO;
using System.Linq;
class UsbReader {
    static void Record(string text) {
        Console.WriteLine(text);
        File.AppendAllText("status.txt", text + Environment.NewLine);
    }
    static byte[] Edid(string name) {
        var targets = DisplayTopology.Read(true);
        var t = IgclInventory.RequireDonorTarget(targets,"SDC4187");
        Record(t.MonitorPath);
        var bytes = WindowsPanelEdid.Read(t);
        File.WriteAllBytes(name+".bin",bytes);
        Config.ValidateEdid(bytes);
        Record(name+" "+Config.EdidProduct(bytes)+" SHA256 "+OledRead.Hash(bytes));
        if(Config.EdidProduct(bytes)!="SDC4187") throw new Exception("Wrong Windows EDID");
        return bytes;
    }
    static int Main(string[] args) {
        try {
            if(args.Length!=1) return 64;
            Record("Book4 OLED reader v3");
            byte[] before;
            using(var log=new StreamWriter("edid.log")) {
                Console.SetError(log);
                before=Edid("active-before");
            }
            string dll=Path.Combine(Environment.SystemDirectory,"ControlLib.dll");
            using(var log=new StreamWriter("inventory.log")) {
                log.AutoFlush=true;
                Console.SetError(log);
                IgclInventory.RunDonor(dll,args[0],false);
            }
            string inventory=File.ReadAllText("inventory.log");
            Console.WriteLine(inventory);
            if(!inventory.Contains("IGCL reports panel self refresh disabled")) throw new Exception("Panel self refresh must be off.");
            Record("Inventory passed. Only if the driver and type-3 mailbox have been reviewed for this panel, type MAILBOX to query versions. Enter stops.");
            if(Console.ReadLine()!="MAILBOX") return 2;
            using(var trace=new StreamWriter("read.log")) {
                trace.AutoFlush=true;
                Console.SetError(trace);
                var versions=IgclInventory.RunDonor(dll,args[0],true);
                Record(versions.ToString());
                PanelVersions.Parse(versions.Mcu.ToString("X4"));
                PanelVersions.Parse(versions.Configuration.ToString("X4"));
                Record("Only if identity, versions and type-3 ranges 0000-1FFF and 4000-AFFF are confirmed, type CAPTURE. Enter stops.");
                if(Console.ReadLine()!="CAPTURE") return 2;
                Record("Reading three times. Leave the display awake and USB connected.");
                DonorCapture.Run("capture",versions,(v,read,order)=>IgclInventory.RunDonor(dll,args[0],true,v,read,order));
                var after=Edid("active-after");
                var embedded=new Config("capture",File.ReadAllBytes(@"capture\config-pass-1.bin"),".bin").ReadPrimaryEdid();
                if(!before.SequenceEqual(after)||!before.SequenceEqual(embedded)) throw new Exception("EDID mismatch. Keep files for review.");
                Record("SUCCESS - verified three reads and Windows EDID match.");
                return 0;
            }
        } catch(Exception e) { Record("STOP - "+e); return 1; }
    }
}

