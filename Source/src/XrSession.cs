using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Threading;
using CosplayVR.Controls;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using N=System.Numerics;
using P=CosplayVR.Controls.Pose;

namespace CosplayVR;

// OpenXR 1.0 core, XR_KHR_D3D11_enable. Handles and XrTime are 64-bit on Windows x64.
internal unsafe sealed class XrSession : IDisposable
{
    const string Lib="openxr_loader";
    [StructLayout(LayoutKind.Sequential)] struct Basic { public int type; public nint next; public Basic(int t){type=t;next=0;} }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Ansi)] struct AppInfo {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string app; public uint av;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string engine; public uint ev;public ulong api;
    }
    struct InstanceInfo { public Basic h; public ulong flags; public AppInfo app; public uint layerCount; public nint layers; public uint extCount; public nint extensions; }
    struct SysInfo { public Basic h; public int form; }
    struct GraphicsReq {public Basic h; public long luid; public int minLevel;}
    struct Binding { public Basic h; public nint device; }
    struct SessionInfo {public Basic h;public ulong flags,system;}
    struct SpaceInfo {public Basic h;public int spaceType;public RawPose pose;}
    struct BeginInfo {public Basic h;public int viewType;}
    struct Configuration {public Basic h;public uint w,maxW,hg,maxH,samples,maxSamples;}
    struct ChainInfo {public Basic h;public ulong flags,usage;public long format;public uint samples,w,hg,faces,array,mips;}
    struct NativeImage {public Basic h;public nint texture;}
    struct FrameState {public Basic h;public long time,period;public uint render;}
    struct Locate {public Basic h;public int viewType;public long time;public ulong space;}
    struct ViewState {public Basic h;public ulong flags;}
    struct RawPose {public float qx,qy,qz,qw,x,y,z;public P Pose=>new(new N.Vector3(x,y,-z),new N.Quaternion(-qx,-qy,qz,qw));}
    internal struct Frustum {public float left,right,up,down;}
    struct View {public Basic h;public RawPose pose;public Frustum fov;}
    struct SubImage {public ulong chain;public int x,y,w,h;public uint index;}
    struct ProjectionView {public Basic h;public RawPose pose;public Frustum fov;public SubImage sub;}
    struct Layer {public Basic h;public ulong flags,space;public uint count;public nint views;}
    struct EndInfo {public Basic h;public long time;public int blend;public uint count;public nint layers;}
    struct Timeout {public Basic h;public long ns;}
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int GetRequirements(ulong ins,ulong sys,ref GraphicsReq req);
    [DllImport(Lib)] static extern int xrEnumerateInstanceExtensionProperties(nint layer,uint cap,out uint count,nint list);
    [DllImport(Lib)] static extern int xrCreateInstance(in InstanceInfo info,out ulong instance);
    [DllImport(Lib)] static extern int xrDestroyInstance(ulong instance);
    [DllImport(Lib)] static extern int xrGetSystem(ulong instance,in SysInfo info,out ulong system);
    [DllImport(Lib,CharSet=CharSet.Ansi)] static extern int xrGetInstanceProcAddr(ulong instance,string name,out nint fn);
    [DllImport(Lib)] static extern int xrCreateSession(ulong instance,in SessionInfo info,out ulong session);
    [DllImport(Lib)] static extern int xrDestroySession(ulong session);
    [DllImport(Lib)] static extern int xrPollEvent(ulong instance,nint buffer);
    [DllImport(Lib)] static extern int xrBeginSession(ulong session,in BeginInfo info);
    [DllImport(Lib)] static extern int xrEndSession(ulong session);
    [DllImport(Lib)] static extern int xrCreateReferenceSpace(ulong session,in SpaceInfo i,out ulong space);
    [DllImport(Lib)] static extern int xrDestroySpace(ulong space);
    [DllImport(Lib)] static extern int xrEnumerateViewConfigurationViews(ulong instance,ulong system,int type,uint cap,out uint count,Configuration* views);
    [DllImport(Lib)] static extern int xrEnumerateSwapchainFormats(ulong session,uint cap,out uint count,long* formats);
    [DllImport(Lib)] static extern int xrCreateSwapchain(ulong session,in ChainInfo info,out ulong chain);
    [DllImport(Lib)] static extern int xrDestroySwapchain(ulong chain);
    [DllImport(Lib)] static extern int xrEnumerateSwapchainImages(ulong chain,uint cap,out uint count,NativeImage* imgs);
    [DllImport(Lib)] static extern int xrAcquireSwapchainImage(ulong chain,in Basic info,out uint ix);
    [DllImport(Lib)] static extern int xrWaitSwapchainImage(ulong chain,in Timeout info);
    [DllImport(Lib)] static extern int xrReleaseSwapchainImage(ulong chain,in Basic info);
    [DllImport(Lib)] static extern int xrWaitFrame(ulong session,in Basic info,ref FrameState state);
    [DllImport(Lib)] static extern int xrBeginFrame(ulong session,in Basic info);
    [DllImport(Lib)] static extern int xrLocateViews(ulong session,in Locate info,ref ViewState state,uint cap,out uint n,View* views);
    [DllImport(Lib)] static extern int xrEndFrame(ulong session,in EndInfo info);
    [DllImport("UnityGraphicsHelper",CallingConvention=CallingConvention.Cdecl)] static extern nint GetDeviceFromResource(nint texture);
    [DllImport("UnityGraphicsHelper",CallingConvention=CallingConvention.Cdecl)] static extern void SetDevicePointerFromCSharp(nint device);
    [DllImport("UnityGraphicsHelper",CallingConvention=CallingConvention.Cdecl)] static extern void DirectCopyResource(nint dest,nint src);
    [DllImport("UnityGraphicsHelper",CallingConvention=CallingConvention.Cdecl)] static extern void ReleaseNativeObject(nint ptr);
    internal static void Check(int r,string op){
        if(r==-38)throw new InvalidOperationException(op+": graphics adapter mismatch or unsupported device (-38). Select the same graphics card for the game and OpenXR.");
        if(r<0||r==1||r==3)throw new InvalidOperationException(op+" returned "+r);
    }
    static readonly Dictionary<string,nint> libraries=new();
    static void Resolve(){
        if(libraries.Count!=0)return;
        string dir=Path.GetDirectoryName(typeof(XrSession).Assembly.Location);
        try{
            foreach(string lib in new[]{Lib,"UnityGraphicsHelper"})
                libraries.Add(lib,NativeLibrary.Load(Path.Combine(dir,lib+".dll")));
            NativeLibrary.SetDllImportResolver(typeof(XrSession).Assembly,(name,_,__)=>libraries.TryGetValue(name,out nint h)?h:0);
        }catch{
            foreach(nint handle in libraries.Values)NativeLibrary.Free(handle);
            libraries.Clear();throw;
        }
    }
    ulong instance,session,space,system;
    nint events,device;readonly ulong[] chains=new ulong[2];
    readonly NativeImage[][] images=new NativeImage[2][];readonly View[] views=new View[2];
    readonly int[] width=new int[2],height=new int[2];
    public readonly RenderTexture[] Targets=new RenderTexture[2];
    public readonly P[] Eyes=new P[2]; public readonly Frustum[] Fovs=new Frustum[2];
    long displayTime;bool running,pending,drawable;public bool Focused{get;private set;}
    public XrHands Hands{get;private set;} public long DisplayTime=>displayTime;public ulong Space=>space;
    public int Submitted{get;private set;}
    readonly Action<string> log;
    public XrSession(Action<string> logger){log=logger;try{Initialize();}catch{Dispose();throw;}}
    nint Proc(string n){Check(xrGetInstanceProcAddr(instance,n,out nint f),n);return f;}
    void Initialize(){
        Resolve();Check(xrEnumerateInstanceExtensionProperties(0,0,out uint n,0),"enumerate extensions");
        const int stride=152; nint ext=Marshal.AllocHGlobal(checked((int)n*stride));
        List<string> names=new(){"XR_KHR_D3D11_enable"};
        try{
            new Span<byte>((void*)ext,(int)n*stride).Clear();
            for(int i=0;i<n;i++)Marshal.WriteInt32(ext+i*stride,2);
            Check(xrEnumerateInstanceExtensionProperties(0,n,out _,ext),"read extensions");
            for(int i=0;i<n;i++){string v=Marshal.PtrToStringAnsi(ext+i*stride+16);if(v=="XR_BD_controller_interaction"||v=="XR_BD_ultra_controller_interaction")names.Add(v);}
        }finally{Marshal.FreeHGlobal(ext);}
        var strs=names.Select(Marshal.StringToHGlobalAnsi).ToArray();
        try{fixed(nint* ptr=strs){
            var ci=new InstanceInfo{h=new(3),app=new(){app="Ricca Bonus VR",engine="Unity",av=1,ev=6000,api=1UL<<48},extCount=(uint)strs.Length,extensions=(nint)ptr};
            Check(xrCreateInstance(ci,out instance),"xrCreateInstance");
        }}finally{foreach(var s in strs)Marshal.FreeHGlobal(s);}
        Check(xrGetSystem(instance,new SysInfo{h=new(4),form=1},out system),"xrGetSystem (HMD)");
        var req=new GraphicsReq{h=new(1000027002)};
        Check(Marshal.GetDelegateForFunctionPointer<GetRequirements>(Proc("xrGetD3D11GraphicsRequirementsKHR"))(instance,system,ref req),"D3D11 requirements");
        log($"Runtime D3D11 adapter LUID 0x{req.luid:X16}, minimum feature level 0x{req.minLevel:X}.");
        device=GetDeviceFromResource(Texture2D.whiteTexture.GetNativeTexturePtr());
        if(device==0)throw new InvalidOperationException("No D3D11 device");
        SetDevicePointerFromCSharp(device);
        var binding=new Binding{h=new(1000027000),device=device};
        var si=new SessionInfo{h=new(8){next=(nint)(&binding)},system=system};
        Check(xrCreateSession(instance,si,out session),"xrCreateSession");
        var sp=new SpaceInfo{h=new(37),spaceType=3,pose=new(){qw=1}};
        if(xrCreateReferenceSpace(session,sp,out space)<0){sp.spaceType=2;Check(xrCreateReferenceSpace(session,sp,out space),"local space");}
        Hands=new XrHands(instance,session,Proc);Hands.Attach();
        Configuration* conf=stackalloc Configuration[2];for(int i=0;i<2;i++)conf[i]=new(){h=new(41)};
        Check(xrEnumerateViewConfigurationViews(instance,system,2,2,out uint count,conf),"eye configuration");
        if(count!=2)throw new InvalidOperationException("Primary stereo eye count: "+count);
        Check(xrEnumerateSwapchainFormats(session,0,out count,null),"formats");
        long[] fmts=new long[count];fixed(long* f=fmts)Check(xrEnumerateSwapchainFormats(session,count,out _,f),"formats");
        long format=new long[]{29,91,28,87}.FirstOrDefault(x=>Array.IndexOf(fmts,x)>=0);
        if(format==0)throw new InvalidOperationException("No 8-bit RGBA/BGRA XR color format");
        var gfx=format switch{29=>GraphicsFormat.R8G8B8A8_SRGB,91=>GraphicsFormat.B8G8R8A8_SRGB,87=>GraphicsFormat.B8G8R8A8_UNorm,_=>GraphicsFormat.R8G8B8A8_UNorm};
        for(int i=0;i<2;i++){
            if(conf[i].w<2||conf[i].hg<2)throw new InvalidOperationException("Invalid headset eye size");
            float scale=Math.Min(1f,Math.Clamp(Plugin.MaxEyePixels.Value,512,4096)/(float)Math.Max(conf[i].w,conf[i].hg));
            width[i]=((int)(conf[i].w*scale)/2)*2;height[i]=((int)(conf[i].hg*scale)/2)*2;
            var c=new ChainInfo{h=new(9),usage=1|16,format=format,w=(uint)width[i],hg=(uint)height[i],array=1,faces=1,samples=1,mips=1};
            Check(xrCreateSwapchain(session,c,out chains[i]),"eye swapchain");
            Check(xrEnumerateSwapchainImages(chains[i],0,out count,null),"images");
            images[i]=new NativeImage[count];for(int j=0;j<count;j++)images[i][j].h=new(1000027001);
            fixed(NativeImage* imgs=images[i])Check(xrEnumerateSwapchainImages(chains[i],count,out _,imgs),"read images");
            Targets[i]=new RenderTexture(width[i],height[i],24,gfx);Targets[i].name="Ricca VR eye "+i;
            Targets[i].hideFlags=HideFlags.DontUnloadUnusedAsset;
            if(!Targets[i].Create())throw new InvalidOperationException("Unity eye texture allocation failed");
        }
        events=Marshal.AllocHGlobal(4016);log("Headset session created, eye targets "+width[0]+"x"+height[0]+". Waiting for READY.");
    }
    public bool Begin(){
        while(true){Marshal.WriteInt32(events,16);Marshal.WriteIntPtr(events,8,IntPtr.Zero);int r=xrPollEvent(instance,events);if(r==4)break;Check(r,"poll");
            int t=Marshal.ReadInt32(events);if(t==17)throw new InvalidOperationException("XR instance lost");
            if(t!=18)continue;int s=Marshal.ReadInt32(events,24);Focused=s==5;
            if(s==2&&!running){Check(xrBeginSession(session,new BeginInfo{h=new(10),viewType=2}),"begin session");running=true;}
            else if(s==6&&running){Check(xrEndSession(session),"end session");running=false;}
            else if(s==7||s==8)throw new InvalidOperationException("XR session stopped or headset disconnected");
        }
        if(!running)return false;
        var fs=new FrameState{h=new(44)};Check(xrWaitFrame(session,new Basic(33),ref fs),"wait frame");
        Check(xrBeginFrame(session,new Basic(46)),"begin frame");pending=true;drawable=false;displayTime=fs.time;
        if(fs.render==0)return false;
        for(int i=0;i<2;i++)views[i].h=new(7);
        var vs=new ViewState{h=new(11)};fixed(View* v=views){
            Check(xrLocateViews(session,new Locate{h=new(6),viewType=2,time=displayTime,space=space},ref vs,2,out uint n,v),"locate eyes");
            if(n!=2||(vs.flags&3)!=3)return false;
        }
        for(int i=0;i<2;i++){Eyes[i]=views[i].pose.Pose;Fovs[i]=views[i].fov;}
        drawable=true;return true;
    }
    public void End(bool rendered){
        if(!pending)return;pending=false;
        var end=new EndInfo{h=new(12),time=displayTime,blend=1};
        var projection=new Layer{h=new(35),space=space,count=2};
        ProjectionView* eyes=stackalloc ProjectionView[2];nint lp=(nint)(&projection);
        try{
            if(drawable&&rendered){
                for(int i=0;i<2;i++){
                    Check(xrAcquireSwapchainImage(chains[i],new Basic(55),out uint ix),"acquire eye");
                    Check(xrWaitSwapchainImage(chains[i],new Timeout{h=new(56),ns=long.MaxValue}),"wait eye");
                    try{
                        var target=Targets[i];
                        nint source=target && target.IsCreated()?target.GetNativeTexturePtr():0;
                        nint destination=images[i][ix].texture;
                        if(source==0 || destination==0)throw new InvalidOperationException("Missing eye texture during OpenXR submission");
                        DirectCopyResource(destination,source);
                    }
                    finally{Check(xrReleaseSwapchainImage(chains[i],new Basic(57)),"release eye");}
                    eyes[i]=new(){h=new(48),pose=views[i].pose,fov=views[i].fov,sub=new(){chain=chains[i],w=width[i],h=height[i]}};
                }
                projection.views=(nint)eyes;end.layers=(nint)(&lp);end.count=1;
            }
        }finally{Check(xrEndFrame(session,end),"xrEndFrame");}
        if(end.count>0&&++Submitted==1)log("First binocular projection submitted to the headset.");
    }
    public void Dispose(){
        if(pending){try{End(false);}catch{}}
        Hands?.Dispose();
        for(int i=0;i<2;i++){if(chains[i]!=0)xrDestroySwapchain(chains[i]);if(Targets[i]!=null){Targets[i].Release();UnityEngine.Object.Destroy(Targets[i]);}}
        if(space!=0)xrDestroySpace(space);if(session!=0)xrDestroySession(session);if(instance!=0)xrDestroyInstance(instance);
        if(events!=0)Marshal.FreeHGlobal(events);
        if(device!=0){SetDevicePointerFromCSharp(0);ReleaseNativeObject(device);}
    }
}

