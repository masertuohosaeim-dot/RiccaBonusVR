using System.Collections.Generic;
using ACT;
using Group=ACT.MaterialSwapper.RendererType;

namespace CosplayVR;

internal sealed partial class HeadsUp
{
    private MaterialSwapper offenceSwapper;
    private static HeadsUp activeOffence;
    private bool offenceRebind;
    private readonly Dictionary<Group,MaterialType> offenceChoices=new();
    private readonly Dictionary<Group,MaterialType> offenceDefaults=new();
    private readonly List<Group> offenceGroups=new();
    private static readonly (Group group,string label)[] targets={
        (Group.Body,"身体"),(Group.Genital,"局部"),(Group.Baby,"小型角色身体"),(Group.BabyGenital,"小型角色局部")
    };
    private static readonly (MaterialType mode,string label)[] appearances={
        (MaterialType.Normal,"原色"),(MaterialType.HighShadow,"深阴影"),(MaterialType.LowShadow,"浅阴影"),
        (MaterialType.Ghost,"半透明"),(MaterialType.CenterBlend,"中心淡化"),(MaterialType.Clear,"透明")
    };

    private static MaterialType ReadAppearance(MaterialSwapper swap,Group group)=>group switch{
        Group.Body=>swap.BodyMaterialType,Group.Genital=>swap.GenitalMaterialType,
        Group.Baby=>swap.BabyMaterialType,_=>swap.BabyGenitalMaterialType
    };

    // Native timeline events also call these paths while the VR menu is closed.
    internal static void KeepOffenceChoice(MaterialSwapper __instance,Group __0,ref MaterialType __1){
        var hud=activeOffence;
        if(hud!=null && hud.offenceSwapper==__instance && hud.offenceChoices.TryGetValue(__0,out var choice))__1=choice;
    }
    internal static void KeepActorChoice(MaterialSwapper __instance,Group __1,ref MaterialType __2){
        KeepOffenceChoice(__instance,__1,ref __2);
    }
    internal static void OffenceActorAdded(MaterialSwapper __instance){
        if(activeOffence!=null && activeOffence.offenceSwapper==__instance)activeOffence.offenceRebind=true;
    }
    internal static void OffenceCutChanged(ADVActorControllerBase __instance){
        var hud=activeOffence;
        if(hud!=null && hud.novel && hud.novel.novelActorController==__instance)hud.offenceRebind=true;
    }
    internal static void NovelPanelChanged(ANV.NovelImageController __instance){
        var hud=activeOffence;
        if(hud!=null && hud.novel && hud.novel.imageController==__instance)hud.offenceRebind=true;
    }
    internal static void BeforeNovelPanel(ANV.NovelImageController __instance){
        var hud=activeOffence;
        if(hud!=null && hud.novel && hud.novel.imageController==__instance && hud.SyncOffenceChoices())
            hud.novelAppearanceRedrawFrame=UnityEngine.Time.frameCount+2;
    }
    internal void ClearOffenceChoices(){
        if(offenceChoices.Count==0 && offenceDefaults.Count==0 && !offenceSwapper)return;
        if(activeOffence==this)activeOffence=null;
        offenceChoices.Clear();offenceDefaults.Clear();offenceSwapper=null;offenceRebind=false;
    }
    private bool SyncOffenceChoices(){
        if(offenceChoices.Count==0 || !novel)return false;
        var actors=novel.novelActorController;
        var swap=actors && actors.IsInitialized?actors.TargetMaterialSwapper:null;
        if(!swap)return false;
        if(swap!=offenceSwapper){offenceSwapper=swap;offenceRebind=true;}
        bool changed=false, force=offenceRebind;
        offenceRebind=false;
        foreach(var choice in offenceChoices){
            var current=ReadAppearance(swap,choice.Key);
            if(!offenceDefaults.ContainsKey(choice.Key))offenceDefaults.Add(choice.Key,current);
            if(!force && current==choice.Value)continue;
            swap.Apply(choice.Key,choice.Value,true);changed=true;
        }
        return changed;
    }
    private void ShowNovelOffence(int row,float x,bool pressed){
        var actors=novel.novelActorController;
        var swap=actors && actors.IsInitialized?actors.TargetMaterialSwapper:null;
        if(swap && offenceChoices.Count==0)offenceSwapper=swap;
        offenceGroups.Clear();
        if(swap && swap.materialAnimatorListData!=null){
            foreach(var target in targets){
                foreach(var actor in swap.materialAnimatorListData){
                    var list=actor?.GetDataList(target.group);
                    if(list==null || list.Count==0)continue;
                    offenceGroups.Add(target.group);break;
                }
            }
        }
        bool changed=false;
        for(int i=0;i<4;i++){
            if(i>=offenceGroups.Count){Line(wardrobeRows[i],"",false);continue;}
            var group=offenceGroups[i];
            var current=ReadAppearance(swap,group);
            int index=System.Array.FindIndex(appearances,a=>a.mode==current);
            if(index<0)index=0;
            if(row==i && pressed){
                if(!offenceDefaults.ContainsKey(group))offenceDefaults.Add(group,current);
                index=(index+(x<.5f?appearances.Length-1:1))%appearances.Length;
                offenceChoices[group]=appearances[index].mode;
                activeOffence=this;
                actors.ApplyMaterialSwapper(group,appearances[index].mode);
                changed=true;
            }
            Line(wardrobeRows[i],$"‹　{targets[(int)group].label}：{appearances[index].label}　›",row==i);
        }
        if(row==4 && pressed && swap && offenceDefaults.Count>0){
            activeOffence=null;offenceChoices.Clear();offenceRebind=false;
            foreach(var entry in offenceDefaults)actors.ApplyMaterialSwapper(entry.Key,entry.Value);
            offenceDefaults.Clear();changed=true;
        }
        if(changed)RefreshNovelArt();
        Line(wardrobeHeading,offenceGroups.Count>0?"攻方自定义　·　点左／右切换":"当前分镜没有可自定义的攻方",false);
        Line(wardrobeRows[4],offenceGroups.Count>0?"恢复本次更改前的外观":"",row==4);
        Line(wardrobeRows[5],"",false);
        Line(wardrobeRows[6],"返回设置",row==6);
    }
}
