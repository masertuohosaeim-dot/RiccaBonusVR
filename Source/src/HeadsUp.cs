using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using CosplayVR.Controls;
using N = System.Numerics;
using P = CosplayVR.Controls.Pose;

namespace CosplayVR;

internal sealed partial class HeadsUp
{
    internal const int Layer = 30;
    internal static readonly Vector3 Offset = new(900,900,900);
    private readonly Font font;
    private static Font sharedFont;
    private readonly Illustration illustration;
    internal ANV.NovelProgressController novel;
    internal bool novelFree;
    internal Camera NovelCamera=>novel && novel.novelActorController && novel.novelActorController.IsInitialized
        ?novel.novelActorController.MainCameraHolder?.MainCamera:null;
    internal void SetNovel(ANV.NovelProgressController value){
        if(novel!=value || (novelFree && !value)){
            novel=value;novelFree=false;wardrobeOpen=novelOffenceOpen=false;
            novelAppearanceRedrawFrame=0;
            novelWearer=null;novelGarments.Clear();
            illustration.Recenter();
        }
    }
    internal bool ToggleNovel(){
        if(!NovelCamera || askingReturn || returning || haveChoice)return false;
        novelFree=!novelFree;illustration.Recenter();return true;
    }
    internal void HandleNovelShortcut(ref ControlFrame f){
        if(!novel || !f.ToggleActionsRequested)return;
        if(!f.PanelVisible && !f.WristVisible)ToggleNovel();
        f.ToggleActionsRequested=false;
    }
    internal readonly HandRays rays;
    private readonly Transform rig;
    private readonly RectTransform caption, settings, wrist, choices;
    private readonly Text speaker, body, question;
    private readonly Text[] settingsRows = new Text[11], wristRows = new Text[4], choiceRows = new Text[5];
    private bool autoRead;
    private float nextFastStep;
    private float pendingNextUntil;
    private int pendingLine;
    private bool waitForBRelease;
    private float readAfter;
    private ADVController autoOwner;
    private readonly List<Button> buttons = new();
    private string previous = "";
    private string[] pages = {""};
    private int page, choicePage;
    private bool haveChoice;
    private float nextChoiceScan;
    private IntPtr dialogId;

    internal HeadsUp(Transform rig)
    {
        this.rig = rig;
        if(!sharedFont)
        {
            var families = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(
                new[]{"Microsoft YaHei","Microsoft JhengHei","Yu Gothic","Arial"});
            sharedFont = new Font(IL2CPP.il2cpp_object_new(Il2CppClassPointerStore<Font>.NativeClassPtr));
            Font.Internal_CreateDynamicFont(sharedFont,families,42);
            if(!sharedFont)sharedFont=Resources.GetBuiltinResource<Font>("Arial.ttf");
        }
        font=sharedFont;
        rays=new HandRays(rig);
        illustration=new Illustration(rig);
        caption = Surface("Dialogue",960,180,.75f);
        speaker = Label(caption,34,62,926,42);
        speaker.color = new Color(.75f,.9f,1);
        body = Label(caption,51,-23,926,130);
        settings = Surface("VR settings",720,935,.91f);
        wrist = Surface("Wrist shortcuts",420,340,.93f);
        choices = Surface("Dialogue choices",900,540,.93f);
        question = Label(choices,34,212,856,100);
        MakeRows(settings,settingsRows,85,0,37);
        MakeRows(wrist,wristRows,85,0,35);
        MakeRows(choices,choiceRows,86,110,34);
        InitBrowser();
        InitActions();
        InitWardrobe(); InitOutfits();
    }

    private RectTransform Node(string name, Transform parent, float width, float height)
    {
        var go = new GameObject(name, Il2CppType.Of<RectTransform>());
        go.layer = Layer;
        var r = go.GetComponent<RectTransform>();
        r.SetParent(parent,false);
        r.sizeDelta = new Vector2(width,height);
        return r;
    }
    private RectTransform Surface(string name,int width,int height,float opacity)
    {
        var r = Node(name,rig,width,height);
        var canvas = r.gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 100;
        var image = r.gameObject.AddComponent<Image>();
        image.color = new Color(.025f,.033f,.046f,opacity);
        image.raycastTarget = false;
        r.gameObject.SetActive(false);
        return r;
    }
    private Text Label(RectTransform owner,int size,float y,float width,float height)
    {
        var r = Node("Text",owner,width,height);
        r.anchoredPosition = new Vector2(0,y);
        var text = r.gameObject.AddComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = size * 2 / 3;
        text.resizeTextMaxSize = size;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.supportRichText = false;
        text.raycastTarget = false;
        return text;
    }
    private void MakeRows(RectTransform parent,Text[] rows,int rowH,int top,int size)
    {
        for (int i=0;i<rows.Length;i++)
            rows[i] = Label(parent,size,parent.sizeDelta.y/2-top-(i+.5f)*rowH,parent.sizeDelta.x-20,rowH-4);
    }
    private static void Visible(RectTransform r,bool on)
    {
        if (r.gameObject.activeSelf!=on) r.gameObject.SetActive(on);
    }
    private static void Place(RectTransform r,P pose,N.Vector2 size)
    {
        r.SetPositionAndRotation(Offset+new Vector3(pose.Position.X,pose.Position.Y,pose.Position.Z),
            new Quaternion(pose.Rotation.X,pose.Rotation.Y,pose.Rotation.Z,pose.Rotation.W));
        r.localScale = new Vector3(size.X/r.sizeDelta.x,size.Y/r.sizeDelta.y,size.X/r.sizeDelta.x);
    }
    private static void Line(Text t,string value,bool selected=false)
    {
        if (t.text!=value) t.text=value;
        t.color=selected ? new Color(.35f,1,.82f) : Color.white;
    }
    private static P InFront(P head,float distance,float down,float scale)
    {
        var tilt = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitX,down*MathF.PI/180);
        return head.Compose(new P(N.Vector3.Transform(N.Vector3.UnitZ*distance*scale,tilt),tilt));
    }
    internal bool Update(P head,ControlFrame f,ADVController adv,DialogController dialog,bool next)
    {
        if(SyncOffenceChoices())RefreshNovelArt();
        if(novelAppearanceRedrawFrame!=0 && Time.frameCount>=novelAppearanceRedrawFrame){
            novelAppearanceRedrawFrame=0;
            var image=novel?novel.imageController:null;
            if(image && image.IsInitialized){image.SetDirty();image.FullStepRender();}
        }
        TickOutfits();
        if(outfitOpen && !outfitGallery){
            if(f.PanelVisible && !f.WristVisible){DrawOutfits(head,f,null);return false;}
            CloseOutfits();
        }
        if(autoOwner!=adv){autoRead=false;autoOwner=adv;pendingNextUntil=0;}
        if(!novelFree || !Plugin.InputFocused || f.PanelVisible || f.WristVisible || askingReturn || returning)
            pendingNextUntil=0;
        if(!f.FastDialogueHeld){waitForBRelease=false;nextFastStep=0;}
        if(f.FastDialogueHeld && (f.PanelVisible || f.WristVisible || askingReturn || returning))waitForBRelease=true;
        if(!f.PanelVisible || f.WristVisible)wardrobeOpen=false;
        if(!wardrobeOpen)Visible(wardrobe,false);
        bool recenter=false;
        if(askingReturn || returning){
            Visible(actions,false);
            ReturnPrompt(head,f);
            return false;
        }
        if(f.Recentered)illustration.Recenter();
        if(novelFree)illustration.Recenter();
        else illustration.Update(adv,novel?novel.imageController:null,head,f.RigScale);
        if(wardrobeOpen){
            ShowWardrobe(head,f);
            return false;
        }
        Visible(settings,f.PanelVisible && !f.WristVisible);
        Visible(wrist,f.WristVisible);
        if (f.PanelVisible && !f.WristVisible)
        {
            var pose=InFront(head,1.5f,0,f.RigScale);
            var size=new N.Vector2(.86f,1.015f)*f.RigScale;
            Place(settings,pose,size);
            int row = rays.Pick(f,pose,size,out var uv,out bool pressed) ? Math.Min(10,(int)(uv.Y*11)) : -1;
            if (row>=0 && pressed)
            {
                switch(row)
                {
                    case 0: Plugin.Captions.Value=!Plugin.Captions.Value; break;
                    case 1: Plugin.Size.Value=Cycle(Plugin.Size.Value,.8f,1.4f,.2f); break;
                    case 2: Plugin.Angle.Value=Cycle(Plugin.Angle.Value,7,19,3); break;
                    case 3: Plugin.Speed.Value=Cycle(Plugin.Speed.Value,.5f,2,.5f); break;
                    case 4: Plugin.Smooth.Value=!Plugin.Smooth.Value; break;
                    case 5: if(NovelCamera)ToggleNovel();else illustration.Recenter();recenter=true; break;
                    case 6: askingReturn=true; break;
                    case 7: if(adv){autoRead=!autoRead;readAfter=0;} break;
                    case 8:
                        if(novel){wardrobeOpen=novelOffenceOpen=true;}
                        else Plugin.ShowActions.Value=!Plugin.ShowActions.Value;
                        break;
                    case 10: OpenOutfits(false);break;
                    case 9: wardrobeOpen=true;novelOffenceOpen=false;wardrobePage=0;break;
                }
            }
            Line(settingsRows[0],"对白字幕　"+(Plugin.Captions.Value?"开":"关"),row==0);
            Line(settingsRows[1],$"字幕大小　{Plugin.Size.Value:0.0} 倍",row==1);
            Line(settingsRows[2],$"字幕位置　视线下方 {Plugin.Angle.Value:0}°",row==2);
            Line(settingsRows[3],$"移动速度　{Plugin.Speed.Value:0.0}",row==3);
            Line(settingsRows[4],"转向　"+(Plugin.Smooth.Value?"平滑":"分段"),row==4);
            Line(settingsRows[5],NovelCamera?(novelFree?"切换至阅读成品分镜　[Y]":"切换至自由活动　[Y]"):"回到当前剧情机位",row==5);
            Line(settingsRows[6],"结束本段，返回附赠",row==6);
            Line(settingsRows[7],"自动播放　"+(autoRead?"开":"关"),row==7);
            Line(settingsRows[8],novel?"攻方自定义":"自由操作栏　"+(Plugin.ShowActions.Value?"显示":"隐藏"),row==8);
            Line(settingsRows[9],"分部位穿脱",row==9);
            Line(settingsRows[10],"选择整套服装",row==10);
        }
        if (f.WristVisible)
        {
            Place(wrist,f.WristPose,f.WristSize);
            int row=rays.Pick(f,f.WristPose,f.WristSize,out var uv,out bool pressed) ? Math.Min(3,(int)(uv.Y*4)) : -1;
            if (pressed && row==0) next=true;
            if (pressed && row==1){illustration.Recenter();recenter=true;}
            if (pressed && row==2) askingReturn=true;
            if (pressed && row==3 && adv){autoRead=!autoRead;readAfter=0;}
            Line(wristRows[0],"下一页 / 下一句",row==0);
            Line(wristRows[1],"回到剧情机位",row==1);
            Line(wristRows[2],"返回附赠",row==2);
            Line(wristRows[3],"自动播放　"+(autoRead?"开":"关"),row==3);
        }
        bool choice=UpdateChoices(head,f,dialog);
        if(novelFree && adv && Plugin.InputFocused && f.ToggleAutoReadRequested &&
            !choice && !f.PanelVisible && !f.WristVisible){
            autoRead=!autoRead;readAfter=0;
        }
        if(choice && f.FastDialogueHeld)waitForBRelease=true;
        var msg = adv && adv.gameObject.activeInHierarchy && adv.isShowMessageUI ? adv.messageUI : null;
        var source = msg?.messageText;
        bool readable = !choice && source && source.gameObject.activeInHierarchy && source.uiText && source.uiText.isActiveAndEnabled;
        var raw = readable ? source.currentStrippedTagText : "";
        if (readable && string.IsNullOrWhiteSpace(raw)) raw=source.uiText.text;
        if (raw!=previous)
        {
            pendingNextUntil=0;
            previous=raw;
            pages=CaptionPages.Split(raw);
            page=0;
            readAfter=0;
        }
        bool shown=readable && Plugin.Captions.Value && !string.IsNullOrWhiteSpace(raw);
        UpdateActions(head,f,!choice && !f.PanelVisible && !f.WristVisible && !askingReturn && !returning,adv);
        Visible(caption,shown);
        if (shown)
        {
            float factor=Math.Clamp(Plugin.Size.Value,.8f,1.4f)*f.RigScale;
            Place(caption,InFront(head,1.45f,Math.Clamp(Plugin.Angle.Value,4,26),f.RigScale),new N.Vector2(1.02f,.19125f)*factor);
            string name=msg.nameText && msg.nameText.isActiveAndEnabled ? CaptionPages.Plain(msg.nameText.text) : "";
            string title=pages.Length>1 ? $"{name}　{page+1}/{pages.Length}" : name;
            if(novelFree && autoRead)title=title.Length>0?title+"　· 自动阅读":"自动阅读";
            if (speaker.text!=title) speaker.text=title;
            if (body.text!=pages[page]) body.text=pages[page];
        }
        bool paused=!readable || choice || f.PanelVisible || f.WristVisible || askingReturn || returning || !Plugin.InputFocused;
        if(paused)pendingNextUntil=0;
        bool turnPage=shown && page+1<pages.Length;
        bool autoNext=false;
        if(!autoRead || paused) readAfter=0;
        else
        {
            if(readAfter==0)readAfter=Time.unscaledTime+Math.Clamp(1.1f+pages[page].Length*.14f,2f,7f);
            bool voicePlaying=adv.audioModule!=null && adv.audioModule.IsPlayingVoice;
            autoNext=Time.unscaledTime>=readAfter && (turnPage || (source.IsCompleteDisplayText && !voicePlaying));
        }
        bool fast=f.FastDialogueHeld && !waitForBRelease && Time.unscaledTime>=nextFastStep;
        if(novelFree && f.NextLineRequested && !paused){
            pendingLine=adv.currentScenarioLineIdx;pendingNextUntil=Time.unscaledTime+1.25f;
        }
        bool pending=pendingNextUntil>Time.unscaledTime && adv && pendingLine==adv.currentScenarioLineIdx;
        if((f.NextLineRequested || fast || pending) && !paused && !string.IsNullOrWhiteSpace(raw))
        {
            readAfter=0;nextFastStep=Time.unscaledTime+.16f;
            if(!source.IsCompleteDisplayText)source.ForceCompleteDisplayText();
            if(adv.nextButton && adv.nextButton.isActiveAndEnabled && adv.nextButton.IsInteractable()){
                pendingNextUntil=0;adv.PressNextMessageButton();
            }
        }
        else if ((next || autoNext) && !choice && !f.PanelVisible && readable)
        {
            if (turnPage){page++;readAfter=0;}
            else if (!source.IsCompleteDisplayText){source.ForceCompleteDisplayText();readAfter=0;}
            else if (adv.nextButton && adv.nextButton.isActiveAndEnabled && adv.nextButton.IsInteractable()){
                adv.PressNextMessageButton();readAfter=0;
            }
        }
        return recenter;
    }
    private static float Cycle(float current,float min,float max,float step)
    {
        float n=MathF.Round((current-min)/step)*step+min+step;
        return n>max+.001f ? min : n;
    }
    private bool UpdateChoices(P head,ControlFrame f,DialogController d)
    {
        bool active=d && d.isActiveAndEnabled && d.dialogText && d.dialogText.isActiveAndEnabled;
        if (!active) { Visible(choices,false); haveChoice=false; dialogId=IntPtr.Zero; buttons.Clear(); return false; }
        if (dialogId!=d.Pointer || Time.unscaledTime>=nextChoiceScan)
        {
            dialogId=d.Pointer;
            nextChoiceScan=Time.unscaledTime+.15f;
            buttons.Clear();
            foreach(var b in d.GetComponentsInChildren<Button>(false))
                if (b && b.isActiveAndEnabled && b.IsInteractable()) buttons.Add(b);
        }
        bool open=buttons.Count>0;
        if (!haveChoice) choicePage=0;
        haveChoice=open;
        Visible(choices,open && !f.PanelVisible && !f.WristVisible);
        if (!open || f.PanelVisible || f.WristVisible) return open;
        int count=(buttons.Count+3)/4;
        choicePage=Math.Min(choicePage,count-1);
        var pose=InFront(head,1.45f,7,f.RigScale);
        var size=new N.Vector2(1,.6f)*f.RigScale;
        Place(choices,pose,size);
        int row=-1;
        if (rays.Pick(f,pose,size,out var uv,out bool pressed))
        {
            float fromTop=uv.Y*540-110;
            if (fromTop>=0) row=Math.Min(4,(int)(fromTop/86));
        }
        Line(question,CaptionPages.Plain(d.dialogText.text));
        for (int i=0;i<4;i++)
        {
            int index=choicePage*4+i;
            var b=index<buttons.Count?buttons[index]:null;
            string value="";
            if (b)
            {
                var label=b.GetComponentInChildren<TextMeshProUGUI>();
                value=label ? CaptionPages.Plain(label.text) : "";
                if (value.Length==0) value=b==d.closeButton?"关闭":b==d.okButton?"确定":b==d.cancelButton?"取消":b==d.backButton?"返回":b==d.yesButton?"是":b==d.noButton?"否":b.name;
            }
            Line(choiceRows[i],value,row==i);
        }
        Line(choiceRows[4],count>1?$"更多选项　{choicePage+1}/{count}":"",row==4);
        if (pressed && row>=0)
        {
            if (row==4) choicePage=(choicePage+1)%count;
            else if (choicePage*4+row<buttons.Count)
            {
                var b=buttons[choicePage*4+row];
                if (b && b.isActiveAndEnabled && b.IsInteractable()) b.onClick.Invoke();
                nextChoiceScan=0;
            }
        }
        return open;
    }
}
