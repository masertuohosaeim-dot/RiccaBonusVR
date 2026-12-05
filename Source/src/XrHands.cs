using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using CosplayVR.Controls;
using HandPose = CosplayVR.Controls.Pose;

namespace CosplayVR;

// Win64 OpenXR ABI from the Khronos registry. No XR vendor DLL is loaded here.
public sealed unsafe class XrHands : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct SetInfo { public int type; public void* next; public fixed byte name[64]; public fixed byte label[128]; public uint priority; }
    [StructLayout(LayoutKind.Sequential)] struct ActionInfo { public int type; public void* next; public fixed byte name[64]; public int kind; public uint count; public ulong* paths; public fixed byte label[128]; }
    [StructLayout(LayoutKind.Sequential)] struct JointPose { public Quaternion rotation; public Vector3 position; }
    [StructLayout(LayoutKind.Sequential)] struct SpaceInfo { public int type; public void* next; public ulong action, hand; public JointPose pose; }
    [StructLayout(LayoutKind.Sequential)] struct Binding { public ulong action, path; }
    [StructLayout(LayoutKind.Sequential)] struct Suggestions { public int type; public void* next; public ulong profile; public uint count; public Binding* items; }
    [StructLayout(LayoutKind.Sequential)] struct SetList { public int type; public void* next; public uint count; public void* items; }
    [StructLayout(LayoutKind.Sequential)] struct ActiveSet { public ulong set, hand; }
    [StructLayout(LayoutKind.Sequential)] struct GetInfo { public int type; public void* next; public ulong action, hand; }
    [StructLayout(LayoutKind.Sequential)] struct BoolState { public int type; public void* next; public uint value, changed; public long time; public uint active; }
    [StructLayout(LayoutKind.Sequential)] struct FloatState { public int type; public void* next; public float value; public uint changed; public long time; public uint active; }
    [StructLayout(LayoutKind.Sequential)] struct VecState { public int type; public void* next; public Vector2 value; public uint changed; public long time; public uint active; }
    [StructLayout(LayoutKind.Sequential)] struct PoseState { public int type; public void* next; public uint active; }
    [StructLayout(LayoutKind.Sequential)] struct Location { public int type; public void* next; public ulong flags; public JointPose pose; }
    [StructLayout(LayoutKind.Sequential)] struct Vibration { public int type; public void* next; public long duration; public float frequency, amplitude; }

    readonly ulong instance, session;
    readonly Func<string,IntPtr> resolve;
    readonly ulong[] hand = new ulong[2], spaces = new ulong[2], gripSpaces = new ulong[2];
    readonly bool[] triggerHeld = new bool[2], gripHeld = new bool[2], canPulse = new bool[2];
    readonly Dictionary<string,ulong> paths = new();
    readonly List<string> profiles = new();
    public IReadOnlyList<string> SuggestedProfiles => profiles;
    ulong actionSet, aim, gripPose, trigger, triggerButton, grip, gripButton, stick, stickClick, menu, primary, secondary, haptic;
    bool attached, disposed;

    delegate* unmanaged[Stdcall]<ulong,byte*,ulong*,int> stringToPath;
    delegate* unmanaged[Stdcall]<ulong,SetInfo*,ulong*,int> createSet;
    delegate* unmanaged[Stdcall]<ulong,ActionInfo*,ulong*,int> createAction;
    delegate* unmanaged[Stdcall]<ulong,SpaceInfo*,ulong*,int> createSpace;
    delegate* unmanaged[Stdcall]<ulong,Suggestions*,int> suggest;
    delegate* unmanaged[Stdcall]<ulong,SetList*,int> attachSets, sync;
    delegate* unmanaged[Stdcall]<ulong,GetInfo*,BoolState*,int> getBool;
    delegate* unmanaged[Stdcall]<ulong,GetInfo*,FloatState*,int> getFloat;
    delegate* unmanaged[Stdcall]<ulong,GetInfo*,VecState*,int> getVector;
    delegate* unmanaged[Stdcall]<ulong,GetInfo*,PoseState*,int> getPose;
    delegate* unmanaged[Stdcall]<ulong,ulong,long,Location*,int> locate;
    delegate* unmanaged[Stdcall]<ulong,int> destroySet, destroySpace;
    delegate* unmanaged[Stdcall]<ulong,GetInfo*,Vibration*,int> applyHaptic;

    public XrHands(ulong instance, ulong session, Func<string,IntPtr> getProc)
    {
        if(instance==0 || session==0) throw new ArgumentException("A live OpenXR instance and session are required.");
        this.instance=instance; this.session=session; resolve=getProc;
        VerifyLayout();
        stringToPath=(delegate* unmanaged[Stdcall]<ulong,byte*,ulong*,int>)Fn("xrStringToPath");
        createSet=(delegate* unmanaged[Stdcall]<ulong,SetInfo*,ulong*,int>)Fn("xrCreateActionSet");
        createAction=(delegate* unmanaged[Stdcall]<ulong,ActionInfo*,ulong*,int>)Fn("xrCreateAction");
        createSpace=(delegate* unmanaged[Stdcall]<ulong,SpaceInfo*,ulong*,int>)Fn("xrCreateActionSpace");
        suggest=(delegate* unmanaged[Stdcall]<ulong,Suggestions*,int>)Fn("xrSuggestInteractionProfileBindings");
        attachSets=(delegate* unmanaged[Stdcall]<ulong,SetList*,int>)Fn("xrAttachSessionActionSets");
        sync=(delegate* unmanaged[Stdcall]<ulong,SetList*,int>)Fn("xrSyncActions");
        getBool=(delegate* unmanaged[Stdcall]<ulong,GetInfo*,BoolState*,int>)Fn("xrGetActionStateBoolean");
        getFloat=(delegate* unmanaged[Stdcall]<ulong,GetInfo*,FloatState*,int>)Fn("xrGetActionStateFloat");
        getVector=(delegate* unmanaged[Stdcall]<ulong,GetInfo*,VecState*,int>)Fn("xrGetActionStateVector2f");
        getPose=(delegate* unmanaged[Stdcall]<ulong,GetInfo*,PoseState*,int>)Fn("xrGetActionStatePose");
        locate=(delegate* unmanaged[Stdcall]<ulong,ulong,long,Location*,int>)Fn("xrLocateSpace");
        destroySet=(delegate* unmanaged[Stdcall]<ulong,int>)Fn("xrDestroyActionSet");
        destroySpace=(delegate* unmanaged[Stdcall]<ulong,int>)Fn("xrDestroySpace");
        // Older test runtimes and custom bridges may only expose the input functions.
        try { applyHaptic=(delegate* unmanaged[Stdcall]<ulong,GetInfo*,Vibration*,int>)resolve("xrApplyHapticFeedback"); }
        catch (Exception e) when (e is EntryPointNotFoundException or InvalidOperationException or NotSupportedException or KeyNotFoundException)
        { applyHaptic=null; }
    }
    IntPtr Fn(string name)
    {
        var p=resolve(name);
        if(p==IntPtr.Zero) throw new EntryPointNotFoundException(name);
        return p;
    }
    static void VerifyLayout()
    {
        if(IntPtr.Size!=8 || sizeof(SetInfo)!=216 || sizeof(ActionInfo)!=224 || sizeof(SpaceInfo)!=64 ||
           sizeof(Suggestions)!=40 || sizeof(SetList)!=32 || sizeof(GetInfo)!=32 || sizeof(BoolState)!=40 ||
           sizeof(FloatState)!=40 || sizeof(VecState)!=48 || sizeof(PoseState)!=24 || sizeof(Location)!=56 ||
           sizeof(ActiveSet)!=16 || sizeof(Binding)!=16 || sizeof(JointPose)!=28 || sizeof(Vibration)!=32)
            throw new PlatformNotSupportedException("Unexpected OpenXR x64 action ABI layout.");
    }
    static void Check(int code,string operation)
    {
        if(code!=0) throw new InvalidOperationException($"{operation} returned XrResult {code}.");
    }
    static void WriteAscii(byte* dest,int capacity,string text)
    {
        if(text.Length>=capacity) throw new ArgumentOutOfRangeException(nameof(text));
        for(int i=0;i<text.Length;i++) dest[i]=checked((byte)text[i]);
        dest[text.Length]=0;
    }
    ulong Path(string name)
    {
        if(paths.TryGetValue(name,out var existing)) return existing;
        byte[] text=Encoding.UTF8.GetBytes(name+"\0"); ulong value=0;
        fixed(byte* p=text) Check(stringToPath(instance,p,&value),"xrStringToPath "+name);
        paths[name]=value;return value;
    }
    ulong Create(string name,string label,int kind)
    {
        ActionInfo info=default;info.type=29;info.kind=kind;info.count=2;
        WriteAscii(info.name,64,name);WriteAscii(info.label,128,label);
        ulong id=0;
        fixed(ulong* p=hand) { info.paths=p;Check(createAction(actionSet,&info,&id),"xrCreateAction "+name); }
        return id;
    }
    public void Attach()
    {
        if(disposed) throw new ObjectDisposedException(nameof(XrHands));
        if(attached) return;
        try
        {
            hand[0]=Path("/user/hand/left");hand[1]=Path("/user/hand/right");
            SetInfo si=default;si.type=28;WriteAscii(si.name,64,"cosplay_controls");WriteAscii(si.label,128,"Cosplay Collection controls");
            ulong set=0;Check(createSet(instance,&si,&set),"xrCreateActionSet");actionSet=set;
            aim=Create("aim","Pointer pose",4);gripPose=Create("grip_pose","Controller grip pose",4);
            trigger=Create("trigger_pressure","Trigger pressure",2);triggerButton=Create("trigger_click","Trigger click",1);
            grip=Create("grip_pressure","Grip pressure",2);gripButton=Create("grip_click","Grip click",1);
            stick=Create("movement","Move or aim",3);stickClick=Create("stick_click","Click stick or pad",1);
            menu=Create("menu","Menu button",1);primary=Create("primary","Primary face button",1);secondary=Create("secondary","Secondary face button",1);
            haptic=Create("haptic","Controller vibration",100);
            Profile("khr/simple_controller",Layout.Simple);
            Profile("htc/vive_controller",Layout.Vive);
            Profile("valve/index_controller",Layout.Index);
            Profile("oculus/touch_controller",Layout.Touch);
            Profile("bytedance/pico_neo3_controller",Layout.PicoNeo);
            Profile("bytedance/pico4_controller",Layout.Touch);
            Profile("bytedance/pico_ultra_controller_bd",Layout.Touch);
            for(int i=0;i<2;i++)
            {
                spaces[i]=CreateSpace(aim,hand[i]);
                gripSpaces[i]=CreateSpace(gripPose,hand[i]);
            }
            var sets=new SetList{type=60,count=1,items=&set};
            Check(attachSets(session,&sets),"xrAttachSessionActionSets");attached=true;
        }
        catch { Dispose();throw; }
    }
    ulong CreateSpace(ulong action,ulong side)
    {
        SpaceInfo info=default;info.type=38;info.action=action;info.hand=side;info.pose.rotation=Quaternion.Identity;
        ulong space=0;Check(createSpace(session,&info,&space),"xrCreateActionSpace");return space;
    }
    enum Layout { Simple,Vive,Index,Touch,PicoNeo }
    void Profile(string name,Layout layout)
    {
        var bindings=new List<Binding>();
        for(int i=0;i<2;i++)
        {
            string prefix=i==0?"/user/hand/left/input/":"/user/hand/right/input/";
            void Add(ulong action,string component)=>bindings.Add(new Binding{action=action,path=Path(prefix+component)});
            bindings.Add(new Binding { action=haptic, path=Path((i==0?"/user/hand/left":"/user/hand/right")+"/output/haptic") });
            Add(aim,"aim/pose");Add(gripPose,"grip/pose");
            // Devices with one application button use it for the per-hand UI shortcut.
            if(layout==Layout.Simple) { Add(triggerButton,"select/click");Add(primary,"menu/click");continue; }
            Add(trigger,"trigger/value");
            if(layout==Layout.Vive)
            {
                Add(primary,"menu/click");Add(gripButton,"squeeze/click");Add(stick,"trackpad");Add(stickClick,"trackpad/click");continue;
            }
            Add(grip,"squeeze/value");Add(stick,"thumbstick");Add(stickClick,"thumbstick/click");
            // X and A are independent application shortcuts. Y/B or an available application
            // menu button handle the long press. The system/dashboard button belongs to the runtime.
            if(layout!=Layout.Index && (i==0 || layout==Layout.PicoNeo)) Add(menu,"menu/click");
            bool leftTouch=i==0 && layout!=Layout.Index;
            Add(primary,leftTouch?"x/click":"a/click");Add(secondary,leftTouch?"y/click":"b/click");
        }
        var all=bindings.ToArray();
        fixed(Binding* b=all)
        {
            var info=new Suggestions{type=51,profile=Path("/interaction_profiles/"+name),count=(uint)all.Length,items=b};
            int result=suggest(instance,&info);
            if(result==-22 || result==-8 || result==-9) return; // Runtime or optional vendor profile unavailable.
            Check(result,"xrSuggestInteractionProfileBindings "+name);profiles.Add(name);
        }
    }
    public (HandInput left, HandInput right) Read(ulong space,long displayTime)
    {
        if(!attached || disposed || space==0 || displayTime<=0) return Released();
        var active=new ActiveSet{set=actionSet};
        var info=new SetList{type=61,count=1,items=&active};
        // XR_SESSION_NOT_FOCUSED (8) is a success code, but runtime input must be neutral.
        if(sync(session,&info)!=0) return Released();
        var left=ReadHand(0,space,displayTime);var right=ReadHand(1,space,displayTime);
        canPulse[0]=left.Tracked;canPulse[1]=right.Tracked;
        return (left,right);
    }
    (HandInput,HandInput) Released()
    {
        canPulse[0]=canPulse[1]=triggerHeld[0]=triggerHeld[1]=gripHeld[0]=gripHeld[1]=false;return (default,default);
    }
    /// <summary>Request a short vibration on a tracked hand. An absent actuator or inactive runtime is optional.</summary>
    public bool TryPulse(int handIndex,float amplitude=.30f,float durationSeconds=.025f)
    {
        if(!attached || disposed || applyHaptic==null || (uint)handIndex>=2 || !canPulse[handIndex] ||
           !float.IsFinite(amplitude) || !float.IsFinite(durationSeconds) || amplitude<=0 || durationSeconds<=0) return false;
        var info=new GetInfo {type=59,action=haptic,hand=hand[handIndex]};
        var pulse=new Vibration {type=13,frequency=0,amplitude=Math.Min(1,amplitude),
            duration=(long)(Math.Clamp(durationSeconds,.001f,.2f)*1_000_000_000d)};
        return applyHaptic(session,&info,&pulse)==0;
    }
    static GetInfo Input(ulong action,ulong hand)=>new(){type=58,action=action,hand=hand};
    bool Button(ulong action,ulong side)
    {
        var info=Input(action,side);var state=new BoolState{type=23};
        return getBool(session,&info,&state)==0 && state.active!=0 && state.value!=0;
    }
    bool Pressure(ulong action,ulong side,bool previous)
    {
        var info=Input(action,side);var state=new FloatState{type=24};
        return getFloat(session,&info,&state)==0 && state.active!=0 && state.value>=(previous?.40f:.55f);
    }
    HandPose ReadPose(ulong action,ulong space,ulong side,ulong baseSpace,long time)
    {
        var info=Input(action,side);var state=new PoseState{type=27};var loc=new Location{type=42};
        const ulong trackedAndValid=1|2|4|8;
        if(getPose(session,&info,&state)!=0 || state.active==0 || locate(space,baseSpace,time,&loc)!=0 ||
           (loc.flags&trackedAndValid)!=trackedAndValid) return default;
        var p=loc.pose.position;var q=loc.pose.rotation;
        return new HandPose(new Vector3(p.X,p.Y,-p.Z),Quaternion.Normalize(new Quaternion(-q.X,-q.Y,q.Z,q.W)));
    }
    HandInput ReadHand(int index,ulong baseSpace,long time)
    {
        ulong side=hand[index];
        var converted=ReadPose(aim,spaces[index],side,baseSpace,time);
        if(!converted.Valid){triggerHeld[index]=gripHeld[index]=false;return default;}
        var palm=ReadPose(gripPose,gripSpaces[index],side,baseSpace,time);
        var stickInfo=Input(stick,side);var vs=new VecState{type=25};
        Vector2 axis=getVector(session,&stickInfo,&vs)==0 && vs.active!=0 && float.IsFinite(vs.value.LengthSquared())?vs.value:Vector2.Zero;
        triggerHeld[index]=Pressure(trigger,side,triggerHeld[index]) || Button(triggerButton,side);
        gripHeld[index]=Pressure(grip,side,gripHeld[index]) || Button(gripButton,side);
        return new HandInput(true,converted,Button(menu,side),triggerHeld[index],gripHeld[index],Button(stickClick,side),axis,Button(primary,side),Button(secondary,side),palm);
    }
    public void Dispose()
    {
        if(disposed) return;disposed=true;attached=false;
        for(int i=0;i<2;i++)
        {
            if(spaces[i]!=0){destroySpace(spaces[i]);spaces[i]=0;}
            if(gripSpaces[i]!=0){destroySpace(gripSpaces[i]);gripSpaces[i]=0;}
        }
        // xrDestroyActionSet implicitly destroys all owned actions.
        if(actionSet!=0){destroySet(actionSet);actionSet=0;}
    }
}
