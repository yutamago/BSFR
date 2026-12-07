using IPA.Config.Stores.Attributes;
using IPA.Config.Stores.Converters;

namespace BSFR
{
    internal enum FoveationMode
    {
        // Doesn't change rendering.
        Off,

        // Always centered.
        Fixed,

        // Follows the gaze; centered, with the fixed radii, when the headset doesn't report one.
        EyeTracked,
    }

    internal enum VerticalOrientation
    {
        // Built-in pipeline (1.44.1): flipped. URP (1.45.1 and later): flipped unless drawing straight into the headset's image.
        Auto,
        Flipped,
        NotFlipped,
    }

    // UserData/BSFR.json. Radii are angles from the gaze point (or the view's center).
    internal class PluginConfig
    {
        [UseConverter(typeof(EnumConverter<FoveationMode>))]
        public virtual FoveationMode Mode { get; set; } = FoveationMode.EyeTracked;

        // Full detail inside this radius; every other 2x2 block skipped outside it.
        public virtual float InnerRadiusDegrees { get; set; } = 20f;

        // Outside this radius, three 2x2 blocks in four are skipped, if SkipMoreOutside is on.
        public virtual float OuterRadiusDegrees { get; set; } = 35f;

        // Radii used without gaze data, where you may look anywhere.
        public virtual float FixedInnerRadiusDegrees { get; set; } = 30f;

        public virtual float FixedOuterRadiusDegrees { get; set; } = 45f;

        public virtual bool SkipMoreOutside { get; set; } = true;

        // Menus are mostly text, so by default only songs are foveated.
        public virtual bool InMenus { get; set; } = false;

        // Paints skipped pixels magenta instead of filling them, to see the pattern.
        public virtual bool ShowSkipped { get; set; } = false;

        [UseConverter(typeof(EnumConverter<VerticalOrientation>))]
        public virtual VerticalOrientation Orientation { get; set; } = VerticalOrientation.Auto;
    }
}
