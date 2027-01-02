using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace WanderingMerchant;

// The native power row, tooltip and flash use two non-virtual texture
// getters. Supply the embedded tag only for this power, without a PCK.
[HarmonyPatch]
internal static class SaleIcon
{
    private static readonly Lazy<Texture2D> Texture = new(Load);

    private static IEnumerable<MethodBase> TargetMethods() =>
    [
        AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.Icon)),
        AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.BigIcon))
    ];

    private static bool Prefix(PowerModel __instance, ref Texture2D __result)
    {
        if (__instance is not FirstThreeFreePower) return true;
        __result = Texture.Value;
        return false;
    }

    private static Texture2D Load()
    {
        using var stream = typeof(SaleIcon).Assembly.GetManifestResourceStream("SaleIcon.svg")!;
        using var reader = new StreamReader(stream);
        using var image = new Image();
        image.LoadSvgFromString(reader.ReadToEnd(), 2);
        image.FixAlphaEdges();
        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }
}
