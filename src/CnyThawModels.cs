using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CnyThawPet
{
    public enum ParticleKind
    {
        IceShard = 0,
        WaterDrop = 1,
        FrostMist = 2,
        HeatWave = 3,
        RedEnvelope = 4,
        MusicNote = 5
    }

    public class ThawParticle
    {
        public ParticleKind Kind;
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double RotDeg;
        public double RotSpeed;
        public double Size;
        public double Life;
        public double MaxLife;
        public Color Color;
        public string Symbol;
    }

    public class IceArmorChunk
    {
        public int Row; // 0 = Top (Head/Mouth), 1 = Mid (Chest/Scroll), 2 = Bottom (Legs)
        public int Col; // 0 = Left, 1 = Center, 2 = Right
        public double IceHealth; // 0.0 (shattered/melted) .. 1.0 (solid thick glacier ice)
        public Rect LastScreenRect;
        public double HitFlashTimer;
        public int CrackSeed;
    }

    public class DefrostSpriteBank
    {
        public ImageSource PoseFrozenScroll;
        public ImageSource PoseShiverSing;
        public ImageSource PoseRedPacketGreet;
        public ImageSource PoseSupermarketWork;

        public ImageSource PropHairdryer;
        public ImageSource PropFreezeSpray;

        public DefrostSpriteBank(string assetsDir)
        {
            string sp = Path.Combine(assetsDir, "sprites");
            PoseFrozenScroll = LoadPng(Path.Combine(sp, "pose_frozen_scroll.png"));
            PoseShiverSing = LoadPng(Path.Combine(sp, "pose_shiver_sing.png"));
            PoseRedPacketGreet = LoadPng(Path.Combine(sp, "pose_redpacket_greet.png"));
            PoseSupermarketWork = LoadPng(Path.Combine(sp, "pose_supermarket_work.png"));

            PropHairdryer = LoadPng(Path.Combine(sp, "prop_hairdryer.png"));
            PropFreezeSpray = LoadPng(Path.Combine(sp, "prop_freeze_spray.png"));
        }

        private static ImageSource LoadPng(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                BitmapImage bi = new BitmapImage();
                using (MemoryStream ms = new MemoryStream(bytes))
                {
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = ms;
                    bi.EndInit();
                }
                bi.Freeze();
                return bi;
            }
            catch
            {
                return null;
            }
        }
    }
}
