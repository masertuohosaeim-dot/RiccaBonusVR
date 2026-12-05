using System;
using CosplayVR.Controls;
using UnityEngine;
using N=System.Numerics;
using P=CosplayVR.Controls.Pose;

namespace CosplayVR;

internal sealed class HandRays
{
    readonly LineRenderer[] lines=new LineRenderer[2];
    readonly P[] samples=new P[2];
    readonly float[] movedAt={float.NegativeInfinity,float.NegativeInfinity};
    readonly float[] length=new float[2];
    readonly Material ink;

    internal HandRays(Transform parent)
    {
        ink=new Material(Shader.Find("Sprites/Default"));
        for(int i=0;i<2;i++){
            var go=new GameObject(i==0?"Left aim ray":"Right aim ray");
            go.layer=HeadsUp.Layer;go.transform.SetParent(parent,false);
            var line=lines[i]=go.AddComponent<LineRenderer>();
            line.enabled=false;line.useWorldSpace=true;line.positionCount=2;
            line.sharedMaterial=ink;
            var color=i==0?new Color(.35f,.83f,1):new Color(1,.78f,.39f);
            line.startColor=line.endColor=color;
            line.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows=false;
            line.sortingOrder=110;
        }
    }
    internal void Dispose(){if(ink)UnityEngine.Object.Destroy(ink);}

    internal void Begin(ControlFrame frame,HandInput left,HandInput right,float now)
    {
        for(int i=0;i<2;i++){
            var hand=i==0?left:right;
            length[i]=3.8f*frame.RigScale;
            bool tracked=i==0?frame.LeftTracked:frame.RightTracked;
            if(!tracked){samples[i]=default;movedAt[i]=float.NegativeInfinity;continue;}
            var old=samples[i];var current=hand.Pose;
            if(old.Valid && (N.Vector3.DistanceSquared(old.Position,current.Position)>.0035f*.0035f ||
                Math.Abs(N.Quaternion.Dot(old.Rotation,current.Rotation))<.999984f)){
                movedAt[i]=now;samples[i]=current;
            }else if(!old.Valid)samples[i]=current;
        }
    }
    internal bool Pick(ControlFrame frame,P surface,N.Vector2 size,out N.Vector2 uv,out bool pressed)
    {
        uv=default;pressed=false;int selected=-1;
        for(int i=0;i<2;i++){
            if(!(i==0?frame.LeftTracked:frame.RightTracked))continue;
            var ray=i==0?frame.LeftAim:frame.RightAim;
            if(!ControllerState.Hit(ray,surface,size,out var hit,5*frame.RigScale))continue;
            var point=surface.Compose(new P(new N.Vector3((hit.X-.5f)*size.X,(.5f-hit.Y)*size.Y,0),N.Quaternion.Identity));
            length[i]=Math.Min(length[i],N.Vector3.Distance(ray.Position,point.Position));
            bool click=i==0?frame.LeftTriggerDown:frame.RightTriggerDown;
            if(selected>=0 && (pressed || (!click && movedAt[i]<movedAt[selected])))continue;
            selected=i;pressed=click;uv=hit;
        }
        return selected>=0;
    }
    internal void Draw(ControlFrame f,float now)
    {
        for(int i=0;i<2;i++){
            var line=lines[i];
            line.enabled=(i==0?f.LeftTracked:f.RightTracked) && now-movedAt[i]<.20f;
            if(!line.enabled)continue;
            var pose=i==0?f.LeftAim:f.RightAim;
            var end=pose.Position+pose.Forward*length[i];
            line.startWidth=.0018f*f.RigScale;line.endWidth=.0026f*f.RigScale;
            line.SetPosition(0,HeadsUp.Offset+new Vector3(pose.Position.X,pose.Position.Y,pose.Position.Z));
            line.SetPosition(1,HeadsUp.Offset+new Vector3(end.X,end.Y,end.Z));
        }
    }
}
