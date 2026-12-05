using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using CosplayVR.Controls;
using N = System.Numerics;
using P = CosplayVR.Controls.Pose;

namespace CosplayVR;

internal sealed partial class HeadsUp
{
    private const int Slots = 4;
    private const int RowHeight = 70;
    private const int HeadingHeight = 90;
    private readonly List<(Button button, string name, Sprite image,string kind)> entries = new();
    private readonly Text[] browserRows = new Text[7];
    private readonly Image[] tiles=new Image[Slots], previews=new Image[Slots];
    private readonly Text[] titles=new Text[Slots], pageLinks=new Text[2];
    private RectTransform grid;
    private RectTransform browser;
    private Text browserTitle, galleryOutfits;
    private GalleryModeController loadedGallery;
    private float scanAfter, acceptAfter, returnStarted;
    private bool browserClick;
    private int browserPage;
    private bool askingReturn, returning;

    private void InitBrowser()
    {
        browser=Surface("Bonus gallery",820,HeadingHeight+browserRows.Length*RowHeight,.94f);
        browserTitle=Label(browser,40,browser.sizeDelta.y/2-45,790,82);
        MakeRows(browser,browserRows,RowHeight,HeadingHeight,34);
        grid=Node("Gallery grid",browser,820,580);
        galleryOutfits=Label(grid,32,248,205,65);
        galleryOutfits.rectTransform.anchoredPosition=new Vector2(295,248);
        
        for(int i=0;i<Slots;i++)
        {
            var tile=Node("Replay card",grid,380,207);
            tile.anchoredPosition=new Vector2(i%2==0?-198:198,i/2==0?104:-110);
            tiles[i]=tile.gameObject.AddComponent<Image>();
            var rect=Node("Original thumbnail",tile,364,157);
            rect.anchoredPosition=new Vector2(0,21);
            previews[i]=rect.gameObject.AddComponent<Image>();
            previews[i].preserveAspect=true;
            previews[i].raycastTarget=false;
            titles[i]=Label(tile,27,-79,366,44);
        }
        for(int i=0;i<2;i++){
            pageLinks[i]=Label(grid,31,-251,370,65);
            pageLinks[i].rectTransform.anchoredPosition=new Vector2(i==0?-198:198,-251);
        }
        Visible(grid,false);
    }

    private void HideReplayLayers()
    {
        Visible(caption,false);Visible(wrist,false);Visible(settings,false);
        illustration.Recenter();
    }

    internal void HideBrowser()
    {
        if(!askingReturn && !returning)Visible(browser,false);
    }

    private int AimAtBrowser(P head,ControlFrame f,bool cards=false)
    {
        var pose=InFront(head,1.55f,3,f.RigScale);
        var size=new N.Vector2(1.22f,1.22f*browser.sizeDelta.y/820)*f.RigScale;
        Place(browser,pose,size);
        Visible(browser,true);
        if(!rays.Pick(f,pose,size,out var uv,out browserClick))return -1;
        if(cards)
        {
            var point=new Vector2((uv.X-.5f)*820,(.5f-uv.Y)*580);
            if(galleryOutfits.rectTransform.rect.Contains(point-galleryOutfits.rectTransform.anchoredPosition))return Slots+2;
            for(int i=0;i<Slots;i++){
                var r=tiles[i].rectTransform;
                if(r.rect.Contains(point-r.anchoredPosition))return i;
            }
            for(int i=0;i<2;i++){
                var r=pageLinks[i].rectTransform;
                if(r.rect.Contains(point-r.anchoredPosition))return Slots+i;
            }
            return -1;
        }
        float y=uv.Y*browser.sizeDelta.y-HeadingHeight;
        return y<0 ? -1 : Math.Min(browserRows.Length-1,(int)(y/RowHeight));
    }

    private void Row(int index,string value,bool enabled,int aimed)
    {
        var t=browserRows[index];
        Line(t,value,enabled && index==aimed);
        if(!enabled)t.color=new Color(.58f,.63f,.68f);
    }

    private void ClearRows()
    {
        for(int i=0;i<browserRows.Length;i++)Row(i,"",false,-1);
    }

    private bool Pressed(ControlFrame f,int row)
    {
        if(row<0 || !browserClick || Time.unscaledTime<acceptAfter)return false;
        acceptAfter=Time.unscaledTime+.22f;
        return true;
    }

    private static bool Ready(Button b)=>b && b.isActiveAndEnabled && b.IsInteractable();

    private void ReadGallery(GalleryModeController g)
    {
        loadedGallery=g;
        scanAfter=Time.unscaledTime+.6f;
        entries.Clear();
        var app=APP.App.instance;
        var assets=app?.advAssetManager;
        if(assets==null || !g.thumbsLayoutGroup)return;
        var buttons=g.thumbsLayoutGroup.GetComponentsInChildren<Button>(true);
        var list=g.listViewButtonList;
        var map=g.listViewButtonIndexToSceneIndexList;
        for(int i=0;i<buttons.Length;i++)
        {
            var button=buttons[i];
            if(!Ready(button))continue;
            int listIndex=list==null ? -1 : list.IndexOf(button);
            int scene=listIndex>=0 && map!=null && listIndex<map.Count ? map[listIndex] : i;
            if(scene<0 || scene>=assets.GetSceneCount())continue;
            var info=assets.GetSceneInfoByIdx(scene);
            if(info==null || !app.commonSaveFile.ADVSceneIsOpened(info.name))continue;
            string name=app.advLangTextManager?.TryGet(info.name);
            if(string.IsNullOrWhiteSpace(name))name=info.name;
            Sprite sprite=null;
            foreach(var image in button.GetComponentsInChildren<Image>(true))
                if(image.name=="thumb"){sprite=image.overrideSprite?image.overrideSprite:image.sprite;break;}
            var kind=info.ParseSceneMode() switch{
                APP.ADVAssetManager.SceneMode.ANV=>"Novel",
                APP.ADVAssetManager.SceneMode.ATD or APP.ADVAssetManager.SceneMode.ACT=>"3D",
                _ when info.name.StartsWith("SceneANV_",StringComparison.OrdinalIgnoreCase)=>"Novel",
                _ when info.name.StartsWith("Scene3D_",StringComparison.OrdinalIgnoreCase)=>"3D",
                _ when info.CGCount>0 || info.name.StartsWith("album",StringComparison.OrdinalIgnoreCase)=>"图集",
                _=>"剧情"
            };
            entries.Add((button,CaptionPages.Plain(name),sprite,kind));
        }
        browserPage=Math.Clamp(browserPage,0,Math.Max(0,(entries.Count-1)/Slots));
    }

    internal void Browse(P head,ControlFrame f,TitleController title,DialogController dialog)
    {
        autoRead=false;autoOwner=null;readAfter=0;
        wardrobeOpen=false;Visible(wardrobe,false);
        HideReplayLayers();
        Visible(actions,false);
        // The gallery and its modal consume their own ray, including when a wrist menu
        // was open in the preceding scene. A held trigger cannot accept the next modal.
        f.PanelVisible=f.WristVisible=false;
        if(Time.unscaledTime<acceptAfter)f.LeftTriggerDown=f.RightTriggerDown=false;
        if(UpdateChoices(head,f,dialog)){Visible(browser,false);return;}
        var g=title?title.sceneModeController:null;
        bool cards=Plugin.bonus && g && g.IsInitialized && g.gameObject.activeInHierarchy &&
            g.uiParent && g.uiParent.activeInHierarchy;
        if(outfitOpen){
            if(cards && outfitGallery){DrawOutfits(head,f,g);return;}
            CloseOutfits();
        }
        browserTitle.rectTransform.sizeDelta=new Vector2(cards?575:790,82);
        browserTitle.rectTransform.anchoredPosition=new Vector2(cards?-108:0,245);
        int row=AimAtBrowser(head,f,cards);
        Visible(grid,cards);
        if(cards)
        {
            ClearRows();
            askingReturn=returning=false;
            if(loadedGallery!=g || Time.unscaledTime>=scanAfter)ReadGallery(g);
            int pageCount=Math.Max(1,(entries.Count+Slots-1)/Slots);
            Line(browserTitle,entries.Count==0?"附赠回想 · 当前存档暂无可选回想":$"附赠回想　{browserPage+1} / {pageCount}");
            for(int i=0;i<Slots;i++)
            {
                int index=browserPage*Slots+i;
                Visible(tiles[i].rectTransform,index<entries.Count);
                if(index>=entries.Count)continue;
                var entry=entries[index];
                bool aimed=Ready(entry.button) && row==i;
                tiles[i].color=aimed?new Color(.11f,.36f,.36f):new Color(.10f,.13f,.17f);
                if(previews[i].sprite!=entry.image)previews[i].sprite=entry.image;
                previews[i].enabled=entry.image;
                Line(titles[i],$"【{entry.kind}】{entry.name}",aimed);
            }
            Line(pageLinks[0],browserPage>0?"上一页":"",row==Slots);
            Line(pageLinks[1],browserPage+1<pageCount?"下一页":"",row==Slots+1);
            Line(galleryOutfits,"选择服装",row==Slots+2);
            if(!Pressed(f,row))return;
            if(row==Slots+2){OpenOutfits(true);return;}
            if(row==Slots)browserPage=Math.Max(0,browserPage-1);
            else if(row==Slots+1)browserPage=Math.Min(pageCount-1,browserPage+1);
            else
            {
                int index=browserPage*Slots+row;
                if(index<entries.Count && Ready(entries[index].button))entries[index].button.onClick.Invoke();
            }
            return;
        }
        ClearRows();
        var main=title?title.mainTitleController:null;
        bool canEnter=!Plugin.bonus && main && main.IsInitialize && main.gameObject.activeInHierarchy;
        Line(browserTitle,returning?"正在返回附赠回想…":canEnter?"圣骑士莉卡物语":"正在加载…");
        if(canEnter)
        {
            Row(2,"进入附赠回想",true,row);
            if(row==2 && Pressed(f,row))main.PressExtraButton();
        }
    }

    private void ReturnPrompt(P head,ControlFrame f)
    {
        Visible(grid,false);
        HideReplayLayers();
        Visible(choices,false);
        int row=AimAtBrowser(head,f);
        ClearRows();
        if(returning && Time.unscaledTime-returnStarted<12)
        {
            Line(browserTitle,"正在返回附赠回想…");
            return;
        }
        returning=false;
        Line(browserTitle,"结束当前回想，返回附赠列表？");
        Row(2,"返回附赠列表",true,row);
        Row(3,"继续观看",true,row);
        if((row!=2 && row!=3) || !Pressed(f,row))return;
        askingReturn=false;
        Visible(browser,false);
        if(row==3)return;
        returning=true;
        returnStarted=Time.unscaledTime;
        APP.App.appController.ChangeTitleScene(APP.AppController.NextTitleSceneInfo.Mode.SceneGallery,APP.SceneKind.ACTorADV);
    }
}
