#nullable enable
using System;
using System.Numerics;

namespace CosplayVR.Controls;

public readonly struct Pose
{
    public readonly Vector3 Position;
    public readonly Quaternion Rotation;
    public Pose(Vector3 position, Quaternion rotation) { Position = position; Rotation = rotation; }
    public static Pose Identity => new Pose(Vector3.Zero, Quaternion.Identity);
    public Vector3 Forward => Vector3.Transform(Vector3.UnitZ, Rotation);
    public bool Valid => float.IsFinite(Position.LengthSquared()) && float.IsFinite(Rotation.LengthSquared()) && Rotation.LengthSquared() > .5f;
    public Pose Compose(Pose child) => new Pose(Position + Vector3.Transform(child.Position, Rotation), Quaternion.Normalize(Rotation * child.Rotation));
    public Pose Inverse()
    {
        var inverse = Quaternion.Inverse(Rotation);
        return new Pose(Vector3.Transform(-Position, inverse), inverse);
    }
}

/// <summary>One tracked eye and its asymmetric projection. Angles use OpenXR radians.</summary>
public readonly struct PanelEye
{
    readonly Pose view;
    readonly Vector4 safeTangents;
    public PanelEye(Pose eye,float left,float right,float down,float up)
    {
        view=eye;
        float l=MathF.Tan(left),r=MathF.Tan(right),b=MathF.Tan(down),t=MathF.Tan(up);
        // Reserve three percent of each eye's actual viewport at each edge.
        const float inset=.0301f;
        float x=(r-l)*inset,y=(t-b)*inset;
        safeTangents=new Vector4(l+x,r-x,b+y,t-y);
    }
    public bool Valid => view.Valid && safeTangents.X<safeTangents.Y && safeTangents.Z<safeTangents.W;
    public bool Contains(Pose surface,Vector2 halfSize)
    {
        Pose local=view.Inverse().Compose(surface);
        Vector3 x=Vector3.Transform(Vector3.UnitX*halfSize.X,local.Rotation);
        Vector3 y=Vector3.Transform(Vector3.UnitY*halfSize.Y,local.Rotation);
        for(int i=0;i<4;i++)
        {
            Vector3 p=local.Position+((i&1)==0?-x:x)+((i&2)==0?-y:y);
            if(p.Z<=0 || p.X<p.Z*safeTangents.X || p.X>p.Z*safeTangents.Y ||
                p.Y<p.Z*safeTangents.Z || p.Y>p.Z*safeTangents.W)return false;
        }
        return true;
    }
}

public readonly struct HandInput
{
    public readonly bool Tracked, Menu, Trigger, Grip, StickClick, Primary, Secondary;
    public readonly Pose Pose, GripPose;
    public readonly Vector2 Stick;
    public HandInput(bool tracked, Pose pose, bool menu, bool trigger, bool grip, bool stickClick,
                     Vector2 stick, bool primary = false, bool secondary = false, Pose gripPose = default)
    {
        Pose = pose;
        Tracked = tracked && pose.Valid;
        GripPose = gripPose.Valid ? gripPose : pose;
        Menu = menu; Trigger = trigger; Grip = grip; StickClick = stickClick;
        Primary = primary; Secondary = secondary;
        Stick = float.IsFinite(stick.LengthSquared()) ? Vector2.Clamp(stick, -Vector2.One, Vector2.One) : Vector2.Zero;
    }
    internal bool MenuKey => Menu || Secondary;
    internal bool Neutral => !(MenuKey || Trigger || Grip || StickClick || Primary) && Stick.LengthSquared() < .04f;
}

[Flags] public enum MouseBits { None = 0, Left = 1, Right = 2, Middle = 4 }

public struct ControlFrame
{
    public Vector3 OriginOffset;
    public Quaternion RigRotation;
    public float YawDegrees, RigScale;
    public bool LeftTracked, RightTracked, LeftSceneGrabbed, RightSceneGrabbed, Scaling, Moving;
    public Pose LeftPose, RightPose, LeftAim, RightAim;
    public bool PanelVisible, PointerValid, WristVisible, WristPointerValid, RightTriggerDown, LeftTriggerDown;
    public Pose PanelPose, PointerRay, WristPose, WristPointerRay;
    public Vector2 PanelSize, PointerUV, WristSize, WristPointerUV;
    public int PointerHand, Wheel, WristWheel;
    public MouseBits MouseDown, MouseUp, MouseHeld;
    public bool LeftWorldSelectDown, RightWorldSelectDown, WorldSelectPressed, PlaybackRequested, UndoRequested, Recentered;
    public bool NextLineRequested, FastDialogueHeld, ToggleActionsRequested, ToggleAutoReadRequested;
    public Pose WorldSelectRay;
    public int WorldSelectHand;
    public Pose TransformTrackingPose(Pose local) => new Pose(OriginOffset + Vector3.Transform(local.Position * RigScale, RigRotation),
        Quaternion.Normalize(RigRotation * local.Rotation));
}

/// <summary>Positions are in meters. Inputs are tracking-local, +Y up, +Z forward. All returned panels,
/// hands and rays are in the host room's local space. Compose them with the host room exactly once.</summary>
public sealed class ControllerState
{
    const float Rad = MathF.PI / 180;
    const float DeadZone = .1f;
    const float ShortPress = .45f;
    const float MaxGrabPitch = 90f;
    public float LocomotionSpeed { get; set; } = 2;
    public float SnapDegrees { get; set; } = 45;
    public float SnapCooldown { get; set; } = .3f;
    public bool SmoothTurn { get; set; }
    public float SmoothTurnSpeed { get; set; } = 90;
    public bool TwoHandScale { get; set; } = true;
    public Vector2 PanelSize { get; set; } = new Vector2(.8f * 16 / 9, .8f);
    public float PanelDistance { get; set; } = 2;
    public Vector2 PanelHalfFov { get; set; } = new Vector2(.70f,.70f);
    public PanelEye LeftPanelEye { private get; set; }
    public PanelEye RightPanelEye { private get; set; }
    public Vector2 WristSize { get; set; } = new Vector2(.252f, .225f);
    /// <summary>Optional host hit test, only for nearby objects. True reserves that hand until grip release or loss of tracking.</summary>
    public Func<int, Pose, bool>? TryBeginSceneGrab { get; set; }
    public Action<int,float,float>? HapticOutput { get; set; }
    readonly float[] nextHover = new float[2];

    readonly HandInput[] hands = new HandInput[2], previous = new HandInput[2];
    readonly bool[] armed = new bool[2], chorded = new bool[2], sceneGrab = new bool[2], optionConsumed = new bool[2];
    readonly float[] primaryTime = new float[2], optionTime = new float[2];
    readonly bool[] secondaryChord = new bool[2];
    public bool HoldBForDialogue { get; set; }
    Vector3 offset, gripAnchor;
    Quaternion rotation = Quaternion.Identity, previousGripRotation, previousHead;
    float navYaw, navPitch, headYaw, grabStartYaw, grabStartPitch, startHandYaw;
    float grabStartElevation, gripYaw, gripElevation, grabYawTravel;
    bool haveHeadHeading, headAtPole, headPastPole, recoveringHeadHeading;
    bool awaitingGripHeading, gripWasVertical;
    float scale = 1, startScale, startSpan, time, lastSnap = -10, nextScroll;
    int grabHand = -1, panelHand = -1, pointer = -1, scrollSign;
    bool mainOpen = true, wristOpen, placePanel = true, wristPlaced, mouseHeld, scaling;
    Pose panel = Pose.Identity, trackingPanel = Pose.Identity, panelRelative, wrist;
    Vector3 panelHeadOrigin;
    bool panelPlacedByHand, placeAtRightRay;
    MouseBits pendingUp;
    float panelFactor = 1, panelStartFactor, panelStartSpan;
    Vector3 panelStartMid, panelStartDirection;
    Pose panelStart;
    bool resizingPanel;

    public void ToggleMainPanel()
    {
        if (!mainOpen) { RecallMainPanel(); return; }
        mainOpen = false; ReleasePointer(); panelHand = -1; resizingPanel = false;
    }
    public void RecallMainPanel() => RequestPanel(false);
    void RequestPanel(bool useRightRay)
    {
        mainOpen = true; placePanel = true; panelHand = -1; resizingPanel = false;
        placeAtRightRay = useRightRay; panelFactor = 1; ReleasePointer();
    }
    public void CloseWrist()
    {
        if (wristOpen) Pulse(0,.34f,.035f);
        wristOpen = false; wristPlaced = false;
    }
    void Pulse(int i,float amount,float seconds)
    {
        if ((uint)i < 2 && armed[i]) HapticOutput?.Invoke(i,amount,seconds);
    }
    public void PulseHover(int i)
    {
        if ((uint)i >= 2 || !armed[i] || time < nextHover[i]) return;
        Pulse(i,.14f,.012f); nextHover[i] = time+.045f;
    }
    public void PulseClick(int i) => Pulse(i,.36f,.028f);
    Pose World(Pose local) => new Pose(offset + Vector3.Transform(local.Position * scale, rotation),
        Quaternion.Normalize(rotation * local.Rotation));
    static Quaternion Yaw(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle * Rad);
    static float Heading(Quaternion q)
    {
        var v = Vector3.Transform(Vector3.UnitZ, q);
        if (v.X * v.X + v.Z * v.Z > .0001f) return MathF.Atan2(v.X, v.Z) / Rad;
        v = Vector3.Transform(Vector3.UnitX, q);
        return MathF.Atan2(-v.Z, v.X) / Rad;
    }
    static float Elevation(Vector3 forward) =>
        MathF.Atan2(forward.Y, MathF.Sqrt(forward.X * forward.X + forward.Z * forward.Z)) / Rad;

    static float GripHeading(Vector3 forward, float atPole) =>
        forward.X * forward.X + forward.Z * forward.Z < .000001f
            ? atPole : MathF.Atan2(forward.X, forward.Z) / Rad;

    static float RotationTravel(Quaternion a, Quaternion b)
    {
        var step = a * Quaternion.Inverse(b);
        return 2 * MathF.Atan2(new Vector3(step.X, step.Y, step.Z).Length(), MathF.Abs(step.W)) / Rad;
    }

    void TrackHeadHeading(Pose head, float dt)
    {
        var forward = head.Forward;
        float horizontal = MathF.Sqrt(forward.X * forward.X + forward.Z * forward.Z);
        if (!haveHeadHeading)
        {
            headYaw = Heading(head.Rotation);
            headAtPole = horizontal < .05234f;
            headPastPole = recoveringHeadHeading = false;
            haveHeadHeading = true;
        }
        else
        {
            // When looking vertically, head roll and yaw are indistinguishable.
            // Hold the last heading within 3 degrees, reacquire outside 7 degrees.
            if (horizontal < .05234f) headAtPole = true;
            if (!headAtPole || horizontal > .12187f)
            {
                float observed = MathF.Atan2(forward.X, forward.Z) / Rad;
                float delta = MathF.IEEERemainder(observed + (headPastPole ? 180 : 0) - headYaw, 360);
                float travel = RotationTravel(head.Rotation, previousHead);
                // Also handle a sample stepping across the pole between two frames.
                if (headAtPole || (MathF.Abs(delta) > 90 && horizontal < .5f && travel < 60))
                {
                    headPastPole = MathF.Abs(MathF.IEEERemainder(observed - headYaw, 360)) > 90;
                    delta = MathF.IEEERemainder(observed + (headPastPole ? 180 : 0) - headYaw, 360);
                    headAtPole = false;
                    recoveringHeadHeading = true;
                }
                // Near vertical, a sub-degree head motion can swing the horizontal
                // projection by tens of degrees. A stationary headset has no new yaw.
                if (horizontal < .34202f)
                {
                    float bounded = Math.Clamp(delta, -travel, travel);
                    recoveringHeadHeading = MathF.Abs(delta - bounded) > .01f;
                    delta = bounded;
                }
                else if (recoveringHeadHeading)
                {
                    float limit = travel + 45 * dt;
                    recoveringHeadHeading = MathF.Abs(delta) > limit;
                    delta = Math.Clamp(delta, -limit, limit);
                }
                headYaw = MathF.IEEERemainder(headYaw + delta, 360);
            }
        }
        previousHead = head.Rotation;
    }

    Quaternion NavigationRotation()
    {
        if (navPitch == 0) return Yaw(navYaw);
        // With physical head rotation Y(h)*X(p)*Z(r), the displayed head becomes
        // Y(navYaw+h)*X(navPitch+p)*Z(r). Only the headset supplies the roll.
        return Quaternion.Normalize(Yaw(navYaw + headYaw) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, navPitch * Rad) * Yaw(-headYaw));
    }

    void BeginRightGrip(Pose grip)
    {
        var forward = grip.Forward;
        gripYaw = GripHeading(forward, 0);
        grabYawTravel = 0;
        previousGripRotation = grip.Rotation;
        grabStartElevation = gripElevation = Elevation(forward);
        awaitingGripHeading = gripWasVertical = MathF.Abs(gripElevation) > 88;
    }

    void UpdateRightGrip(Pose grip)
    {
        var forward = grip.Forward;
        float elevation = Elevation(forward);
        float yaw = GripHeading(forward, gripYaw);
        bool vertical = MathF.Abs(elevation) > 88;
        // A controller pointing straight up or down has no observable heading. Capture
        // its yaw on leaving that cone, without feeding the initial wrist roll into yaw.
        if (awaitingGripHeading)
        {
            gripYaw = yaw;
            awaitingGripHeading = vertical;
        }
        // The same pointing direction has two yaw/elevation descriptions. Choose the
        // continuous one so tipping the controller past vertical never adds a half turn.
        float dy = MathF.IEEERemainder(yaw - gripYaw, 360);
        float de = MathF.IEEERemainder(elevation - gripElevation, 360);
        float otherYaw = MathF.IEEERemainder(yaw + 180 - gripYaw, 360);
        float otherElevation = MathF.IEEERemainder(180 - elevation - gripElevation, 360);
        if (dy * dy + de * de > otherYaw * otherYaw + otherElevation * otherElevation)
        {
            dy = otherYaw;
            de = otherElevation;
        }
        gripYaw += dy;
        gripElevation += de;
        // At the pole, wrist roll and heading are indistinguishable. Register the
        // new heading when leaving it, and resume yaw only on subsequent samples.
        if (!vertical && !gripWasVertical)
        {
            float wristTravel = RotationTravel(grip.Rotation, previousGripRotation);
            grabYawTravel += Math.Clamp(dy, -wristTravel, wristTravel);
        }
        previousGripRotation = grip.Rotation;
        gripWasVertical = vertical;
        navPitch = Math.Clamp(grabStartPitch + gripElevation - grabStartElevation, -MaxGrabPitch, MaxGrabPitch);
        navYaw = MathF.IEEERemainder(grabStartYaw - grabYawTravel, 360);
    }
    void RotateAt(Quaternion newRotation, Vector3 localPivot)
    {
        var relative = localPivot * scale;
        offset += Vector3.Transform(relative, rotation) - Vector3.Transform(relative, newRotation);
        rotation = Quaternion.Normalize(newRotation);
    }
    void TurnAt(float degrees, Vector3 pivot)
    {
        navYaw = MathF.IEEERemainder(navYaw + degrees, 360);
        if (grabHand >= 0) grabStartYaw += degrees;
        RotateAt(NavigationRotation(), pivot);
    }
    void ReleasePointer()
    {
        if (mouseHeld) pendingUp |= MouseBits.Left;
        mouseHeld = false; pointer = -1; scrollSign = 0;
    }
    void LoseHand(int i)
    {
        if (pointer == i) ReleasePointer();
        if (panelHand == i) panelHand = -1;
        if (grabHand == i) grabHand = -1;
        if (i == 0) { wristOpen = false; wristPlaced = false; }
        nextHover[i] = 0;
        armed[i] = chorded[i] = sceneGrab[i] = optionConsumed[i] = false;
        primaryTime[i] = optionTime[i] = 0;
        secondaryChord[i]=false;
        previous[i] = default;
        scaling = resizingPanel = false;
    }
    public void Reset()
    {
        LoseHand(0); LoseHand(1);
        offset = Vector3.Zero; rotation = Quaternion.Identity; scale = panelFactor = 1;
        navYaw = navPitch = 0; haveHeadHeading = false;
        mainOpen = placePanel = true; CloseWrist(); lastSnap = -10; time = 0;
    }
    /// <summary>Remove movement, rotation and scaling before the host reanchors to its live game
    /// camera. Preserve the UI's open state and reposition the main screen at the next head pose.</summary>
    public void ResetNavigation()
    {
        bool keepWrist = wristOpen;
        LoseHand(0); LoseHand(1);
        offset = Vector3.Zero; rotation = Quaternion.Identity; scale = panelFactor = 1;
        navYaw = navPitch = 0; haveHeadHeading = false;
        lastSnap = -10; placePanel = true; wristOpen = keepWrist; wristPlaced = false;
    }
    public static bool Hit(Pose ray, Pose surface, Vector2 size, out Vector2 uv, float limit = 5f)
    {
        uv = default;
        if (!ray.Valid || !surface.Valid || size.X <= 0 || size.Y <= 0) return false;
        Pose local = surface.Inverse().Compose(ray);
        if (local.Forward.Z < .0001f) return false;
        float depth = -local.Position.Z / local.Forward.Z;
        if (depth < 0 || depth > limit) return false;
        var point = local.Position + local.Forward * depth;
        uv = new Vector2(.5f + point.X / size.X, .5f - point.Y / size.Y);
        return uv.X >= 0 && uv.X <= 1 && uv.Y >= 0 && uv.Y <= 1;
    }
    bool TouchesPanel(int i)
    {
        if (!mainOpen || !armed[i]) return false;
        var local = panel.Inverse().Compose(World(hands[i].GripPose)).Position / scale;
        var half = PanelSize * (panelFactor * .5f);
        return MathF.Abs(local.Z) <= .08f && MathF.Abs(local.X) < half.X + .025f && MathF.Abs(local.Y) < half.Y + .025f;
    }
    void FaceButtons(int i, float dt, Pose head, ref ControlFrame f)
    {
        var h = hands[i]; var p = previous[i];
        if (h.Primary)
        {
            if (!p.Primary) { primaryTime[i] = 0; chorded[i] = false; }
            float before=primaryTime[i];
            primaryTime[i] += dt;
            chorded[i] |= h.Grip || h.Trigger;
            if(i==0 && !chorded[i] && !h.MenuKey && !h.StickClick && before<.7f && primaryTime[i]>=.7f)
                f.ToggleAutoReadRequested=true;
        }
        else if (p.Primary && !chorded[i] && primaryTime[i] <= ShortPress)
        {
            if (i == 0)
            {
                wristOpen = !wristOpen; wristPlaced = false;
                if (pointer == 1) ReleasePointer();
                Pulse(0,.34f,.035f);
            }
            else
            {
                if (mainOpen && PanelInFrontOf(head)) ToggleMainPanel();
                else { RequestPanel(true); CloseWrist(); }
                Pulse(1,.28f,.025f);
            }
        }
        if (h.MenuKey)
        {
            if(h.Secondary)
                secondaryChord[i] |= h.Menu || h.Grip || h.Trigger || h.StickClick || h.Primary;
            optionTime[i] += dt;
            if (h.Trigger && h.Grip && optionTime[i] >= .5f) optionConsumed[i] = true;
            bool dialogueButton=i==1 && h.Secondary && HoldBForDialogue;
            if(dialogueButton && !secondaryChord[i] && optionTime[i]>ShortPress)
                f.FastDialogueHeld=true;
            if (!dialogueButton && !optionConsumed[i] && optionTime[i] >= 1.5f)
            {
                RecallMainPanel(); optionConsumed[i] = true;
            }
        }
        else
        {
            if(p.Secondary && !secondaryChord[i] && !optionConsumed[i] && optionTime[i]<=ShortPress)
            {
                if(i==0)f.ToggleActionsRequested=true;
                else if(HoldBForDialogue)f.NextLineRequested=true;
                else f.PlaybackRequested=true;
            }
            secondaryChord[i]=false;
            optionTime[i]=0;optionConsumed[i]=false;
        }
        if (!h.StickClick || p.StickClick) return;
        if (i == 0)
        {
            if (h.Grip && !h.Trigger) { RecallMainPanel(); Pulse(0,.28f,.025f); }
            else if (!h.Grip && !h.Trigger && !h.MenuKey) f.PlaybackRequested = true;
        }
        else
        {
            navPitch = 0;
            RotateAt(Yaw(navYaw), head.Position);
            grabHand = -1;
            f.Recentered = true; f.UndoRequested = !h.Trigger && !h.Grip && !h.MenuKey;
        }
    }
    bool PanelInFrontOf(Pose head)
    {
        var view = World(head);
        var towardPanel = (panel.Position - view.Position) / scale;
        float distance = towardPanel.Length();
        if (distance < .3f || distance > PanelDistance * 1.4f) return false;
        var direction = towardPanel / distance;
        var local = Vector3.Transform(direction, Quaternion.Inverse(view.Rotation));
        return local.Z > 0 && MathF.Abs(MathF.Atan2(local.X,local.Z)) < PanelHalfFov.X - .03f
            && MathF.Abs(MathF.Atan2(local.Y,local.Z)) < PanelHalfFov.Y - .03f
            && Vector3.Dot(direction, panel.Forward) > .80f;
    }
    Pose FacingPanel(Pose head,Vector3 direction) => new Pose(head.Position+PanelDistance*direction,
        Quaternion.Normalize(FromTo(head.Forward,direction)*head.Rotation));

    Pose SummonPanel(Pose head)
    {
        Pose central=new Pose(head.Position+PanelDistance*head.Forward,head.Rotation);
        if (!placeAtRightRay || !hands[1].Tracked) return central;
        var ray = hands[1].Pose;
        // Center the panel on the aim ray at the requested distance from the eyes,
        // rather than treating the hand and headset as the same point.
        var origin = ray.Position - head.Position;
        float along = Vector3.Dot(origin,ray.Forward);
        float discriminant = along*along + PanelDistance*PanelDistance - origin.LengthSquared();
        if (discriminant < 0) return central;
        float travel = MathF.Sqrt(discriminant)-along;
        if (travel <= 0) return central;
        var direction = Vector3.Normalize(origin + travel*ray.Forward);
        if (Vector3.Dot(direction,head.Forward)<=0) return central;
        var left=LeftPanelEye;var right=RightPanelEye;
        if (!left.Valid || !right.Valid)
        {
            left=right=new PanelEye(head,-PanelHalfFov.X,PanelHalfFov.X,-PanelHalfFov.Y,PanelHalfFov.Y);
        }
        var half=PanelSize*(panelFactor*.5f);
        var requested=FacingPanel(head,direction);
        if(left.Contains(requested,half)&&right.Contains(requested,half))return requested;
        // Slide along the user's pointing direction until both eyes contain all four
        // corners. The panel remains square to the viewer and at the same distance.
        float lo=0,hi=1;
        var best=central;
        for(int i=0;i<16;i++)
        {
            float t=(lo+hi)*.5f;
            var candidate=FacingPanel(head,Vector3.Normalize(Vector3.Lerp(head.Forward,direction,t)));
            if(left.Contains(candidate,half)&&right.Contains(candidate,half)){lo=t;best=candidate;}
            else hi=t;
        }
        return best;
    }
    void PlacePanel(Pose head)
    {
        if (placePanel)
        {
            trackingPanel = SummonPanel(head);
            panelHeadOrigin = head.Position;
            panelPlacedByHand = false;
            placePanel = placeAtRightRay = false;
        }
        // Navigation and scene scaling move the headset, hands and menu together.
        // Leave the menu steady when the player looks around its controls.
        var local = trackingPanel;
        if (!panelPlacedByHand)
            local = new Pose(local.Position + (head.Position - panelHeadOrigin), local.Rotation);
        panel = World(local);
    }
    Vector2 WorldPanelSize => PanelSize * (panelFactor * scale);
    bool HitPanel(Pose ray, out Vector2 uv) => Hit(ray, panel, WorldPanelSize, out uv, 5f * scale);
    void Sticks(Pose head, float dt, ref ControlFrame f)
    {
        for (int i = 0; i < 2; i++)
        {
            if (!armed[i] || sceneGrab[i]) continue;
            var h = hands[i];
            bool wristRight = i == 1 && wristOpen;
            if (!wristRight && (pointer == i && mouseHeld || mainOpen && HitPanel(World(h.Pose), out _))) continue;
            Vector2 axis = h.Stick;
            if (MathF.Max(MathF.Abs(axis.X), MathF.Abs(axis.Y)) <= DeadZone) continue;
            if (i == 0)
            {
                var upright = Yaw(navYaw + headYaw);
                offset += Vector3.Transform(new Vector3(axis.X, 0, axis.Y), upright) * LocomotionSpeed * dt;
                f.Moving = true;
            }
            else
            {
                if (SmoothTurn && MathF.Abs(axis.X) > DeadZone)
                {
                    TurnAt(axis.X * SmoothTurnSpeed * dt, head.Position); f.Moving = true;
                }
                else if (!SmoothTurn && MathF.Abs(axis.X) > .5f && time - lastSnap >= SnapCooldown)
                {
                    TurnAt(Math.Sign(axis.X) * SnapDegrees, head.Position); lastSnap = time; f.Moving = true;
                }
                if (!wristRight && MathF.Abs(axis.Y) > DeadZone)
                {
                    offset += Vector3.UnitY * axis.Y * LocomotionSpeed * dt; f.Moving = true;
                }
            }
        }
    }
    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        float d = Math.Clamp(Vector3.Dot(a,b), -1, 1);
        if (d < -.9999f)
        {
            var orthogonal = MathF.Abs(a.Y) < .9f ? Vector3.UnitY : Vector3.UnitX;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, orthogonal)), MathF.PI);
        }
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(a,b), 1+d));
    }
    void Grips(ref ControlFrame f)
    {
        for (int i = 0; i < 2; i++)
        {
            var h = hands[i];
            if (!armed[i] || !h.Grip || (i == 1 && wristOpen))
            {
                sceneGrab[i] = false;
                if (panelHand == i) panelHand = -1;
                continue;
            }
            if (previous[i].Grip) continue;
            if (panelHand < 0 && TouchesPanel(i))
            {
                panelHand = i; panelRelative = World(h.GripPose).Inverse().Compose(panel); ReleasePointer();
                Pulse(i,.3f,.022f);
            }
            else if (TryBeginSceneGrab != null && !TouchesPanel(i))
            {
                sceneGrab[i] = TryBeginSceneGrab(i, World(h.GripPose));
                if (sceneGrab[i]) Pulse(i,.3f,.022f);
            }
        }
        bool a = armed[0] && hands[0].Grip, b = armed[1] && hands[1].Grip && !wristOpen;
        if (resizingPanel && !(a && b))
        {
            resizingPanel = false;
            int remaining = a ? 0 : b ? 1 : -1;
            panelHand = remaining;
            if (remaining >= 0) panelRelative = World(hands[remaining].GripPose).Inverse().Compose(panel);
        }
        if (panelHand >= 0)
        {
            if (a && b && !sceneGrab[1-panelHand] && (resizingPanel || TouchesPanel(1-panelHand)))
            {
                var left = World(hands[0].GripPose).Position; var right = World(hands[1].GripPose).Position;
                var mid = (left+right)*.5f; var vector = right-left; float span = vector.Length();
                if (span > .01f)
                {
                    var direction = vector/span;
                    if (!resizingPanel)
                    {
                        panelStartMid = mid; panelStart = panel; panelStartFactor = panelFactor;
                        panelStartSpan = span; panelStartDirection = direction; resizingPanel = true;
                    }
                    panelFactor = Math.Clamp(panelStartFactor*span/panelStartSpan, .3f, 3);
                    var turn = FromTo(panelStartDirection, direction);
                    panel = new Pose(mid + Vector3.Transform((panelStart.Position-panelStartMid)*(panelFactor/panelStartFactor), turn),
                        Quaternion.Normalize(turn*panelStart.Rotation));
                }
            }
            else panel = World(hands[panelHand].GripPose).Compose(panelRelative);
            grabHand = -1; scaling = false; return;
        }
        if (sceneGrab[0] || sceneGrab[1])
        {
            grabHand = -1; scaling = false; return;
        }
        if (a && b && TwoHandScale)
        {
            grabHand = -1;
            var left = hands[0].GripPose.Position; var right = hands[1].GripPose.Position;
            float span = Vector3.Distance(left, right);
            if (span < .01f) { scaling = false; return; }
            if (!scaling)
            {
                scaling = true; startSpan = span; startScale = scale;
                Pulse(0,.20f,.018f); Pulse(1,.20f,.018f);
            }
            float next = Math.Clamp(startScale * span / startSpan, .1f, 10);
            Vector3 mid = (left+right)*.5f;
            Vector3 correction = Vector3.Transform(mid*(scale-next), rotation);
            offset += new Vector3(correction.X, 0, correction.Z);
            scale = next; f.Scaling = true; return;
        }
        scaling = false;
        int active = a && (grabHand != 1 || !b) ? 0 : b ? 1 : -1;
        if (active < 0) { grabHand = -1; return; }
        Pose grip = hands[active].GripPose;
        if (grabHand != active)
        {
            grabHand = active; grabStartYaw = navYaw; grabStartPitch = navPitch;
            startHandYaw = Heading(grip.Rotation); gripAnchor = World(grip).Position;
            if (active == 1) BeginRightGrip(grip);
        }
        if (active == 1) UpdateRightGrip(grip);
        else navYaw = MathF.IEEERemainder(grabStartYaw + startHandYaw - Heading(grip.Rotation), 360);
        rotation = NavigationRotation();
        offset = gripAnchor - Vector3.Transform(grip.Position * scale, rotation);
    }
    void Wrist(Pose head, float dt, ref ControlFrame f)
    {
        f.WristVisible = wristOpen && hands[0].Tracked;
        if (!f.WristVisible) { wristPlaced = false; return; }
        var view = World(head);
        Vector3 center = World(hands[0].GripPose).Position + Vector3.Transform(new Vector3(0,.105f,.035f), view.Rotation);
        if (!wristPlaced) { wrist = new Pose(center,view.Rotation); wristPlaced = true; }
        else
        {
            float blend = Math.Clamp(dt*20, 0, 1);
            wrist = new Pose(Vector3.Lerp(wrist.Position,center,blend),Quaternion.Slerp(wrist.Rotation,view.Rotation,blend));
        }
        f.WristPose = wrist; f.WristSize = WristSize;
        if (!armed[1]) return;
        f.WristPointerRay = World(hands[1].Pose);
        f.WristPointerValid = Hit(f.WristPointerRay,wrist,WristSize,out f.WristPointerUV,2);
    }
    void Pointers(ref ControlFrame f)
    {
        f.LeftTriggerDown = armed[0] && hands[0].Trigger && !previous[0].Trigger;
        f.RightTriggerDown = armed[1] && hands[1].Trigger && !previous[1].Trigger;
        int selected = mouseHeld ? pointer : -1;
        int preferred = pointer >= 0 ? pointer : 1;
        int bestPriority = -1;
        for (int j = 0; j < 2; j++)
        {
            int i = j == 0 ? preferred : 1-preferred;
            if (!armed[i] || i == 1 && wristOpen || panelHand >= 0 || sceneGrab[i] || hands[i].Grip) continue;
            var ray = World(hands[i].Pose);
            bool down = hands[i].Trigger && !previous[i].Trigger;
            bool hit = mainOpen && HitPanel(ray, out _);
            int priority = down ? 2 : MathF.Abs(hands[i].Stick.Y) > .7f ? 1 : 0;
            if (hit && !mouseHeld && priority > bestPriority) { selected = i; bestPriority = priority; }
            if (!hit && down && !(mouseHeld && pointer == i))
            {
                if (i == 0) f.LeftWorldSelectDown = true; else f.RightWorldSelectDown = true;
                f.WorldSelectPressed = true; f.WorldSelectHand = i; f.WorldSelectRay = ray;
            }
        }
        if (selected < 0) { if (pointer >= 0) ReleasePointer(); }
        else if (!mainOpen || !armed[selected] || sceneGrab[selected] || (selected == 1 && wristOpen)) ReleasePointer();
        else
        {
            pointer = selected; f.PointerHand = pointer; f.PointerRay = World(hands[pointer].Pose);
            f.PointerValid = HitPanel(f.PointerRay,out f.PointerUV);
            if (!mouseHeld && f.PointerValid && hands[pointer].Trigger && !previous[pointer].Trigger)
            { mouseHeld = true; f.MouseDown = MouseBits.Left; }
            if (mouseHeld && !hands[pointer].Trigger) ReleasePointer();
        }
        int scrollHand = f.WristVisible && armed[1] && f.WristPointerValid ? 1 : f.PointerValid && !mouseHeld ? f.PointerHand : -1;
        int sign = scrollHand >= 0 && MathF.Abs(hands[scrollHand].Stick.Y) > .7f ? Math.Sign(hands[scrollHand].Stick.Y) : 0;
        if (sign != 0 && (scrollSign != sign || time >= nextScroll))
        {
            if (scrollHand == 1 && f.WristVisible) f.WristWheel = sign; else f.Wheel = sign;
            nextScroll = time+.05f;
        }
        scrollSign = sign;
        f.MouseHeld = mouseHeld ? MouseBits.Left : MouseBits.None;
    }
    public ControlFrame Update(Pose head, HandInput left, HandInput right, float deltaTime, bool focused=true)
    {
        float dt = float.IsFinite(deltaTime) ? Math.Clamp(deltaTime,0,.125f) : 0;
        time += dt;
        var f = new ControlFrame { PointerHand=-1, WorldSelectHand=-1 };
        hands[0] = left; hands[1] = right;
        bool active = focused && head.Valid;
        // The SteamVR dashboard can take input focus while valid stereo views
        // keep rendering underneath it. Head tracking still owns those views.
        if (head.Valid)
        {
            float oldYaw = headYaw;
            TrackHeadHeading(head, dt);
            if (navPitch != 0 && headYaw != oldYaw)
            {
                bool holding = active && grabHand >= 0 && hands[grabHand].Tracked && hands[grabHand].Grip;
                RotateAt(NavigationRotation(), holding ? hands[grabHand].GripPose.Position : head.Position);
            }
        }
        else haveHeadHeading = false;
        if (active && mainOpen) PlacePanel(head);
        for (int i = 0; i < 2; i++)
        {
            if (!active || !hands[i].Tracked)
            {
                if (armed[i] || previous[i].Tracked) LoseHand(i);
                continue;
            }
            if (!armed[i]) armed[i] = hands[i].Neutral;
            if (armed[i]) FaceButtons(i,dt,head,ref f);
        }
        if (active)
        {
            if (mainOpen && placePanel) PlacePanel(head);
            Sticks(head,dt,ref f);
            if (mainOpen && f.Moving) PlacePanel(head);
            Grips(ref f);
            if (mainOpen && panelHand >= 0)
            {
                var inverse = Quaternion.Inverse(rotation);
                trackingPanel = new Pose(Vector3.Transform(panel.Position-offset,inverse)/scale,
                    Quaternion.Normalize(inverse*panel.Rotation));
                panelPlacedByHand = true;
            }
            else if (mainOpen) PlacePanel(head);
            Wrist(head,dt,ref f); Pointers(ref f);
            f.PanelVisible = mainOpen; f.PanelPose = panel; f.PanelSize = WorldPanelSize;
            f.LeftTracked = left.Tracked; f.RightTracked = right.Tracked;
            if (left.Tracked) { f.LeftPose=World(left.GripPose); f.LeftAim=World(left.Pose); }
            if (right.Tracked) { f.RightPose=World(right.GripPose); f.RightAim=World(right.Pose); }
            f.LeftSceneGrabbed=sceneGrab[0]; f.RightSceneGrabbed=sceneGrab[1];
        }
        for (int i=0; i<2; i++) previous[i]=armed[i]?hands[i]:default;
        f.OriginOffset=offset; f.RigRotation=rotation; f.RigScale=scale; f.YawDegrees=navYaw;
        f.MouseUp |= pendingUp; pendingUp=MouseBits.None;
        return f;
    }
}
