using System;
using System.Linq;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using HarmonyLib;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using CosplayVR.Controls;
using N=System.Numerics;
using P=CosplayVR.Controls.Pose;
using O=UnityEngine.Object;

namespace CosplayVR;
[BepInPlugin("local.ricca.bonusvr","Ricca Bonus VR","1.10.0")]
public class Plugin:BasePlugin {
 internal static ConfigEntry<int> MaxEyePixels;
 internal static ConfigEntry<float> Size,Angle,Speed;
 internal static ConfigEntry<bool> Captions,Smooth,ShowActions;
 internal static BepInEx.Logging.ManualLogSource L;
 internal static bool bonus,playing;
 internal static bool InputFocused;
 internal static int exitRequests;
 public override void Load(){
  L=Log; MaxEyePixels=Config.Bind("Render","MaxEyePixels",1440,"Maximum eye texture dimension");
  Size=Config.Bind("Dialogue","Size",1f,"Subtitle scale, 0.8 to 1.4");
  Angle=Config.Bind("Dialogue","BelowCenter",13f,"Degrees below the centre of vision");
  Captions=Config.Bind("Dialogue","Show",true,"Show spoken text in the headset");
  ShowActions=Config.Bind("View","ShowActions",true,"Show the free-operation panel in the headset");
  Speed=Config.Bind("View","TravelSpeed",1f,"Movement speed in world units per second");
  Smooth=Config.Bind("View","SmoothTurn",false,"Enable smooth instead of snap turning");
  var h=new Harmony("local.ricca.bonusvr");
  var swap=typeof(ACT.MaterialSwapper);
  h.Patch(AccessTools.Method(swap,"Apply"),prefix:new HarmonyMethod(typeof(HeadsUp),nameof(HeadsUp.KeepOffenceChoice)));
  h.Patch(AccessTools.Method(swap,"ApplyMaterial"),prefix:new HarmonyMethod(typeof(HeadsUp),nameof(HeadsUp.KeepActorChoice)));
  h.Patch(AccessTools.Method(swap,"RegisterMaterialAnimator"),postfix:new HarmonyMethod(typeof(HeadsUp),nameof(HeadsUp.OffenceActorAdded)));
  h.Patch(AccessTools.Method(typeof(ACT.ADVActorControllerBase),"CutChangePostCallback"),postfix:new HarmonyMethod(typeof(HeadsUp),nameof(HeadsUp.OffenceCutChanged)));
  h.Patch(AccessTools.Method(typeof(ANV.NovelImageController),"CutChangePostCallback"),prefix:new HarmonyMethod(typeof(HeadsUp),nameof(HeadsUp.NovelPanelChanged)));
  h.Patch(AccessTools.Method(typeof(ANV.NovelImageController),"PreCullUpdate"),prefix:new HarmonyMethod(typeof(HeadsUp),nameof(HeadsUp.BeforeNovelPanel)));
  Hook(h,typeof(MainTitleController),"PressExtraButton",nameof(Extra));
  Hook(h,typeof(GalleryModeController),"OpenADVSceneCoroutine",nameof(Open));
  Hook(h,typeof(GalleryModeController),"Show",nameof(Back));
  Hook(h,typeof(ADVController),"InitADVFromPath",nameof(StartingDialogue));
  foreach(var name in new[]{"SetNextADVSceneInfo","SetNextATDSceneInfo"})
   Hook(h,typeof(APP.AppController),name,nameof(StartingReplay));
  foreach(var name in new[]{"PressStartButton","PressContinueButton"}) Hook(h,typeof(MainTitleController),name,nameof(Leave));
  Hook(h,typeof(GalleryModeController),"ChangeMainTitle",nameof(Leave));
  AddComponent<Driver>();
  Log.LogInfo("Headset gallery and replay navigation ready.");
 }
 static void Hook(Harmony h,Type t,string name,string callback){h.Patch(AccessTools.Method(t,name),prefix:new HarmonyMethod(typeof(Plugin),callback));}
 static void Extra(){bonus=true;playing=false;}
 static void Open(){playing=bonus;}
 internal static bool GalleryReplay(APP.ADVSceneInfo info)=>info!=null &&
   (info.nextSceneMode==APP.ADVSceneInfo.NextSceneMode.ReturnToSceneMode ||
    info.recollectionMode==APP.ADVSceneInfo.RecollectionMode.Recollection);
 static void StartingDialogue(APP.ADVSceneInfo __1){if(bonus && GalleryReplay(__1))playing=true;}
 static void StartingReplay(APP.ADVSceneInfo __2){if(bonus && GalleryReplay(__2))playing=true;}
 static void Back(){bonus=true;playing=false;}
 static void Leave(){playing=bonus=false;exitRequests++;}
}

public class Driver:MonoBehaviour {
 public Driver(IntPtr p):base(p){}
 bool wanted=Environment.GetCommandLineArgs().Contains("--ricca-bonus-vr"),anchored,rendered,oldBackground;
 int observedExits;
 bool wasBrowsing;
 TitleController title;
 int oldSync,oldRate;
 string status="";
 XrSession xr;
 readonly ControllerState controls=new(){HoldBForDialogue=true};
 readonly Camera[] eyes=new Camera[2],overlay=new Camera[2];
 readonly RenderTexture[] sceneTargets=new RenderTexture[2];
 GameObject rig; HeadsUp hud;
 Vector3 origin; Quaternion yaw;
 Camera last;
 Coroutine renderLoop;
 Camera frameCamera;
 ControlFrame frameControls;
 bool frameBrowsing,frameReady;
 ADVController adv; DialogController dialog;
 ATD.CameraController atdCamera;
 ACT.GameCamera gameCamera;
 ANV.NovelProgressController novel;
 float nextLookup;
 float nextReplayCheck;
 static Vector3 V(N.Vector3 p)=>new(p.X,p.Y,p.Z);
 static Quaternion Q(N.Quaternion q)=>new(q.X,q.Y,q.Z,q.W);
 void Update(){
  if(observedExits!=Plugin.exitRequests){observedExits=Plugin.exitRequests;wanted=false;status="";}
  if((Plugin.bonus || InTitle()) && Input.GetKeyDown(KeyCode.F8)){wanted=!wanted;status="";}
  if(Plugin.bonus && wanted && !Plugin.playing && Time.unscaledTime>=nextReplayCheck){
   nextReplayCheck=Time.unscaledTime+.3f;
   if(!string.Equals(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,"titleScene",StringComparison.OrdinalIgnoreCase)){
    adv=O.FindObjectOfType<ADVController>();atdCamera=O.FindObjectOfType<ATD.CameraController>();
    if((adv && Plugin.GalleryReplay(adv.sceneInfo)) || (atdCamera && atdCamera.isActiveAndEnabled))Plugin.playing=true;
   }
  }
  if(xr!=null && !wanted) StopVR();
 }
 static bool InTitle()=>string.Equals(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,"titleScene",StringComparison.OrdinalIgnoreCase);
 void OnGUI(){
  if(!Plugin.bonus && !InTitle())return;
  if(GUI.Button(new Rect(12,12,210,34),wanted?"关闭回想 VR  [F8]":"开启回想 VR  [F8]")){wanted=!wanted;status="";}
  if(status.Length>0)GUI.Box(new Rect(12,48,520,36),status);
 }
 void LateUpdate(){
  if(!wanted)return;
  try{
   Run();
   if(frameReady && renderLoop==null)renderLoop=StartCoroutine(RenderAfterAnimation().WrapToIl2Cpp());
  }catch(Exception ex){RenderFailed(ex);}
 }
 [HideFromIl2Cpp] void RenderFailed(Exception ex){Plugin.L.LogError(ex);StopVR();wanted=false;status="VR 启动或渲染失败，请连接头显后按 F8 重试。";}
 [HideFromIl2Cpp] System.Collections.IEnumerator RenderAfterAnimation(){
  var endOfFrame=new WaitForEndOfFrame();
  while(wanted){
   yield return endOfFrame;
   try{DrawPendingViews();}catch(Exception ex){renderLoop=null;RenderFailed(ex);}
  }
  renderLoop=null;
 }
 [HideFromIl2Cpp] void Run(){
  frameReady=false;
  if(xr!=null){xr.End(rendered);rendered=false;}
  if(Time.unscaledTime>=nextLookup){nextLookup=Time.unscaledTime+.3f;
   if(!adv||!adv.gameObject.activeInHierarchy)adv=O.FindObjectOfType<ADVController>();
   if(!dialog||!dialog.isActiveAndEnabled)dialog=O.FindObjectOfType<DialogController>();
   if(!atdCamera||!atdCamera.isActiveAndEnabled)atdCamera=O.FindObjectOfType<ATD.CameraController>();
   if(!gameCamera||!gameCamera.isActiveAndEnabled)gameCamera=O.FindObjectOfType<ACT.GameCamera>();
   if(!novel||!novel.isActiveAndEnabled)novel=O.FindObjectOfType<ANV.NovelProgressController>();
   if(!title && InTitle())title=O.FindObjectOfType<TitleController>();
  }
  // Some versions ask for mode or costume on the title canvas before loading the replay.
  bool browsing=InTitle() || (!Plugin.playing && !adv);
  Camera cam=null;
  if(atdCamera && atdCamera.isActiveAndEnabled) cam=atdCamera.CurrentCameraData?.camera;
  if((!cam || !cam.isActiveAndEnabled) && gameCamera && gameCamera.isActiveAndEnabled)cam=gameCamera.TargetCamera;
  if(!cam || !cam.isActiveAndEnabled) cam=Camera.main;
  if(!cam || !cam.isActiveAndEnabled){
   cam=null; int best=int.MinValue;
   foreach(var c in Camera.allCameras){
    if(!c || !c.enabled || c.cullingMask==0)continue;
    int score=(c.orthographic?0:8)+(c.targetTexture?0:4)+((c.cullingMask&1)!=0?2:0);
    if(score>best){best=score;cam=c;}
   }
  }
  if(!cam && xr==null && !browsing)return;
  if(xr==null){
   xr=new XrSession(m=>Plugin.L.LogInfo(m));
   oldBackground=Application.runInBackground;oldSync=QualitySettings.vSyncCount;oldRate=Application.targetFrameRate;
   Application.runInBackground=true;QualitySettings.vSyncCount=0;Application.targetFrameRate=-1;
   rig=new GameObject("Ricca VR rig");O.DontDestroyOnLoad(rig);
   for(int i=0;i<2;i++){
    eyes[i]=MakeCamera("Scene eye "+i);overlay[i]=MakeCamera("Dialogue eye "+i);
    sceneTargets[i]=new RenderTexture(xr.Targets[i].descriptor);
    sceneTargets[i].hideFlags=HideFlags.DontUnloadUnusedAsset;
    if(!sceneTargets[i].Create())throw new InvalidOperationException("VR scene texture allocation failed");
   }
   hud=new HeadsUp(rig.transform);
   controls.Reset();controls.ToggleMainPanel();
   controls.HapticOutput=(i,a,s)=>xr?.Hands?.TryPulse(i,a,s);
  }
  if(!xr.Begin())return;
  var a=xr.Eyes[0];var b=xr.Eyes[1];
  var head=new P((a.Position+b.Position)*.5f,N.Quaternion.Slerp(a.Rotation,b.Rotation,.5f));
  var hands=xr.Hands.Read(xr.Space,xr.DisplayTime);
  Plugin.InputFocused=xr.Focused;
  var lf=xr.Fovs[0];var rf=xr.Fovs[1];
  controls.LeftPanelEye=new PanelEye(a,lf.left,lf.right,lf.down,lf.up);
  controls.RightPanelEye=new PanelEye(b,rf.left,rf.right,rf.down,rf.up);
  controls.SmoothTurn=Plugin.Smooth.Value;controls.LocomotionSpeed=Math.Clamp(Plugin.Speed.Value,.2f,3);
  var f=controls.Update(head,hands.left,hands.right,Time.unscaledDeltaTime,xr.Focused);
  if(browsing && InTitle())hud.ClearOffenceChoices();
  if(browsing!=wasBrowsing){controls.Reset();controls.ToggleMainPanel();anchored=false;wasBrowsing=browsing;}
  hud.SetNovel(!browsing && novel && novel.isActiveAndEnabled?novel:null);
  hud.HandleNovelShortcut(ref f);
  if(hud.novelFree && !hud.NovelCamera){hud.novelFree=false;anchored=false;}
  bool free=hud.novelFree;
  if(free)cam=hud.NovelCamera;
  if(cam && (!anchored||last!=cam||f.Recentered)){controls.ResetNavigation();f.RigRotation=N.Quaternion.Identity;f.RigScale=1;f.OriginOffset=N.Vector3.Zero;
   if(last!=cam)Plugin.L.LogInfo("VR scene camera: "+cam.name);
   yaw=Quaternion.Euler(0,cam.transform.eulerAngles.y-Q(head.Rotation).eulerAngles.y,0);
   var position=cam.transform.position;
   if(free){
    // Authored panels can have steep, rolled cameras. Start beside the cast
    // at eye level and keep the tracking horizon level.
    foreach(var actor in novel.novelActorController.CharacterActorList){
     if(!actor || !actor.gameObject.activeInHierarchy)continue;
     var animator=actor.CharacterAnimator;
     var chest=animator && animator.isHuman?animator.GetBoneTransform(HumanBodyBones.Chest):null;
     var focus=chest?chest.position:actor.transform.position+Vector3.up*1.25f;
     position=focus-Quaternion.Euler(0,cam.transform.eulerAngles.y,0)*Vector3.forward*2;
     break;
    }
   }
   origin=position-yaw*V(head.Position);anchored=true;last=cam;
  }
  var center=f.TransformTrackingPose(head);
  hud.rays.Begin(f,hands.left,hands.right,Time.unscaledTime);
  bool next=xr.Focused && f.PlaybackRequested;
  if(browsing || !cam){
   hud.Browse(center,f,title,dialog);
  }else{
   hud.HideBrowser();
   if(hud.Update(center,f,adv,dialog,next)){anchored=false;}
   if(f.PanelVisible && free!=hud.novelFree)controls.ToggleMainPanel();
  }
  hud.rays.Draw(f,Time.unscaledTime);
  Canvas.ForceUpdateCanvases();
  frameCamera=cam;frameControls=f;frameBrowsing=browsing;frameReady=true;
 }
 // The native camera draws after spring-bone jobs and skinning. Sample both
 // eyes at the end of that same frame, after the original scene was drawn.
 [HideFromIl2Cpp] void DrawPendingViews(){
  if(!frameReady)return;
  frameReady=false;
  var cam=frameCamera;var f=frameControls;bool browsing=frameBrowsing;
  var a=xr.Eyes[0];var b=xr.Eyes[1];
  var previousTarget=RenderTexture.active;
  try{
  for(int i=0;i<2;i++){
   var eye=eyes[i];var overlayEye=overlay[i];var pose=f.TransformTrackingPose(i==0?a:b);
   if(cam)eye.CopyFrom(cam);
   eye.enabled=false;eye.targetTexture=sceneTargets[i];eye.rect=new Rect(0,0,1,1);
   bool reading=hud.novel && !hud.novelFree;
   eye.cullingMask=!browsing && !reading && cam ? cam.cullingMask & ~(1<<HeadsUp.Layer) : 0;
   if(hud.novelFree && cam && cam==hud.NovelCamera){
    var background=novel.novelActorController.MainCameraHolder.BGGameCamera;
    eye.cullingMask|=1|(background && background.TargetCamera?background.TargetCamera.cullingMask:0);
    eye.cullingMask&=~((1<<5)|(1<<HeadsUp.Layer));eye.clearFlags=CameraClearFlags.SolidColor;eye.backgroundColor=new Color(.07f,.075f,.09f);
   }
   if(browsing || reading || !cam){eye.clearFlags=CameraClearFlags.SolidColor;eye.backgroundColor=new Color(.06f,.075f,.10f);}
   eye.stereoTargetEye=StereoTargetEyeMask.None;eye.useOcclusionCulling=false;eye.allowMSAA=false;
   eye.nearClipPlane=.025f;eye.orthographic=false;
   var fr=xr.Fovs[i];var near=eye.nearClipPlane;
   var projection=Matrix4x4.Frustum(near*Mathf.Tan(fr.left),near*Mathf.Tan(fr.right),near*Mathf.Tan(fr.down),near*Mathf.Tan(fr.up),near,eye.farClipPlane);
   eye.transform.SetPositionAndRotation(origin+yaw*V(pose.Position),yaw*Q(pose.Rotation));
   eye.ResetWorldToCameraMatrix();eye.ResetCullingMatrix();
   if(eye.clearFlags==CameraClearFlags.Depth || eye.clearFlags==CameraClearFlags.Nothing)eye.clearFlags=CameraClearFlags.SolidColor;
   eye.projectionMatrix=projection;eye.Render();
   overlayEye.clearFlags=CameraClearFlags.Depth;overlayEye.cullingMask=1<<HeadsUp.Layer;overlayEye.targetTexture=sceneTargets[i];
   overlayEye.nearClipPlane=near;overlayEye.farClipPlane=100;overlayEye.projectionMatrix=projection;
   overlayEye.transform.SetPositionAndRotation(HeadsUp.Offset+V(pose.Position),Q(pose.Rotation));
   overlayEye.Render();
   // This player's built-in D3D11 camera renders both scene and UI upside-down
   // relative to an OpenXR swapchain. Flip the finished pair of layers together.
   Graphics.Blit(sceneTargets[i],xr.Targets[i],new Vector2(1,-1),new Vector2(0,1));
  }
  }finally{RenderTexture.active=previousTarget;}
  rendered=true;
 }
 [HideFromIl2Cpp] Camera MakeCamera(string n){var go=new GameObject(n);go.transform.SetParent(rig.transform,false);var c=go.AddComponent<Camera>();c.enabled=false;return c;}
 void OnDestroy(){StopVR();}
 [HideFromIl2Cpp] void StopVR(){
  if(renderLoop!=null){StopCoroutine(renderLoop);renderLoop=null;}
  frameReady=false;frameCamera=null;
  if(xr!=null){try{xr.Dispose();}finally{xr=null;Application.runInBackground=oldBackground;
   QualitySettings.vSyncCount=oldSync;Application.targetFrameRate=oldRate;}}
  foreach(var rt in sceneTargets)if(rt){rt.Release();O.Destroy(rt);}
  hud?.ClearOffenceChoices();hud?.rays.Dispose();
  hud?.CloseOutfits();if(rig)O.Destroy(rig);rig=null;hud=null;last=null;adv=null;dialog=null;atdCamera=null;gameCamera=null;novel=null;nextLookup=0;anchored=rendered=false;controls.Reset();
 }
}
