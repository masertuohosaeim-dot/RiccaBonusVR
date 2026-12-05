using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using CosplayVR.Controls;
using Kind=APP.App.CustomizedCharacterKind;
using Save=APP.App.CommonCostumeSaveFile;
using P=CosplayVR.Controls.Pose;
using N=System.Numerics;
using O=UnityEngine.Object;

namespace CosplayVR;

internal sealed partial class HeadsUp
{
    private RectTransform outfitPanel;
    private const int PageColumns=5;
    private const int PagesPerGroup=25;
    private RectTransform pagePicker;
    private Text cancelPage, previousGroup, nextGroup;
    private readonly Image[] pageButtons=new Image[PagesPerGroup];
    private readonly Text[] pageNumbers=new Text[PagesPerGroup];
    private int pageGroup;
    private Text outfitTitle, outfitBack, outfitCharacter, outfitPrev, outfitNext, outfitBackFive, outfitForwardFive;
    private readonly RawImage[] outfitImages=new RawImage[Slots];
    private readonly Text[] outfitLabels=new Text[Slots];
    private readonly Image[] outfitCards=new Image[Slots];
    private readonly List<int> outfitIndices=new();
    private readonly List<Kind> outfitKinds=new();
    private readonly Dictionary<int,Texture2D> outfitPictures=new();
    private readonly Dictionary<Kind,int> chosenOutfits=new();
    private readonly Dictionary<Kind,ACT.PlayerCustomizeParameter> outfitProfiles=new();
    private readonly Dictionary<Kind,float> loadingSince=new();

    private readonly HashSet<Kind> failedOutfits=new();
    private bool outfitOpen,outfitGallery;
    private Kind outfitKind;
    private int outfitPage;
    private float nextOutfitScan;
    private static string KindLabel(Kind k)=>k==Kind.Ricca?"莉卡":"克拉蕾特";

    private void InitOutfits(){
        outfitPanel=Surface("Gallery costumes",820,580,.96f);
        outfitTitle=Label(outfitPanel,33,246,420,72);
        outfitBack=OutfitLink("返回", -323,246,150);
        outfitCharacter=OutfitLink("",310,246,190);
        outfitBackFive=OutfitLink("",-297,-251,190);
        outfitPrev=OutfitLink("",-99,-251,190);
        outfitNext=OutfitLink("",99,-251,190);
        outfitForwardFive=OutfitLink("",297,-251,190);
        for(int i=0;i<Slots;i++){
            var r=Node("Costume card",outfitPanel,191,368);
            r.anchoredPosition=new Vector2((i-1.5f)*198,0);
            outfitCards[i]=r.gameObject.AddComponent<Image>();
            var art=Node("Saved costume thumbnail",r,183,310);
            art.anchoredPosition=new Vector2(0,23);
            outfitImages[i]=art.gameObject.AddComponent<RawImage>();
            outfitImages[i].raycastTarget=false;
            outfitLabels[i]=Label(r,25,-151,188,50);
        }
        pagePicker=Node("Choose costume page",outfitPanel,820,580);
        pagePicker.gameObject.AddComponent<Image>().color=new Color(.025f,.033f,.046f,1);
        Line(Label(pagePicker,34,246,420,72),"选择页码");
        cancelPage=Label(pagePicker,29,246,150,70);
        cancelPage.rectTransform.anchoredPosition=new Vector2(-323,246);
        previousGroup=Label(pagePicker,29,-251,290,70);
        previousGroup.rectTransform.anchoredPosition=new Vector2(-198,-251);
        nextGroup=Label(pagePicker,29,-251,290,70);
        nextGroup.rectTransform.anchoredPosition=new Vector2(198,-251);
        for(int i=0;i<PagesPerGroup;i++){
            var button=Node("Page number",pagePicker,140,69);
            button.anchoredPosition=new Vector2((i%PageColumns-2)*151,158-i/PageColumns*79);
            pageButtons[i]=button.gameObject.AddComponent<Image>();
            pageNumbers[i]=Label(button,37,0,135,64);
        }
        Visible(pagePicker,false);
    }
    private Text OutfitLink(string label,float x,float y,float width){
        var t=Label(outfitPanel,29,y,width,70);
        t.rectTransform.anchoredPosition=new Vector2(x,y);Line(t,label);return t;
    }
    private void ClearOutfitImages(){
        foreach(var image in outfitImages)if(image)image.texture=null;
        foreach(var image in outfitPictures.Values)if(image)O.Destroy(image);
        outfitPictures.Clear();
    }
    internal void CloseOutfits(){
        outfitOpen=false;ClearOutfitImages();if(outfitPanel)Visible(outfitPanel,false);
        if(pagePicker)Visible(pagePicker,false);
    }
    private void OpenOutfits(bool gallery){
        CloseOutfits();
        outfitOpen=true;outfitGallery=gallery;outfitKinds.Clear();
        var save=APP.App.instance.commonCostumeSaveFile;
        foreach(var k in new[]{Kind.Ricca,Kind.Claret})
            if(save.GetSlotCount(k)>0)outfitKinds.Add(k);
        if(outfitKinds.Count>0 && !outfitKinds.Contains(outfitKind))outfitKind=outfitKinds[0];
        if(!gallery && nativeActions && nativeActions.actorController){
            var actor=nativeActions.actorController.CurrentDeffenceActorData?.characterActor;
            if(actor && outfitKinds.Contains(actor.LoadCharacterKind))outfitKind=actor.LoadCharacterKind;
        }
        LoadOutfitList();
    }
    private void LoadOutfitList(){
        ClearOutfitImages();outfitIndices.Clear();outfitPage=0;
        var app=APP.App.instance;var save=app.commonCostumeSaveFile;
        string current=app.commonSaveFile.GetSceneModeCostumeSlotName(outfitKind);
        for(int i=0;i<save.GetSlotCount(outfitKind);i++){
            string key=Save.GetDictionaryKey(outfitKind,i);
            if(!save.dictionary.ContainsKey(key) || save.GetCostumeSlot(outfitKind,i)?.costumeParameter==null)continue;
            if(chosenOutfits.TryGetValue(outfitKind,out int selected)?i==selected:key==current)outfitPage=outfitIndices.Count/Slots;
            outfitIndices.Add(i);
        }
    }
    private static bool Over(RectTransform r,Vector2 point)=>r.rect.Contains(point-r.anchoredPosition);
    private void GoToOutfitPage(int page){
        if(page==outfitPage)return;
        ClearOutfitImages();outfitPage=page;
    }
    private void DrawPagePicker(int pages,Vector2 point,bool over,bool pressed){
        bool Hit(RectTransform r)=>over && Over(r,point);
        int first=pageGroup*PagesPerGroup;
        int selected=-1;
        for(int i=0;i<PagesPerGroup;i++){
            var button=pageButtons[i];
            int page=first+i;
            Visible(button.rectTransform,page<pages);
            if(page>=pages)continue;
            bool aimed=Hit(button.rectTransform);
            button.color=aimed?new Color(.13f,.38f,.39f):page==outfitPage?new Color(.14f,.36f,.25f):new Color(.10f,.13f,.17f);
            Line(pageNumbers[i],(page+1).ToString(),aimed);
            if(aimed)selected=page;
        }
        Line(cancelPage,"‹ 返回",Hit(cancelPage.rectTransform));
        Line(previousGroup,first>0?"‹ 上一组页码":"",Hit(previousGroup.rectTransform));
        Line(nextGroup,first+PagesPerGroup<pages?"下一组页码 ›":"",Hit(nextGroup.rectTransform));
        if(!pressed || !over || Time.unscaledTime<acceptAfter)return;
        acceptAfter=Time.unscaledTime+.20f;
        if(selected>=0){GoToOutfitPage(selected);Visible(pagePicker,false);}
        else if(Hit(cancelPage.rectTransform))Visible(pagePicker,false);
        else if(first>0 && Hit(previousGroup.rectTransform))pageGroup--;
        else if(first+PagesPerGroup<pages && Hit(nextGroup.rectTransform))pageGroup++;
    }
    private void DrawOutfits(P head,ControlFrame f,GalleryModeController gallery){
        Visible(browser,false);Visible(settings,false);Visible(wrist,false);Visible(choices,false);
        Visible(caption,false);Visible(actions,false);Visible(wardrobe,false);
        var pose=InFront(head,1.55f,3,f.RigScale);
        var size=new N.Vector2(1.22f,1.22f*580/820)*f.RigScale;
        Place(outfitPanel,pose,size);Visible(outfitPanel,true);
        bool over=rays.Pick(f,pose,size,out var uv,out bool press);
        var point=new Vector2((uv.X-.5f)*820,(.5f-uv.Y)*580);
        bool Hit(RectTransform r)=>over && Over(r,point);
        var app=APP.App.instance;var save=app.commonCostumeSaveFile;
        string current=app.commonSaveFile.GetSceneModeCostumeSlotName(outfitKind);
        int pages=Math.Max(1,(outfitIndices.Count+Slots-1)/Slots);
        if(pagePicker.gameObject.activeSelf){DrawPagePicker(pages,point,over,press);return;}
        string status=failedOutfits.Contains(outfitKind)?"服装加载失败，请重选":outfitIndices.Count==0?"暂无已保存服装":$"{KindLabel(outfitKind)}服装　{outfitPage+1}/{pages}";
        Line(outfitTitle,status+(pages>1?"　跳页 ▾":""),pages>1 && Hit(outfitTitle.rectTransform));
        Line(outfitBack,"‹ 返回",Hit(outfitBack.rectTransform));
        Line(outfitCharacter,outfitKinds.Count>1?"切换角色 ›":"",Hit(outfitCharacter.rectTransform));
        Line(outfitBackFive,outfitPage>=5?"‹‹ 前五页":"",Hit(outfitBackFive.rectTransform));
        Line(outfitForwardFive,outfitPage+5<pages?"后五页 ››":"",Hit(outfitForwardFive.rectTransform));
        Line(outfitPrev,outfitPage>0?"‹ 上一页":"",Hit(outfitPrev.rectTransform));
        Line(outfitNext,outfitPage+1<pages?"下一页 ›":"",Hit(outfitNext.rectTransform));
        int hit=-1;
        for(int i=0;i<Slots;i++){
            int n=outfitPage*Slots+i;
            var card=outfitCards[i];Visible(card.rectTransform,n<outfitIndices.Count);
            if(n>=outfitIndices.Count)continue;
            int index=outfitIndices[n];
            if(!outfitPictures.TryGetValue(index,out var image)){
                var slot=save.GetCostumeSlot(outfitKind,index);
                image=string.IsNullOrEmpty(slot?.base64ThumbnailImage)?null:APP.CustomCostumeSlotController.CreateThumbnailTexture(slot);
                outfitPictures[index]=image;
            }
            var view=outfitImages[i];view.enabled=image;
            if(view.texture!=image){
                view.texture=image;
                if(image){float scale=Math.Min(183f/image.width,310f/image.height);view.rectTransform.sizeDelta=new Vector2(image.width*scale,image.height*scale);}
            }
            bool chosen=chosenOutfits.TryGetValue(outfitKind,out int selected)?index==selected:current==Save.GetDictionaryKey(outfitKind,index);
            bool aim=Hit(card.rectTransform);
            if(aim)hit=index;
            card.color=aim?new Color(.13f,.38f,.39f):chosen?new Color(.11f,.28f,.24f):new Color(.10f,.13f,.17f);
            Line(outfitLabels[i],$"服装 {index+1:00}"+(chosen?"　已选":"")+(image?"":"　无存档预览"),aim);
        }
        if(!press || !over || Time.unscaledTime<acceptAfter)return;
        acceptAfter=Time.unscaledTime+.20f;
        if(pages>1 && Hit(outfitTitle.rectTransform)){
            pageGroup=outfitPage/PagesPerGroup;
            Visible(pagePicker,true);
            DrawPagePicker(pages,point,over,false);
            return;
        }
        if(Hit(outfitBack.rectTransform)){CloseOutfits();return;}
        if(Hit(outfitCharacter.rectTransform) && outfitKinds.Count>1){
            outfitKind=outfitKinds[(outfitKinds.IndexOf(outfitKind)+1)%outfitKinds.Count];LoadOutfitList();return;
        }
        int change=Hit(outfitPrev.rectTransform)?-1:Hit(outfitNext.rectTransform)?1:
            Hit(outfitBackFive.rectTransform) && outfitPage>=5?-5:Hit(outfitForwardFive.rectTransform) && outfitPage+5<pages?5:0;
        if(change!=0){GoToOutfitPage(Math.Clamp(outfitPage+change,0,pages-1));return;}
        if(hit<0)return;
        if(gallery){
            gallery._InitializeGallery_b__40_0(outfitKind,hit);
        }
        chosenOutfits[outfitKind]=hit;
        outfitProfiles.Remove(outfitKind);failedOutfits.Remove(outfitKind);
        nextOutfitScan=0;
        if(!gallery)TickOutfits();
    }

    private void TickOutfits(){
        if(chosenOutfits.Count==0 || Time.unscaledTime<nextOutfitScan)return;
        nextOutfitScan=Time.unscaledTime+.35f;
        if(novel && novel.novelActorController && novel.novelActorController.IsInitialized){
            foreach(var actor in novel.novelActorController.CharacterActorList)ApplyOutfit(actor);
        }else if(nativeActions && nativeActions.actorController && nativeActions.actorController.deffenceActorList!=null){
            foreach(var data in nativeActions.actorController.deffenceActorList)ApplyOutfit(data?.characterActor);
        }
        else foreach(var actor in O.FindObjectsOfType<CharacterActor>())ApplyOutfit(actor);
    }
    private void ApplyOutfit(CharacterActor actor){
        if(!actor || !actor.gameObject.activeInHierarchy || !actor.costumeChanger)return;
        var changer=actor.costumeChanger;var k=actor.LoadCharacterKind;
        if(!chosenOutfits.TryGetValue(k,out int index) || !changer.IsFirstCostumeChangeCompleted || failedOutfits.Contains(k))return;
        try{
            if(!outfitProfiles.TryGetValue(k,out var profile)){
                var slot=APP.App.instance.commonCostumeSaveFile.GetCostumeSlot(k,index);
                if(slot?.costumeParameter==null)return;
                profile=new ACT.PlayerCustomizeParameter(slot.costumeParameter);
                outfitProfiles[k]=profile;loadingSince[k]=Time.unscaledTime;
                actor.StartCoroutine(profile.LoadFromSaveSlotEnumerator());
            }
            if(!profile.IsLoaded || !profile.CostumeProfile){
                if(Time.unscaledTime-loadingSince[k]>25)throw new InvalidOperationException("Costume load timed out");
                return;
            }
            if(changer.CurrentCharacterCostumeProfile==profile.CostumeProfile)return;
            if(novelWearer==changer){novelGarments.Clear();novelWearer=null;}
            changer.ApplyCharacterCostumeProfile(profile.CostumeProfile,-1,changer.CurrentChangeData);
            if(nativeActions && nativeActions.isSetupped)nativeActions.UpdateEquipmentButtons();
            RefreshNovelArt();

        }catch(Exception ex){
            failedOutfits.Add(k);Plugin.L.LogWarning($"Costume {k} {index+1}: {ex}");
        }
    }
}
