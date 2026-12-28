using F5.Shared;

internal static partial class KeyboardSupport {
    sealed class TestSetup(Func<CancellationToken,Task<int?>> start,Action release):UcalSoftware.ISetup {
        public Task<int?> Start(CancellationToken cancel)=>start(cancel);
        public void Dispose()=>release();
    }
    static void InstallSelfTest(){
        UcalSoftware.InstallSelfTest();
        var job=new Job(Guid.NewGuid().ToString("N"),Install,DateTimeOffset.UtcNow,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin);
        var max=new Identity("usb",Guid.NewGuid(),Exact(Max)!);
        var pro=max with{Profile=Exact(Pro)!};
        const string privateMessage="private data";
        if(!Related("Redragon K673RGB-PRO")||!Related("Redragon UCAL")||Related("Redragon mouse"))
            throw new Exception("Redragon installation family");
        void Test(string state,int expectedStarts,Job? request=null,Identity? identity=null,bool noDevice=false,
                  bool system=true,Presence before=Presence.Missing,Presence prepared=Presence.Missing,
                  Presence result=Presence.Verified,int? code=0,bool blocked=false,Exception? fail=null,
                  bool canceled=false,bool late=false,bool unavailable=false,Func<Identity,Identity?>? changed=null,
                  bool rejectBeforeStage=false){
            using var cancel=new CancellationTokenSource();
            var original=identity??max;
            int reads=0,checks=0,staged=0,starts=0,released=0;
            var r=InstallProgram(request??job,_=>{},cancel.Token,()=>system,
                ()=>noDevice?null:++reads==1||changed==null?original:changed(original),
                profile=>{
                    if(unavailable)throw new IOException(privateMessage);
                    if(profile!=original.Profile)throw new Exception("Changed profile");
                    return ++checks switch{1=>before,2=>prepared,_=>result};
                },(elf,_)=>{
                    if(elf!=original.Profile.Elf)throw new Exception("Incorrect package");
                    if(fail!=null)throw fail;
                    staged++;
                    if(canceled)cancel.Cancel();
                    return Task.FromResult<UcalSoftware.ISetup>(new TestSetup(ct=>{
                        ct.ThrowIfCancellationRequested();
                        starts++;
                        if(blocked)throw new System.ComponentModel.Win32Exception(1260,privateMessage);
                        if(late)cancel.Cancel();
                        return Task.FromResult(code);
                    },()=>released++));
                }).GetAwaiter().GetResult();
            if(r.State!=state||r.Summary.Contains(privateMessage)||expectedStarts!=starts||staged!=released||
               rejectBeforeStage&&(staged!=0||checks!=0)||
               starts>0&&(reads!=2||checks<2)||r.State=="completed"&&starts==1&&checks!=3||
               (before!=Presence.Missing||!system||unavailable||noDevice||request!=null&&request.KeyboardModel==null)&&staged>0)
                throw new InvalidOperationException($"Redragon install result {r.State}, expected {state}, starts {starts}, stages {staged}");
        }
        foreach(var denied in new[]{job with{Kind=Cache},job with{Kind=Check},job with{Origin=null},job with{Origin="guest"},
            job with{Origin="local-service"},job with{Id="bad"},job with{Color="#ffffff"},job with{ConfirmNvidiaBundle=true},
            job with{ConfirmNvidiaAppTerms=true},job with{Created=job.Created.AddMinutes(-3)},job with{Created=job.Created.AddMinutes(3)}})
            Test("declined",0,request:denied);
        Test("cancelled",0,request:job with{CancelRequested=true});
        Test("declined",0,system:false);
        Test("declined",0,noDevice:true);
        Test("declined",0,changed:_=>null);
        Test("declined",0,changed:_=>pro);
        Test("declined",0,changed:k=>k with{Container=Guid.NewGuid()});
        Test("declined",0,changed:k=>k with{Instance="other"});
        Test("completed",0,before:Presence.Verified);
        Test("completed",0,prepared:Presence.Verified);
        Test("declined",0,before:Presence.Unconfirmed);
        Test("declined",0,prepared:Presence.Unconfirmed);
        Test("failed",0,unavailable:true);
        Test("failed",0,fail:new InvalidDataException(privateMessage));
        Test("declined",0,fail:new UcalSoftware.PendingSetup());
        Test("declined",0,fail:new UnauthorizedAccessException(privateMessage));
        Test("cancelled",0,canceled:true);
        Test("failed",1,blocked:true);
        Test("failed",1,code:null);
        Test("failed",1,code:3010);
        Test("failed",1,code:5);
        Test("failed",1,result:Presence.Missing);
        Test("failed",1,result:Presence.Unconfirmed);
        var elf=max with{Instance=@"HID\VID_258A&PID_0049&MI_00\7&1234&0&0000",Profile=Exact(PeripheralNames.ElfCandidate)!};
        var stamp=PeripheralNames.ElfStamp(elf.Instance,elf.Container)??throw new Exception("ELF fixture");
        var approved=job with{KeyboardModel=PeripheralNames.ElfCandidate,KeyboardInstance=stamp};
        Test("declined",0,identity:elf,rejectBeforeStage:true);
        Test("declined",0,approved,identity:pro,rejectBeforeStage:true);
        Test("declined",0,approved with{KeyboardInstance=null},identity:elf,rejectBeforeStage:true);
        Test("declined",0,approved with{KeyboardInstance="bad"},identity:elf,rejectBeforeStage:true);
        Test("declined",0,approved,identity:elf with{Container=Guid.NewGuid()},rejectBeforeStage:true);
        Test("declined",0,approved,identity:elf with{Instance=elf.Instance+"B"},rejectBeforeStage:true);
        Test("declined",0,approved with{KeyboardInstance=null},identity:elf with{Container=Guid.Empty},rejectBeforeStage:true);
        Test("declined",0,approved with{KeyboardModel=Pro},identity:pro,rejectBeforeStage:true);
        Test("declined",0,approved,identity:elf,changed:k=>k with{Container=Guid.NewGuid()});
        Test("declined",0,approved,identity:elf,changed:k=>k with{Instance=k.Instance+"B"});
        Test("completed",1,approved,identity:elf);
        Test("completed",1,approved with{KeyboardModel=PeripheralNames.ElfModel},
            identity:elf with{Profile=Exact(PeripheralNames.ElfModel)!});
        Test("completed",1,identity:pro);
        Test("completed",1,identity:max,late:true);
        Console.WriteLine("PASS: simulated UCAL and ELF install, approved instance, service authority, ACL, pinned file, device recheck, conflicts, no reboot, verification");
    }
}
