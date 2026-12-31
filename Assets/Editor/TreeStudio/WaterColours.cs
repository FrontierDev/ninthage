using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The colours that types of water plants start with. Petal colours are also those of plumes, corals and tubes, and heart
    /// colours those of clubs, bulbs and the inside of tubes.
    /// </summary>
    internal static class WaterColours
    {
        public static FlowerColours Preset(WaterType type)
        {
            switch (type)
            {
                case WaterType.Bulrush:
                    return Of(Leaves(38, 52, 34, 56, 74, 42, 82, 100, 54, 116, 126, 70), Stems(60, 70, 44, 108, 116, 68), Petals(120, 96, 58, 150, 124, 78, 184, 160, 110), Hearts(44, 28, 20, 86, 56, 36));
                case WaterType.Rush:
                    return Of(Leaves(34, 46, 30, 50, 64, 36, 74, 86, 44, 112, 108, 58), Stems(54, 62, 38, 100, 104, 56), Petals(110, 86, 52, 136, 108, 66, 160, 134, 88), Hearts(62, 42, 26, 118, 86, 50));
                case WaterType.Butterbur:
                    return Of(Leaves(38, 54, 34, 58, 76, 42, 86, 104, 54, 118, 130, 72), Stems(74, 56, 52, 134, 104, 88), Petals(140, 100, 110, 176, 134, 138, 206, 172, 168), Hearts(150, 120, 90, 206, 176, 130));
                case WaterType.Marigold:
                    return Of(Leaves(32, 50, 28, 46, 68, 34, 70, 94, 42, 102, 118, 54), Stems(60, 70, 40, 112, 116, 60), Petals(206, 140, 22, 232, 176, 38, 246, 208, 88), Hearts(170, 116, 20, 226, 182, 56));
                case WaterType.Waterlily:
                    return Of(Leaves(34, 50, 34, 52, 72, 42, 78, 98, 54, 112, 124, 74), Stems(66, 56, 44, 112, 96, 66), Petals(214, 170, 176, 234, 220, 214, 246, 242, 232), Hearts(202, 134, 28, 244, 196, 76));
                case WaterType.Crowfoot:
                    return Of(Leaves(30, 46, 28, 46, 66, 34, 70, 92, 42, 104, 120, 58), Stems(52, 60, 36, 92, 98, 54), Petals(214, 206, 170, 236, 232, 214, 246, 244, 236), Hearts(190, 146, 40, 236, 196, 80));
                case WaterType.Eelgrass:
                    return Of(Leaves(28, 42, 28, 42, 60, 34, 62, 82, 42, 94, 106, 56), Stems(46, 54, 34, 84, 90, 52), Petals(110, 100, 60, 140, 128, 78, 170, 158, 104), Hearts(90, 76, 44, 140, 122, 72));
                case WaterType.Lampreed:
                    return Of(Leaves(30, 48, 50, 42, 68, 66, 62, 96, 86, 102, 134, 108), Stems(44, 46, 58, 88, 90, 104), Petals(66, 90, 104, 96, 130, 134, 150, 178, 166), Hearts(38, 120, 120, 150, 232, 206), new Color32(80, 226, 196, 255), 1.5f, 0.2f);
                case WaterType.Dewcup:
                    return Of(Leaves(48, 40, 62, 74, 58, 86, 112, 84, 108, 164, 128, 126), Stems(54, 40, 52, 110, 82, 90), Petals(120, 80, 110, 160, 116, 136, 206, 168, 164), Hearts(150, 180, 200, 224, 240, 244), new Color32(170, 214, 255, 255), 0.6f, 0f);
                case WaterType.Moonpad:
                    return Of(Leaves(30, 46, 52, 46, 68, 70, 72, 98, 90, 122, 138, 112), Stems(74, 44, 58, 124, 82, 88), Petals(96, 100, 168, 160, 168, 212, 226, 230, 240), Hearts(214, 206, 160, 250, 244, 208), new Color32(190, 208, 255, 255), 0.9f, 0.25f);
                case WaterType.Veilweed:
                    return Of(Leaves(52, 28, 46, 82, 42, 60, 118, 62, 72, 164, 100, 88), Stems(48, 28, 40, 90, 52, 62), Petals(120, 60, 80, 160, 90, 100, 206, 140, 130), Hearts(214, 120, 90, 255, 206, 150), new Color32(255, 150, 96, 255), 1.4f, 0f);
                case WaterType.Murkfan:
                    return Of(Leaves(40, 46, 52, 60, 68, 72, 88, 96, 94, 124, 128, 118), Stems(50, 46, 50, 96, 88, 88), Petals(74, 38, 52, 146, 70, 66, 214, 140, 96), Hearts(230, 170, 90, 255, 226, 150), new Color32(255, 180, 90, 255), 0.7f, 0f);
                case WaterType.Chimney:
                    return Of(Leaves(40, 46, 52, 60, 68, 72, 88, 96, 94, 124, 128, 118), Stems(50, 46, 50, 96, 88, 88), Petals(58, 58, 92, 108, 98, 140, 176, 158, 172), Hearts(20, 26, 52, 110, 190, 220), new Color32(90, 190, 240, 255), 1.1f, 0f);
                default:
                    return Of(Leaves(48, 60, 34, 74, 88, 46, 110, 118, 58, 150, 148, 82), Stems(88, 88, 50, 146, 140, 82), Petals(82, 58, 48, 124, 94, 72, 176, 146, 112), Hearts(80, 60, 40, 130, 104, 70));
            }
        }

        // Four leaf colours from deep shade to sunlit tips, two of the stem, three of petals from foot to tip, two of the heart.
        private static Color32[] Leaves(params byte[] c) => Colours(c);
        private static Color32[] Stems(params byte[] c) => Colours(c);
        private static Color32[] Petals(params byte[] c) => Colours(c);
        private static Color32[] Hearts(params byte[] c) => Colours(c);

        private static Color32[] Colours(byte[] c)
        {
            Color32[] colours = new Color32[c.Length / 3];
            for (int i = 0; i < colours.Length; i++) colours[i] = new Color32(c[i * 3], c[i * 3 + 1], c[i * 3 + 2], 255);
            return colours;
        }

        private static FlowerColours Of(Color32[] leaves, Color32[] stems, Color32[] petals, Color32[] hearts, Color32 glow = default, float strength = 0f, float spread = 0f) => new FlowerColours
        {
            LeafDark = leaves[0], LeafMid = leaves[1], LeafLight = leaves[2], LeafTip = leaves[3], StemDark = stems[0], StemLight = stems[1],
            PetalFoot = petals[0], PetalMid = petals[1], PetalTip = petals[2], HeartDark = hearts[0], HeartLight = hearts[1],
            Glow = strength > 0f ? glow : new Color32(255, 255, 255, 255), GlowStrength = strength, GlowSpread = spread
        };
    }
}
