using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Animation;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace WanderingMerchant;

// Build a combat scene around the standing Blitz merchant. The shop's button,
// inventory tokens, input handlers and particles belong to the shop alone.
[HarmonyPatch(typeof(MonsterModel), nameof(MonsterModel.CreateVisuals))]
internal static class MerchantVisuals
{
    internal const string SkeletonPath =
        "res://animations/backgrounds/blitz_merchant_room/top/blitz_merchant_top_skel_data.tres";

    private static bool Prefix(MonsterModel __instance, ref NCreatureVisuals __result)
    {
        if (__instance is not WanderingMerchantMonster) return true;

        var visuals = new NCreatureVisuals { Name = "WanderingMerchant" };
        void Add(Node node)
        {
            visuals.AddChild(node);
            node.Owner = visuals;
            node.UniqueNameInOwner = true;
        }

        var body = (Node2D)ClassDB.Instantiate("SpineSprite").AsGodotObject();
        body.Name = "Visuals";
        body.Set("skeleton_data_res", PreloadManager.Cache.GetAsset<Resource>(SkeletonPath));
        body.Position = new Vector2(-75, -38);
        body.Scale = Vector2.One * .32f;
        Add(body);
        body.AddChild(FoldedArms.CreateSleeves());
        Add(new Control
        {
            Name = "Bounds", Position = new Vector2(-134, -312), Size = new Vector2(268, 312),
            MouseFilter = Control.MouseFilterEnum.Ignore
        });
        Add(new Marker2D { Name = "CenterPos", Position = new Vector2(0, -160) });
        Add(new Marker2D { Name = "IntentPos", Position = new Vector2(0, -368) });
        Add(new Marker2D { Name = "TalkPos", Position = new Vector2(-156, -384) });
        __result = visuals;
        return false;
    }

    private static readonly string[] StallSlots = ["shadow", "blanket", "pole", "bandage_2", "red_bandage", "fire_mock"];
    internal static bool IsStall(string slot) => StallSlots.Contains(slot);

    internal static void HideStall(MegaSkeleton skeleton)
    {
        foreach (string slot in StallSlots)
            skeleton.FindSlot(slot)?.BoundObject.Call("set_color", Colors.Transparent);
    }

    internal static CreatureAnimator Animate(MegaSprite sprite)
    {
        var body = (Node2D)sprite.BoundObject;
        var idle = new AnimState("animation", true);
        var animator = new CreatureAnimator(idle, sprite);
        var skeleton = sprite.GetSkeleton()!;
        var torso = skeleton.FindBone("body_upper")!;
        var front = skeleton.FindBone("arm_upper_l")!;
        var elbow = skeleton.FindBone("arm_lower_l")!;
        var back = skeleton.FindBone("arm_upper_r")!;
        var leftHand = skeleton.FindBone("hand_l")!;
        var rightHand = skeleton.FindBone("hand_r")!;
        FoldedArms? arms = null;
        // XYZ drive the torso and upper arms. W folds the forearms in.
        var folded = new Vector4(0, 20, -44, 1);
        var pose = folded;
        Vector3 rest = Vector3.Zero;
        float elbowRest = 0;
        Vector2 wrists = Vector2.Zero;
        Tween? motion = null;

        // Layer the gesture over the shop rig's breathing cycle. Restore the
        // local angles after Spine computes the world pose so unkeyed bones
        // never accumulate rotation. Feet and combat markers stay planted.
        static float Rotation(MegaBone bone) => bone.BoundObject.Call("get_rotation").AsSingle();
        void Rotate(Vector3 angles)
        {
            torso.SetRotation(angles.X);
            front.SetRotation(angles.Y);
            back.SetRotation(angles.Z);
        }
        sprite.ConnectBeforeWorldTransformsChange(Callable.From<GodotObject>(_ =>
        {
            if (pose == Vector4.Zero) return;
            rest = new Vector3(Rotation(torso), Rotation(front), Rotation(back));
            elbowRest = Rotation(elbow);
            // The shop's beckoning motion also pulls the robe away from
            // the folded cuff. Dampen it only while the arms are tucked.
            float tuck = .9f * pose.W;
            Rotate(new Vector3(rest.X + pose.X, Mathf.Lerp(rest.Y, -126, tuck) + pose.Y, rest.Z + pose.Z));
            elbow.SetRotation(Mathf.Lerp(elbowRest, -55, tuck));
            wrists = new Vector2(Rotation(leftHand), Rotation(rightHand));
            leftHand.SetRotation(Mathf.Lerp(wrists.X, -3, pose.W));
            rightHand.SetRotation(Mathf.Lerp(wrists.Y, 10, pose.W));
        }));
        sprite.ConnectWorldTransformsChanged(Callable.From<GodotObject>(_ =>
        {
            if (pose == Vector4.Zero) return;
            // Spine applies the idle track's draw order on its first update.
            arms ??= new FoldedArms(body, skeleton);
            arms.Apply(sprite, pose.W);
            Rotate(rest);
            elbow.SetRotation(elbowRest);
            leftHand.SetRotation(wrists.X);
            rightHand.SetRotation(wrists.Y);
        }));

        var apply = Callable.From<Vector4>(angles => pose = angles);
        void Gesture(string trigger, Vector4 angles, double duration, double hold = 0)
        {
            animator.AddAnyState(trigger, idle, () =>
            {
                motion?.Kill();
                motion = body.CreateTween().SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
                motion.TweenMethod(apply, pose, angles, duration);
                motion.TweenMethod(apply, angles, folded, .36).SetDelay(hold);
                return false; // Keep the current Spine track playing.
            });
        }
        Gesture("Attack", new Vector4(17, -35, -29, 0), .15, .08);
        Gesture("spew", new Vector4(11, -27, 12, 0), .15, .55);
        Gesture("throw", new Vector4(12, -49, -20, 0), .15, .08);
        Gesture("Cast", new Vector4(-10, -24, 42, 0), .32, .17);
        Gesture("Hit", new Vector4(-14, 22, -40, 1), .08);
        animator.AddAnyState("Dead", new AnimState("done", false), () =>
        {
            motion?.Kill();
            pose = Vector4.Zero;
            arms?.Reset();
            return true;
        });
        return animator;
    }
}
