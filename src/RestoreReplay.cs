using System;
using System.IO;
internal static partial class OfflineTests {
    internal static void RestoreReplay(byte[] old,byte[] candidate,byte[] mcu,byte[] oldEdid,byte[] newEdid,PanelVersions v1,PanelVersions v2){
        for(int test=0;test<9;test++){
            string dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"PanelTest-"+Guid.NewGuid().ToString("N"))).FullName;
            bool before=test==0||test==6;
            bool stale=test==2||test==3||before;
            string id=stale?"SDC4184":"SDC4187";
            PanelVersions version=test==0||test==2?v1:v2;
            if(test==7)version=PanelVersions.FromObservation("0203","0102","07-E6-06-1D-02-03-E7-07");
            if(test==8)version=PanelVersions.FromObservation("0203","0109","07-E7-06-1D-02-03-E6-07");
            bool rejected=false;
            var image=(byte[])(before?old:candidate).Clone();
            var code=(byte[])mcu.Clone();
            if(test==4)image[0x1fff]^=1;
            if(test==5)code[22]^=1;
            try{
                Book3Readback.Pass first=null;
                for(int i=1;i<=3;i++){
                    var pass=new Book3Readback.Pass(i,dir,id,before?v1:v2,t=>stale?oldEdid:newEdid,TextWriter.Null,first,before?null:v1);
                    ReplayBook3(pass,Book3Target(id),version,image,code);
                    Expect(pass.ConfirmContents(before?old:candidate,mcu)==version.Configuration,"CFG version");
                    if(first==null)first=pass;
                }
            }catch(InvalidDataException){rejected=true;}
            finally{ClearFixture(dir);Directory.Delete(dir);}
            Expect(rejected==(test>=4),"baseline, active recovery, stale runtime, tail, code, TCON or CFG test "+test);
        }
    }
}
