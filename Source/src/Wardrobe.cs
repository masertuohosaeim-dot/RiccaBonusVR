using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using CosplayVR.Controls;
using Slot=ACT.CostumeUtil.EquipmentSlot;
using Mask=ACT.ActorDataBase.CostumeEquipmentBitMaskKind;
using P=CosplayVR.Controls.Pose;
using N=System.Numerics;

namespace CosplayVR;

internal sealed partial class HeadsUp
{
    private RectTransform wardrobe;
    private Text wardrobeHeading;
    private readonly Text[] wardrobeRows=new Text[7];
    private bool wardrobeOpen;
    private int wardrobePage;
    private int novelAppearanceRedrawFrame;
    private bool novelOffenceOpen;
    private ACT.CharacterCostumeChanger novelWearer;
    private readonly HashSet<Slot> novelGarments=new();
    private readonly List<(Slot slot,string name)> availableParts=new();
    private static readonly (Slot slot,string name)[] garments={
        (Slot.Clothes,"衣服"),(Slot.Clothes_Skirt,"裙装"),(Slot.Foot,"鞋／足部"),
        (Slot.Leg,"袜子／腿部"),(Slot.Arm,"手套／臂部"),(Slot.Manto,"披风"),
        (Slot.HeadDress,"头饰"),(Slot.Glasses,"眼镜"),(Slot.NeckAccessory,"颈饰"),
        (Slot.FingerRing_R,"戒指"),(Slot.Bra,"内衣"),(Slot.Panties,"内裤"),(Slot.Tail,"尾部配饰")
    };

    private void InitWardrobe()
    {
        wardrobe=Surface("Wardrobe",730,610,.93f);
        wardrobeHeading=Label(wardrobe,37,265,700,78);
        MakeRows(wardrobe,wardrobeRows,75,80,32);
    }

    private void ShowWardrobe(P head,ControlFrame f)
    {
        Visible(settings,false);Visible(wrist,false);Visible(actions,false);
        Visible(caption,false);Visible(choices,false);
        var pose=InFront(head,1.47f,1,f.RigScale);
        var size=new N.Vector2(.94f,.94f*610/730)*f.RigScale;
        Place(wardrobe,pose,size);Visible(wardrobe,true);
        int row=-1;
        if(rays.Pick(f,pose,size,out var uv,out bool pressed)){
            float fromTop=uv.Y*610-80;
            if(fromTop>=0 && fromTop<525)row=(int)(fromTop/75);
        }
        if(row==6 && pressed){wardrobeOpen=false;Visible(wardrobe,false);return;}
        if(novel && novelOffenceOpen){ShowNovelOffence(row,uv.X,pressed);return;}
        var ui=nativeActions;
        var actor=ui && ui.isSetupped && ui.actorController ? ui.actorController.CurrentDeffenceActorData : null;
        var changer=actor!=null && actor.characterActor ? actor.characterActor.costumeChanger : null;
        var components=changer?actor.GetCostureEquipmentBitMask(Mask.Component):Slot.None;
        var visible=changer?actor.GetCostureEquipmentBitMask(Mask.IsVisible):Slot.None;
        if(novel && novel.novelActorController && novel.novelActorController.IsInitialized){
            if(!novelWearer || !novelWearer.gameObject.activeInHierarchy){
                novelGarments.Clear();novelWearer=null;
                foreach(var character in novel.novelActorController.CharacterActorList){
                    if(!character || !character.gameObject.activeInHierarchy || !character.costumeChanger)continue;
                    var candidate=character.costumeChanger;
                    foreach(var garment in garments){
                        if(!EquippedPart(candidate,garment.slot))continue;
                        novelWearer=candidate;break;
                    }
                    if(novelWearer)break;
                }
            }
            changer=novelWearer;components=visible=Slot.None;
            if(changer)foreach(var garment in garments){
                var part=EquippedPart(changer,garment.slot);
                if(part || novelGarments.Contains(garment.slot))components|=garment.slot;
                // The arm and leg renderers also draw bare skin after a garment
                // is removed. Only the native slot mask distinguishes that state.
                if((changer.CurrentEquipmentVisibleFlag&garment.slot)!=0 && part &&
                    part.TargetRenderer.enabled && !part.TargetRenderer.forceRenderingOff)visible|=garment.slot;
            }
        }
        availableParts.Clear();
        foreach(var garment in garments)if((components&garment.slot)!=0)availableParts.Add(garment);
        int perPage=novel?4:5;
        int pages=Math.Max(1,(availableParts.Count+perPage-1)/perPage);
        wardrobePage=Math.Clamp(wardrobePage,0,pages-1);
        Line(wardrobeHeading,availableParts.Count==0?"当前场景没有可单独切换的衣着":$"分部位穿脱　{wardrobePage+1}/{pages}");
        for(int i=0;i<perPage;i++){
            int index=wardrobePage*perPage+i;
            string label="";
            if(index<availableParts.Count){
                var part=availableParts[index];
                label=part.name+((visible&part.slot)!=0?"　已穿戴":"　已脱下");
            }
            Line(wardrobeRows[i],label,row==i);
        }
        if(novel)Line(wardrobeRows[4],"穿回本次脱下的衣物",row==4);
        Line(wardrobeRows[5],pages>1?"‹ 上一页　　 下一页 ›":"",row==5);
        Line(wardrobeRows[6],"返回设置",row==6);
        if(!pressed || row<0)return;
        if(novel && row==4){
            if(changer && novelGarments.Count>0){
                foreach(var garment in garments)if(novelGarments.Contains(garment.slot))SetNovelPart(changer,garment.slot,true);
                RefreshNovelArt();
            }
            return;
        }
        if(row==5){wardrobePage=(wardrobePage+(uv.X>=.5f?1:pages-1))%pages;return;}
        int selected=wardrobePage*perPage+row;
        if(selected>=availableParts.Count || !changer)return;
        var slot=availableParts[selected].slot;
        if(novel){
            SetNovelPart(changer,slot,(visible&slot)==0);
            RefreshNovelArt();
            return;
        }
        var buttons=ui.mainGroup?.clothGroup?.buttonDataList;
        if(buttons!=null)foreach(var item in buttons){
            if(item.equipmentKind!=slot || !item.button)continue;
            if(item.button.interactable)item.button.onClick.Invoke();
            return;
        }
        changer.ToggleEquipmentVisible(slot,Mogura.ToggleMode.Toggle);
        ui.UpdateEquipmentButtons();
    }
    private static ACT.CostumeEquipment EquippedPart(ACT.CharacterCostumeChanger wearer,Slot slot){
        var part=wearer.GetCostumeEquipment(slot);
        return part && part.IsActiveGOAndEnabledComponent && part.TargetRenderer && part.TargetRenderer.gameObject.activeInHierarchy?part:null;
    }
    private void SetNovelPart(ACT.CharacterCostumeChanger wearer,Slot slot,bool show){
        wearer.ToggleEquipmentVisible(slot,show?Mogura.ToggleMode.True:Mogura.ToggleMode.False);
        if((wearer.CurrentEquipmentVisibleFlag&slot)==0)novelGarments.Add(slot);
        else novelGarments.Remove(slot);
    }
    private void RefreshNovelArt(){
        var image=novel?novel.imageController:null;
        if(image && image.IsInitialized){
            image.SetDirty();image.FullStepRender();
            // Skinned meshes can finish uploading after the first panel capture.
            novelAppearanceRedrawFrame=Time.frameCount+2;
        }
    }
}
