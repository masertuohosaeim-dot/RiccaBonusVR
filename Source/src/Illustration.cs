using System.Collections.Generic;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.UI;
using N=System.Numerics;
using P=CosplayVR.Controls.Pose;

namespace CosplayVR;

// Novel renders its camera cuts into RawImages on its own canvas. The ADV
// canvas is a separate layer above it for sprites, transitions and dialogue.
internal sealed class Illustration
{
    private readonly RectTransform frame;
    private readonly ArtGroup novelArt,advArt;
    private ADVController owner;

    internal Illustration(Transform rig)
    {
        frame=Node("ADV illustration",rig);
        frame.sizeDelta=new Vector2(1600,900);
        var canvas=frame.gameObject.AddComponent<Canvas>();
        canvas.renderMode=RenderMode.WorldSpace;
        canvas.sortingOrder=0;
        novelArt=new ArtGroup(Node("Novel camera cuts",frame));
        advArt=new ArtGroup(Node("ADV illustrations",frame));
        frame.gameObject.SetActive(false);
    }

    private static RectTransform Node(string name,Transform parent)
    {
        var go=new GameObject(name,Il2CppType.Of<RectTransform>());
        go.layer=HeadsUp.Layer;
        var r=go.GetComponent<RectTransform>();
        r.SetParent(parent,false);
        return r;
    }

    private sealed class ArtGroup
    {
        private readonly RectTransform group;
        private Transform root;
        private float nextScan;
        private readonly List<(Graphic source,Graphic copy)> layers=new();
        internal ArtGroup(RectTransform group){this.group=group;}

        internal bool Sync(Transform source,Canvas canvas)
        {
            if(root!=source || (source && Time.unscaledTime>=nextScan)){
                nextScan=Time.unscaledTime+.12f;
                // A cut can enable the other half of a render-texture pair or
                // reorder siblings. Follow the hierarchy's current draw order.
                var graphics=source?source.GetComponentsInChildren<Graphic>(true):null;
                int count=0;
                if(graphics!=null)foreach(var graphic in graphics){
                    var raw=graphic.TryCast<RawImage>();var sprite=graphic.TryCast<Image>();
                    if(!raw && !sprite)continue;
                    if(count>=layers.Count || layers[count].source!=graphic){
                        if(count<layers.Count){layers[count].copy.gameObject.SetActive(false);Object.Destroy(layers[count].copy.gameObject);}
                        var r=Node("Art layer",group);
                        Graphic copy=raw?(Graphic)r.gameObject.AddComponent<RawImage>():r.gameObject.AddComponent<Image>();
                        copy.raycastTarget=false;
                        if(count<layers.Count)layers[count]=(graphic,copy);else layers.Add((graphic,copy));
                    }
                    layers[count].copy.transform.SetSiblingIndex(count++);
                }
                for(int i=layers.Count-1;i>=count;i--){
                    layers[i].copy.gameObject.SetActive(false);Object.Destroy(layers[i].copy.gameObject);layers.RemoveAt(i);
                }
                root=source;
            }
            bool active=source && source.gameObject.activeInHierarchy && canvas && canvas.isActiveAndEnabled;
            if(group.gameObject.activeSelf!=active)group.gameObject.SetActive(active);
            if(!active)return false;
            var reference=canvas.rootCanvas.GetComponent<RectTransform>();
            var native=reference.rect;
            if(native.width<=0 || native.height<=0)return false;
            bool shown=false;
            foreach(var layer in layers){
                var src=layer.source;var dst=layer.copy;
                bool visible=src && src.isActiveAndEnabled;
                var sprite=visible?src.TryCast<Image>():null;
                var raw=visible?src.TryCast<RawImage>():null;
                visible=visible && (raw ? (bool)raw.texture : sprite && (sprite.overrideSprite || sprite.sprite));
                if(dst.gameObject.activeSelf!=visible)dst.gameObject.SetActive(visible);
                if(!visible)continue;
                var tint=src.color*src.canvasRenderer.GetColor();tint.a*=src.canvasRenderer.GetInheritedAlpha();
                if(sprite){
                    var image=dst.Cast<Image>();
                    image.sprite=sprite.overrideSprite?sprite.overrideSprite:sprite.sprite;
                    image.type=sprite.type;image.preserveAspect=sprite.preserveAspect;image.fillAmount=sprite.fillAmount;
                }else{
                    var image=dst.Cast<RawImage>();image.texture=raw.texture;image.uvRect=raw.uvRect;
                }
                dst.color=tint;dst.material=src.material;
                var s=src.rectTransform;var d=dst.rectTransform;
                var center=reference.InverseTransformPoint(s.TransformPoint(s.rect.center));
                var dx=reference.InverseTransformVector(s.TransformVector(Vector3.right*s.rect.width));
                var dy=reference.InverseTransformVector(s.TransformVector(Vector3.up*s.rect.height));
                var kx=1600/native.width;var ky=900/native.height;
                var right=new Vector2(dx.x*kx,dx.y*ky);var up=new Vector2(dy.x*kx,dy.y*ky);
                d.sizeDelta=new Vector2(right.magnitude,up.magnitude);
                d.anchoredPosition=new Vector2((center.x-native.center.x)*kx,(center.y-native.center.y)*ky);
                d.localRotation=Quaternion.Euler(0,0,Mathf.Atan2(right.y,right.x)*Mathf.Rad2Deg);
                d.localScale=new Vector3(1,right.x*up.y-right.y*up.x<0?-1:1,1);
                shown|=tint.a>.001f;
            }
            return shown;
        }
    }

    internal void Update(ADVController adv,ANV.NovelImageController novel,P head,float scale)
    {
        if(owner!=adv){owner=adv;Recenter();}
        bool flat=adv && adv.gameObject.activeInHierarchy && adv.advSceneType==ADVController.ADVSceneType.Other;
        var art=flat && novel && novel.isActiveAndEnabled?novel:null;
        bool shown=novelArt.Sync(art?art.imageParent:null,art?art.canvas:null);
        var canvas=flat?adv.canvas:null;
        var root=canvas && canvas.renderMode!=RenderMode.WorldSpace && adv.imageLayerParent?adv.imageLayerParent.transform:null;
        shown|=advArt.Sync(root,canvas);
        if(!shown){Recenter();return;}
        if(!frame.gameObject.activeSelf){
            var pose=head.Compose(new P(new N.Vector3(0,0,2.8f*scale),N.Quaternion.Identity));
            frame.SetPositionAndRotation(HeadsUp.Offset+new Vector3(pose.Position.X,pose.Position.Y,pose.Position.Z),
                new Quaternion(pose.Rotation.X,pose.Rotation.Y,pose.Rotation.Z,pose.Rotation.W));
            frame.gameObject.SetActive(true);
        }
        var reference=(art?art.canvas:canvas).rootCanvas.GetComponent<RectTransform>().rect;
        float width=2.65f*scale;
        frame.localScale=new Vector3(width/1600,width*reference.height/reference.width/900,width/1600);
    }

    internal void Recenter(){if(frame.gameObject.activeSelf)frame.gameObject.SetActive(false);}
}
