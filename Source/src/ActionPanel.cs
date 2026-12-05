using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using CosplayVR.Controls;
using P=CosplayVR.Controls.Pose;
using N=System.Numerics;

namespace CosplayVR;

internal sealed partial class HeadsUp
{
    private RectTransform actions;
    private Text actionHeading;
    private readonly Text[] actionRows=new Text[6];
    private readonly List<(Selectable control,string label)> activeControls=new();
    private ATD.UIController nativeActions;
    private float findActionsAfter,readActionsAfter;
    private int actionPage;
    private bool offencePage;

    private void InitActions()
    {
        actions=Surface("Free controls",520,480,.82f);
        actionHeading=Label(actions,33,206,490,58);
        MakeRows(actions,actionRows,68,68,29);
    }

    private static string ActionName(Selectable item,ATD.UIController ui)
    {
        var tmp=item.GetComponentInChildren<TextMeshProUGUI>();
        if(tmp && !string.IsNullOrWhiteSpace(tmp.text))return CaptionPages.Plain(tmp.text);
        var text=item.GetComponentInChildren<Text>();
        if(text && !string.IsNullOrWhiteSpace(text.text))return text.text;
        if(item==ui.animationSpeedSlider)return "动画速度";
        if(item==ui.transparencySlider)return "透明度";
        var main=ui.mainGroup?.buttonArray;
        if(main!=null)for(int i=0;i<main.Length;i++)if(item==main[i])
            return i switch{0=>"切换对白",1=>"菜单",2=>"下一动作",3=>"上一动作",4=>"自动动作",5=>"自动切换",6=>"切换角色",7=>"服装",8=>"装备",9=>"角色设置",_=>item.name};
        return item.name.Replace("_button","").Replace("(Clone)","");
    }

    private void ScanActions(ATD.UIController ui)
    {
        activeControls.Clear();
        var group=ui.mainGroup?.offenceCustomGroup;
        bool open=group!=null && group.parentTransform && group.parentTransform.gameObject.activeInHierarchy;
        if(open!=offencePage){actionPage=0;offencePage=open;}
        if(open)
        {
            foreach(var button in group.GetButtonArray())
                if(button && button.isActiveAndEnabled)activeControls.Add((button,ActionName(button,ui)));
            return;
        }
        var root=ui.mainUIParentRectTransform;
        if(!root)return;
        foreach(var item in root.GetComponentsInChildren<Selectable>(false))
        {
            if(!item || !item.isActiveAndEnabled || !item.IsInteractable())continue;
            if(!item.TryCast<Button>() && !item.TryCast<Toggle>() && !item.TryCast<Slider>())continue;
            activeControls.Add((item,ActionName(item,ui)));
        }
    }

    private void UpdateActions(P head,ControlFrame f,bool allowed,ADVController adv)
    {
        if(!nativeActions && Time.unscaledTime>=findActionsAfter)
        {
            findActionsAfter=Time.unscaledTime+.5f;
            nativeActions=UnityEngine.Object.FindObjectOfType<ATD.UIController>();
            actionPage=0;readActionsAfter=0;
        }
        var ui=nativeActions;
        if(!allowed || !ui || !ui.isActiveAndEnabled || !ui.isSetupped ||
           (!ui.IsVisible && (!ui.isStartATD || (adv && adv.IsPlaying))))
        {
            Visible(actions,false);return;
        }
        if(f.ToggleActionsRequested)Plugin.ShowActions.Value=!Plugin.ShowActions.Value;
        if(!Plugin.ShowActions.Value){Visible(actions,false);return;}
        if(Time.unscaledTime>=readActionsAfter)
        {
            readActionsAfter=Time.unscaledTime+.3f;
            if(ui.isStartATD && (!adv || !adv.IsPlaying)){
                if(!ui.IsVisible)ui.SetVisible(true,true);
                ui.ResetAutoInvisibleTime();
            }
            ScanActions(ui);
        }
        if(activeControls.Count==0 && !offencePage){Visible(actions,false);return;}
        var pose=head.Compose(new P(new N.Vector3(-.68f,.13f,1.55f)*f.RigScale,
            N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY,-.38f)));
        var size=new N.Vector2(.60f,.554f)*f.RigScale;
        Place(actions,pose,size);Visible(actions,true);
        int pages=Math.Max(1,(activeControls.Count+4)/5);
        actionPage=Math.Clamp(actionPage,0,pages-1);
        string heading=offencePage?"‹ 返回　攻方自定义":"操作";
        Line(actionHeading,pages==1?heading:$"{heading}　{actionPage+1}/{pages}");
        int row=-1;
        if(rays.Pick(f,pose,size,out var uv,out bool clicked))
        {
            float y=uv.Y*480-68;
            if(y<0 && clicked && offencePage)
            {
                var opener=ui.mainGroup.GetButton(ATD.UI.MainGroup.ButtonKind.OffenceCustom);
                if(opener)opener.onClick.Invoke();
                readActionsAfter=0;return;
            }
            if(y>=0 && y<408)row=(int)(y/68);
        }
        for(int i=0;i<5;i++)
        {
            int index=actionPage*5+i;
            string label="";
            if(index<activeControls.Count){
                var entry=activeControls[index];label=entry.label;
                if(entry.control){
                    var slider=entry.control.TryCast<Slider>();
                    var toggle=entry.control.TryCast<Toggle>();
                    if(slider)label=$"−　{label} {slider.value:0.##}　+";
                    if(toggle)label+=toggle.isOn?"　开":"　关";
                }
            }
            Line(actionRows[i],label,row==i);
        }
        Line(actionRows[5],pages>1?"‹ 上一页　　 下一页 ›":"",row==5);
        if(!clicked || row<0)return;
        if(row==5){actionPage=(actionPage+(uv.X>=.5f?1:pages-1))%pages;return;}
        int selected=actionPage*5+row;
        if(selected>=activeControls.Count)return;
        var target=activeControls[selected].control;
        if(!target || !target.isActiveAndEnabled || !target.IsInteractable())return;
        var b=target.TryCast<Button>();var t=target.TryCast<Toggle>();var s=target.TryCast<Slider>();
        if(b)b.onClick.Invoke();
        else if(t)t.isOn=!t.isOn;
        else if(s)s.value+= (uv.X>=.5f?1:-1)*(s.wholeNumbers?1:(s.maxValue-s.minValue)*.05f);
        readActionsAfter=0;
    }
}
