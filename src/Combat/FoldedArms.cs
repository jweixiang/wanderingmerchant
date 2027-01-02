using Godot;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;

namespace WanderingMerchant;

// The shop rig binds the robe to the right forearm. Bending that bone back
// across the chest also folds the entire robe. Move the skinned arms during
// the gesture and blend into the tucked pose as the wrists reach the sleeves.
internal sealed class FoldedArms
{
    private readonly Node2D _body;
    private readonly Sprite2D _sleeves;
    private readonly List<Node2D> _far = [];
    private readonly List<Node2D> _near = [];

    internal static Sprite2D CreateSleeves()
    {
        using var stream = typeof(FoldedArms).Assembly.GetManifestResourceStream("FoldedSleeves.svg")!;
        using var reader = new StreamReader(stream);
        using var image = new Image();
        // Match the soft painted edges of the robe. Rasterize at half the
        // rig resolution and bleed color into transparent texels before filtering.
        image.LoadSvgFromString(reader.ReadToEnd(), 1.25f);
        image.FixAlphaEdges();
        image.Resize(image.GetWidth() * 2, image.GetHeight() * 2, Image.Interpolation.Bilinear);
        // Draw after the Spine meshes at the body's depth. Raising this sprite
        // above the creature also puts the folded hands over damage numbers.
        return new Sprite2D
        {
            Name = "FoldedSleeves", Texture = ImageTexture.CreateFromImage(image),
            // Anchor the bottom of the sleeves to the torso.
            Centered = false, Offset = new Vector2(-275, 147.5f - image.GetHeight()), Visible = false
        };
    }

    internal FoldedArms(Node2D body, MegaSkeleton skeleton)
    {
        _body = body;
        _sleeves = body.GetNode<Sprite2D>("FoldedSleeves");
        // SpineSprite creates one internal mesh per draw slot. Slot order
        // differs between the setup pose and the moving shop animation.
        var slots = skeleton.BoundObject.Call("get_draw_order").AsGodotArray();
        for (int i = 0; i < slots.Count; i++)
        {
            string name = slots[i].AsGodotObject().Call("get_data").AsGodotObject().Call("get_name").AsString();
            if (body.GetChild(i, true) is not Node2D mesh || mesh.GetClass() != "SpineMesh2D") continue;
            if (name is "l_thumb" or "l_arm_extended" or "l_index" or "l_pinky") _far.Add(mesh);
            if (name == "r_arm") _near.Add(mesh);
        }
    }

    internal void Apply(MegaSprite sprite, float amount)
    {
        if (amount <= .03f) { Reset(); return; }
        var inverse = _body.GlobalTransform.AffineInverse();
        Transform2D Bone(string name) => inverse * sprite.GetGlobalBoneTransform(name)!.Value;
        var torso = Bone("body_upper");
        // Each hand shares a mesh with its forearm. In guard the crossed arms
        // and the folds under the resting fingers follow the chest.
        var tilt = torso.Rotation - Mathf.DegToRad(-112);
        _sleeves.Transform = new Transform2D(tilt, torso.Origin);
        float tucked = Mathf.SmoothStep(.86f, 1, amount);
        _sleeves.Visible = tucked > 0;
        _sleeves.Modulate = new Color(1, 1, 1, tucked);
        if (tucked >= 1)
        {
            foreach (var mesh in _far) mesh.Modulate = Colors.Transparent;
            foreach (var mesh in _near) mesh.Modulate = Colors.Transparent;
            return;
        }
        void Place(List<Node2D> meshes, Transform2D elbow, Vector2 offset, float angle, float scale, int layer)
        {
            float turn = Mathf.DegToRad(angle) + tilt - elbow.Rotation;
            // Both arms sweep below the chin when going into and out of guard.
            turn = layer == 1 ? -Mathf.PosMod(-turn, Mathf.Tau) : Mathf.PosMod(turn, Mathf.Tau);
            var pose = new Transform2D(turn * amount, Vector2.Zero)
                .Scaled(Vector2.One * Mathf.Lerp(1, scale, amount));
            var target = torso.Origin + offset.Rotated(tilt);
            pose.Origin = elbow.Origin.Lerp(target, amount) - pose * elbow.Origin;
            var tint = layer == 1 ? Colors.White.Lerp(new Color(.79f, .82f, .87f), amount) : Colors.White;
            tint.A = 1 - tucked;
            foreach (var mesh in meshes)
            {
                mesh.Transform = pose;
                mesh.ZIndex = amount > .3f ? layer : 0;
                mesh.Modulate = tint;
            }
        }
        Place(_far, Bone("arm_lower_l"), new Vector2(-174, -5), -21, 1.34f, 1);
        Place(_near, Bone("arm_lower_r"), new Vector2(92, 20), -157, 1.4f, 2);
    }

    internal void Reset()
    {
        _sleeves.Visible = false;
        foreach (var mesh in _far.Concat(_near))
        {
            mesh.Transform = Transform2D.Identity;
            mesh.ZIndex = 0;
            mesh.Modulate = Colors.White;
        }
    }
}
