using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace CnyThawPet
{
    public class ThawDrawCanvas : FrameworkElement
    {
        public Action<DrawingContext> OnDraw;
        protected override void OnRender(DrawingContext dc)
        {
            if (OnDraw != null) OnDraw(dc);
        }
    }

    public class CnyThawWindow : Window
    {
        // Verified 2027 Chinese Lunisolar Calendar Dates:
        // 2027-02-05 = 除夕 (腊月廿九)
        // 2027-02-06 = 2027丁未羊年正月初一春节
        public static readonly DateTime Cny2027SpringFestival = new DateTime(2027, 2, 6, 0, 0, 0, DateTimeKind.Local);
        public static readonly DateTime Cny2027NewYearsEve = new DateTime(2027, 2, 5, 0, 0, 0, DateTimeKind.Local);
        public static readonly DateTime DefrostSeasonStart = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Local);

        public readonly DefrostSpriteBank Sprites;
        public readonly DefrostAudioEngine Audio;

        public double PetX;
        public double PetBaseY;
        public double PetScale = 0.88;

        public bool CountToNewYearsEve = false; // Default false = 2027春节 (2月6日), true = 2027除夕 (2月5日)
        public bool HairdryerEquipped = false;
        public bool IsFullyThawedOnDuty = false;
        public bool IsMouthExposedEarly = false;
        public bool UseRedPacketPoseWhenThawed = false;

        public Action OnStateChangedForTray;
        public Action RequestContextMenuAtCursor;

        private readonly ThawDrawCanvas _canvas = new ThawDrawCanvas();
        private readonly Stopwatch _clock = new Stopwatch();
        private readonly Random _rng = new Random();

        // 3x3 Shatterable 3D Crystal Glacier Ice Chunks (Row 0 = Head/Mouth, Row 1 = Chest/Scroll, Row 2 = Legs)
        private readonly IceArmorChunk[,] _iceGrid = new IceArmorChunk[3, 3];
        private readonly List<ThawParticle> _particles = new List<ThawParticle>();

        private double _lastTime;
        private double _audibleWakeTimer = 0.0; // Keeps muffled/clear song audible during active interaction
        private double _shakeTimer = 0.0;
        private double _shakeAmp = 0.0;
        private double _squashX = 1.0;
        private double _squashY = 1.0;
        private double _sprayAnimTimer = 0.0;
        private double _noteSpawnAcc = 0.0;
        private double _dripSpawnAcc = 0.0;

        // Interactive Hitboxes
        private Rect _iceBodyRect;
        private Rect _plaqueRect;
        private Rect _muteBtnRect;
        private Rect _hairdryerSlotRect;
        private Rect _freezeSpraySlotRect;
        private bool _hoverHairdryer = false;
        private bool _hoverFreezeSpray = false;
        private Point _cursorPos;
        private bool _cursorKnown = false;
        private bool _leftMouseHeld = false;

        // Dragging state
        private bool _isDraggingPet = false;
        private bool _potentialDragOnBody = false;
        private Point _downPt;
        private Vector _dragOffset;

        private static readonly Typeface BoldFont = new Typeface(new FontFamily("Microsoft YaHei UI, Microsoft YaHei"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        private static readonly Typeface RegFont = new Typeface(new FontFamily("Microsoft YaHei UI, Microsoft YaHei"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Brush HitPadBrush = MakeFrozenBrush(Color.FromArgb(4, 16, 20, 24));

        private static Brush MakeFrozenBrush(Color c)
        {
            SolidColorBrush b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static Pen MakeFrozenPen(Color c, double w)
        {
            Pen p = new Pen(MakeFrozenBrush(c), w);
            p.StartLineCap = PenLineCap.Round;
            p.EndLineCap = PenLineCap.Round;
            p.LineJoin = PenLineJoin.Round;
            p.Freeze();
            return p;
        }

        public CnyThawWindow(DefrostSpriteBank sprites, DefrostAudioEngine audio)
        {
            Sprites = sprites;
            Audio = audio;

            Title = "AndyCny2027DefrostPet";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = null;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;

            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;

            Rect work = SystemParameters.WorkArea;
            PetX = Math.Max(220.0, work.Right - 230.0);
            PetBaseY = work.Bottom - 68.0;

            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    IceArmorChunk ck = new IceArmorChunk();
                    ck.Row = r;
                    ck.Col = c;
                    ck.CrackSeed = (r * 7 + c * 13 + 5);
                    _iceGrid[r, c] = ck;
                }
            }

            ResetToCalendarNaturalDefrost(false);

            _canvas.OnDraw = RenderScene;
            Content = _canvas;

            SourceInitialized += OnSourceInit;
            Closed += OnWindowClosed;

            MouseLeftButtonDown += OnLeftDown;
            MouseMove += OnMouseMoved;
            MouseLeftButtonUp += OnLeftUp;
            MouseRightButtonUp += OnRightUp;
            MouseWheel += OnWheel;
            KeyDown += OnKeyPressed;
        }

        private void OnSourceInit(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Win32Helper.HideFromAltTab(hwnd);

            // Brief 3.5s muffled ice preview on startup so user immediately hears him muffled inside the ice!
            _audibleWakeTimer = 3.6;

            _clock.Start();
            _lastTime = 0;
            CompositionTarget.Rendering += OnFrameTick;
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            CompositionTarget.Rendering -= OnFrameTick;
            Audio.Dispose();
        }

        public DateTime GetTargetFestivalTime()
        {
            return CountToNewYearsEve ? Cny2027NewYearsEve : Cny2027SpringFestival;
        }

        /// <summary>
        /// Real-time astronomical calendar natural defrost fraction (0.0 .. 1.0) toward 2027 Spring Festival!
        /// On 2026-12-15, naturally sits around ~58.8% and climbs continuously every second toward 100.0% on 2027-02-06!
        /// </summary>
        public double ComputeCalendarNaturalDefrost01()
        {
            DateTime now = DateTime.Now;
            DateTime target = GetTargetFestivalTime();
            if (now >= target) return 1.0;
            double totalSec = Math.Max(1.0, (target - DefrostSeasonStart).TotalSeconds);
            double elapsedSec = Math.Max(0.0, (now - DefrostSeasonStart).TotalSeconds);
            return Math.Max(0.05, Math.Min(0.999, elapsedSec / totalSec));
        }

        public double ComputeCurrentEffectiveDefrost01()
        {
            if (IsFullyThawedOnDuty) return 1.0;
            double sumIce = 0.0;
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    sumIce += _iceGrid[r, c].IceHealth;
                }
            }
            double avgIce = sumIce / 9.0;
            return Math.Max(0.0, Math.Min(1.0, 1.0 - avgIce));
        }

        public void ResetToCalendarNaturalDefrost(bool playFreezeSprayFx)
        {
            double nat = ComputeCalendarNaturalDefrost01();
            HairdryerEquipped = false;

            if (nat >= 1.0)
            {
                InstantDefrost100();
                return;
            }

            IsFullyThawedOnDuty = false;
            IsMouthExposedEarly = false;
            UseRedPacketPoseWhenThawed = false;

            double baseIce = 1.0 - nat; // e.g. ~0.412 ice thickness on 2026-12-15
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    // Outer corners slightly thinner than core, matching real melting ice block
                    double weight = (c == 1 && r == 1) ? 1.12 : ((r == 0 && c == 1) ? 1.08 : 0.94);
                    _iceGrid[r, c].IceHealth = Math.Max(0.10, Math.Min(1.0, baseIce * weight));
                    _iceGrid[r, c].HitFlashTimer = 0.0;
                }
            }

            if (playFreezeSprayFx)
            {
                _sprayAnimTimer = 0.55;
                _shakeTimer = 0.18;
                _shakeAmp = 5.5;
                _squashX = 0.91;
                _squashY = 1.09;
                // IMMEDIATELY stop all music & singing right when freeze spray is clicked, playing ONLY the pure spray sound!
                _audibleWakeTimer = 0.0;
                Audio.FreezeSilenceAndPlaySprayOnly();

                // Blast 32 icy frost & snowflake particles across the character!
                double sx = _freezeSpraySlotRect.X + _freezeSpraySlotRect.Width * 0.5;
                double sy = _freezeSpraySlotRect.Y + 12;
                for (int i = 0; i < 32; i++)
                {
                    ThawParticle p = new ThawParticle();
                    p.Kind = ParticleKind.FrostMist;
                    p.X = sx;
                    p.Y = sy;
                    double dirX = (PetX - sx);
                    double spreadY = -180.0 + _rng.NextDouble() * 220.0;
                    p.Vx = dirX * (2.2 + _rng.NextDouble() * 1.8) + (_rng.NextDouble() - 0.5) * 90.0;
                    p.Vy = spreadY;
                    p.Size = (5.0 + _rng.NextDouble() * 9.0) * PetScale;
                    p.MaxLife = 0.45 + _rng.NextDouble() * 0.40;
                    p.Life = p.MaxLife;
                    p.Color = (i % 2 == 0) ? Color.FromRgb(185, 242, 255) : Colors.White;
                    p.Symbol = (i % 4 == 0) ? "❄" : null;
                    _particles.Add(p);
                }
            }

            if (OnStateChangedForTray != null) OnStateChangedForTray();
        }

        public void InstantDefrost100()
        {
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    _iceGrid[r, c].IceHealth = 0.0;

            Trigger100PercentBreakout();
        }

        private void Trigger100PercentBreakout()
        {
            if (IsFullyThawedOnDuty) return;

            IsFullyThawedOnDuty = true;
            IsMouthExposedEarly = false;
            HairdryerEquipped = false;
            UseRedPacketPoseWhenThawed = true; // Default 100% breakout pose = Festive Red-Envelope "恭喜你发财" greeting!

            _shakeTimer = 0.36;
            _shakeAmp = 11.5;
            _squashX = 1.22;
            _squashY = 0.84;
            _audibleWakeTimer = 22.0; // Celebrate with 22s of full supermarket loud-speaker 《恭喜发财》!

            Audio.PlayFullShatter100();
            Audio.RestartChorusFromHook();

            // Dramatic explosion of 34 crystal ice shards + 18 festive red envelopes & sugar tangerines!
            SpawnIceShards(PetX, PetBaseY - 125 * PetScale, 34, 1.45);
            SpawnFestiveBurst(PetX, PetBaseY - 140 * PetScale, 18);

            if (OnStateChangedForTray != null) OnStateChangedForTray();
        }

        private void CheckZonesAfterMelt()
        {
            if (IsFullyThawedOnDuty) return;

            double headIce = (_iceGrid[0, 0].IceHealth + _iceGrid[0, 1].IceHealth + _iceGrid[0, 2].IceHealth) / 3.0;
            double bodyLegsIce = 0.0;
            for (int r = 1; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    bodyLegsIce += _iceGrid[r, c].IceHealth;
            bodyLegsIce /= 6.0;

            double totalDefrost = ComputeCurrentEffectiveDefrost01();
            if (totalDefrost >= 0.985)
            {
                Trigger100PercentBreakout();
                return;
            }

            // 1.18万赞神评还原："反面教材，解冻要从下面解，先把头和嘴敲出来，他身子还冻着张嘴就开始唱了！！"
            if (!IsMouthExposedEarly && headIce <= 0.06 && bodyLegsIce >= 0.14)
            {
                IsMouthExposedEarly = true;
                _squashX = 1.14;
                _squashY = 0.88;
                _audibleWakeTimer = 14.0;
                Audio.PlayIceChipHit();
                Audio.PlayAndySupermarketDutyQuote();
                SpawnMusicNotes(PetX, PetBaseY - 210 * PetScale, 5);
            }
        }

        private void ChipIceAtPoint(Point pt, double power)
        {
            if (IsFullyThawedOnDuty)
            {
                // Clicking him while 100% on supermarket duty toggles megaphone <-> red-envelope greeting + spawns lucky red packets!
                UseRedPacketPoseWhenThawed = !UseRedPacketPoseWhenThawed;
                _squashX = 1.14;
                _squashY = 0.89;
                _audibleWakeTimer = 18.0;
                SpawnFestiveBurst(pt.X, pt.Y, 9);
                if (!UseRedPacketPoseWhenThawed)
                {
                    Audio.RestartChorusFromHook();
                }
                return;
            }

            // Find clicked chunk (and apply splash damage to immediate neighbors)
            int hitR = 1, hitC = 1;
            double bestDist = 1e18;
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    Rect cr = _iceGrid[r, c].LastScreenRect;
                    Point center = new Point(cr.X + cr.Width * 0.5, cr.Y + cr.Height * 0.5);
                    double d = (center - pt).LengthSquared;
                    if (cr.Contains(pt)) d *= 0.05;
                    if (d < bestDist && _iceGrid[r, c].IceHealth > 0.001)
                    {
                        bestDist = d;
                        hitR = r;
                        hitC = c;
                    }
                }
            }

            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    int manhattan = Math.Abs(r - hitR) + Math.Abs(c - hitC);
                    double dmg = (manhattan == 0) ? power : (manhattan == 1 ? power * 0.34 : 0.0);
                    if (dmg > 0 && _iceGrid[r, c].IceHealth > 0)
                    {
                        _iceGrid[r, c].IceHealth = Math.Max(0.0, _iceGrid[r, c].IceHealth - dmg);
                        _iceGrid[r, c].HitFlashTimer = 0.14;
                    }
                }
            }

            _shakeTimer = 0.12;
            _shakeAmp = 5.5;
            _squashX = 1.07;
            _squashY = 0.94;
            _audibleWakeTimer = Math.Max(_audibleWakeTimer, 5.5);

            Audio.PlayIceChipHit();
            SpawnIceShards(pt.X, pt.Y, 11, 1.0);
            CheckZonesAfterMelt();
        }

        private void ApplyHairdryerHeat(Point nozzleTarget, double dt)
        {
            if (IsFullyThawedOnDuty) return;

            bool meltedAny = false;
            double meltRate = (_leftMouseHeld ? 0.52 : 0.26) * dt;

            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    if (_iceGrid[r, c].IceHealth <= 0.0) continue;
                    Rect cr = _iceGrid[r, c].LastScreenRect;
                    Point center = new Point(cr.X + cr.Width * 0.5, cr.Y + cr.Height * 0.5);
                    double dist = (center - nozzleTarget).Length;
                    if (dist < 115.0 * PetScale)
                    {
                        double falloff = 1.0 - (dist / (115.0 * PetScale)) * 0.65;
                        _iceGrid[r, c].IceHealth = Math.Max(0.0, _iceGrid[r, c].IceHealth - meltRate * falloff);
                        meltedAny = true;
                    }
                }
            }

            if (meltedAny)
            {
                _audibleWakeTimer = Math.Max(_audibleWakeTimer, 4.5);

                // Warm orange-gold heat waves from hairdryer nozzle + dripping melted ice water droplets!
                _dripSpawnAcc += dt;
                if (_dripSpawnAcc >= 0.055)
                {
                    _dripSpawnAcc = 0.0;
                    ThawParticle hw = new ThawParticle();
                    hw.Kind = ParticleKind.HeatWave;
                    hw.X = _cursorPos.X - 24;
                    hw.Y = _cursorPos.Y - 12;
                    hw.Vx = (nozzleTarget.X - hw.X) * 3.2 + (_rng.NextDouble() - 0.5) * 45.0;
                    hw.Vy = (nozzleTarget.Y - hw.Y) * 3.2 + (_rng.NextDouble() - 0.5) * 45.0;
                    hw.Size = (5.0 + _rng.NextDouble() * 6.0) * PetScale;
                    hw.MaxLife = 0.28;
                    hw.Life = hw.MaxLife;
                    hw.Color = Color.FromRgb(255, 168, 72);
                    _particles.Add(hw);

                    ThawParticle wd = new ThawParticle();
                    wd.Kind = ParticleKind.WaterDrop;
                    wd.X = nozzleTarget.X + (_rng.NextDouble() - 0.5) * 64.0 * PetScale;
                    wd.Y = nozzleTarget.Y + (_rng.NextDouble() - 0.5) * 40.0 * PetScale;
                    wd.Vx = (_rng.NextDouble() - 0.5) * 20.0;
                    wd.Vy = 30.0 + _rng.NextDouble() * 50.0;
                    wd.Size = (3.0 + _rng.NextDouble() * 2.5) * PetScale;
                    wd.MaxLife = 0.65;
                    wd.Life = wd.MaxLife;
                    wd.Color = Color.FromRgb(150, 228, 255);
                    _particles.Add(wd);
                }

                CheckZonesAfterMelt();
            }
        }

        private void OnFrameTick(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            double dt = Math.Min(0.05, Math.Max(0.001, now - _lastTime));
            _lastTime = now;

            if (_audibleWakeTimer > 0) _audibleWakeTimer = Math.Max(0.0, _audibleWakeTimer - dt);
            if (_shakeTimer > 0) _shakeTimer = Math.Max(0.0, _shakeTimer - dt);
            if (_sprayAnimTimer > 0) _sprayAnimTimer = Math.Max(0.0, _sprayAnimTimer - dt);

            _squashX += (1.0 - _squashX) * Math.Min(1.0, dt * 15.0);
            _squashY += (1.0 - _squashY) * Math.Min(1.0, dt * 15.0);

            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    if (_iceGrid[r, c].HitFlashTimer > 0)
                        _iceGrid[r, c].HitFlashTimer = Math.Max(0.0, _iceGrid[r, c].HitFlashTimer - dt);

            // Continuous hairdryer melting when hovering near ice block
            if (HairdryerEquipped && _cursorKnown && !IsFullyThawedOnDuty)
            {
                Rect heatZone = _iceBodyRect;
                heatZone.Inflate(55 * PetScale, 45 * PetScale);
                if (heatZone.Contains(_cursorPos))
                {
                    Point targetPt = new Point(_cursorPos.X - 36 * PetScale, _cursorPos.Y - 18 * PetScale);
                    if (!_iceBodyRect.Contains(targetPt)) targetPt = _cursorPos;
                    ApplyHairdryerHeat(targetPt, dt);
                }
            }

            // Spawn floating golden musical notes when singing unmuffled (either Mouth Exposed Early or 100% Supermarket Duty!)
            double effDefrost = ComputeCurrentEffectiveDefrost01();
            bool heating = HairdryerEquipped && _cursorKnown && _iceBodyRect.Contains(_cursorPos);
            Audio.SetAcousticIceState(effDefrost, IsMouthExposedEarly, IsFullyThawedOnDuty, _audibleWakeTimer, heating);

            if (!Audio.Muted && (_audibleWakeTimer > 0.1 || Audio.AlwaysLeakMuffledHum) && (IsFullyThawedOnDuty || IsMouthExposedEarly))
            {
                _noteSpawnAcc += dt;
                if (_noteSpawnAcc >= 0.42)
                {
                    _noteSpawnAcc = 0.0;
                    SpawnMusicNotes(PetX + (_rng.NextDouble() - 0.5) * 40 * PetScale, PetBaseY - 225 * PetScale, 1);
                }
            }

            // Step physical particles (ice shards bounce on pedestal floor!)
            double floorY = PetBaseY + 2.0;
            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                ThawParticle p = _particles[i];
                p.Life -= dt;
                if (p.Life <= 0)
                {
                    _particles.RemoveAt(i);
                    continue;
                }
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.RotDeg += p.RotSpeed * dt;

                if (p.Kind == ParticleKind.IceShard || p.Kind == ParticleKind.WaterDrop || p.Kind == ParticleKind.RedEnvelope)
                {
                    p.Vy += (p.Kind == ParticleKind.RedEnvelope ? 340.0 : 720.0) * dt;
                    if (p.Y >= floorY && p.Vy > 0 && p.Kind == ParticleKind.IceShard)
                    {
                        p.Y = floorY;
                        p.Vy = -p.Vy * 0.42;
                        p.Vx *= 0.75;
                    }
                }
                else if (p.Kind == ParticleKind.MusicNote)
                {
                    p.Vx = Math.Sin(now * 5.0 + i) * 24.0;
                }
            }

            _canvas.InvalidateVisual();
        }

        private void SpawnIceShards(double x, double y, int count, double speedScale)
        {
            for (int i = 0; i < count; i++)
            {
                double a = -Math.PI * 0.92 + _rng.NextDouble() * Math.PI * 0.84;
                double spd = (100.0 + _rng.NextDouble() * 230.0) * speedScale;
                ThawParticle p = new ThawParticle();
                p.Kind = ParticleKind.IceShard;
                p.X = x + (_rng.NextDouble() - 0.5) * 22.0;
                p.Y = y + (_rng.NextDouble() - 0.5) * 22.0;
                p.Vx = Math.Cos(a) * spd + (_rng.NextDouble() - 0.5) * 90.0;
                p.Vy = Math.Sin(a) * spd - 60.0;
                p.RotDeg = _rng.NextDouble() * 360.0;
                p.RotSpeed = -420.0 + _rng.NextDouble() * 840.0;
                p.Size = (4.5 + _rng.NextDouble() * 6.5) * PetScale;
                p.MaxLife = 0.55 + _rng.NextDouble() * 0.45;
                p.Life = p.MaxLife;
                p.Color = (i % 3 == 0) ? Colors.White : Color.FromRgb(162, 234, 255);
                _particles.Add(p);
            }
        }

        private void SpawnFestiveBurst(double x, double y, int count)
        {
            string[] syms = new string[] { "🧧", "🍊", "💰", "✨" };
            for (int i = 0; i < count; i++)
            {
                double a = -Math.PI * 0.88 + _rng.NextDouble() * Math.PI * 0.76;
                double spd = 130.0 + _rng.NextDouble() * 220.0;
                ThawParticle p = new ThawParticle();
                p.Kind = ParticleKind.RedEnvelope;
                p.X = x;
                p.Y = y;
                p.Vx = Math.Cos(a) * spd + (_rng.NextDouble() - 0.5) * 110.0;
                p.Vy = Math.Sin(a) * spd - 95.0;
                p.Size = (13.0 + _rng.NextDouble() * 5.0) * PetScale;
                p.MaxLife = 1.05 + _rng.NextDouble() * 0.45;
                p.Life = p.MaxLife;
                p.Symbol = syms[i % syms.Length];
                p.Color = Color.FromRgb(255, 218, 98);
                _particles.Add(p);
            }
        }

        private void SpawnMusicNotes(double x, double y, int count)
        {
            string[] notes = new string[] { "♪", "♫", "♬" };
            for (int i = 0; i < count; i++)
            {
                ThawParticle p = new ThawParticle();
                p.Kind = ParticleKind.MusicNote;
                p.X = x + (_rng.NextDouble() - 0.5) * 26.0;
                p.Y = y;
                p.Vx = 0;
                p.Vy = -58.0 - _rng.NextDouble() * 26.0;
                p.Size = (13.5 + _rng.NextDouble() * 3.5) * PetScale;
                p.MaxLife = 1.15;
                p.Life = p.MaxLife;
                p.Symbol = notes[_rng.Next(notes.Length)];
                p.Color = Color.FromRgb(255, 216, 92);
                _particles.Add(p);
            }
        }

        // ==================== Rendering ====================

        private ImageSource SelectCurrentCharacterPose()
        {
            if (IsFullyThawedOnDuty)
            {
                return UseRedPacketPoseWhenThawed
                    ? (Sprites.PoseRedPacketGreet ?? Sprites.PoseSupermarketWork)
                    : (Sprites.PoseSupermarketWork ?? Sprites.PoseRedPacketGreet);
            }
            if (IsMouthExposedEarly)
            {
                return Sprites.PoseShiverSing ?? Sprites.PoseFrozenScroll;
            }
            return Sprites.PoseFrozenScroll;
        }

        private void RenderScene(DrawingContext dc)
        {
            double now = _clock.Elapsed.TotalSeconds;
            double sx = 0, sy = 0;
            if (_shakeTimer > 0)
            {
                sx = Math.Sin(now * 98.0) * _shakeAmp;
                sy = Math.Cos(now * 86.0) * _shakeAmp * 0.55;
            }

            double cx = PetX + sx;
            double by = PetBaseY + sy;

            // 1. Ambient Aura behind Character (Icy Glacier Blue when frozen -> Auspicious Red-Gold Glow when 100% thawed!)
            Color auraCenter = IsFullyThawedOnDuty
                ? Color.FromArgb(115, 255, 182, 58)
                : Color.FromArgb(105, 110, 212, 255);
            RadialGradientBrush aura = new RadialGradientBrush(auraCenter, Color.FromArgb(0, auraCenter.R, auraCenter.G, auraCenter.B));
            aura.Freeze();
            dc.DrawEllipse(aura, null, new Point(cx, by - 125 * PetScale), 98 * PetScale, 132 * PetScale);

            // 2. Frosted Glacier Pedestal Slab under feet
            RadialGradientBrush baseIce = new RadialGradientBrush(
                IsFullyThawedOnDuty ? Color.FromArgb(165, 212, 42, 42) : Color.FromArgb(180, 178, 236, 255),
                Color.FromArgb(0, 120, 200, 245));
            baseIce.Freeze();
            dc.DrawEllipse(baseIce, null, new Point(cx, by - 2 * PetScale), 82 * PetScale, 16 * PetScale);

            // 3. Back Layer of Crystal Ice Block (refractive icy backdrop behind character while frozen)
            double charH = 246.0 * PetScale;
            double iceW = 136.0 * PetScale;
            double iceH = 252.0 * PetScale;
            _iceBodyRect = new Rect(cx - iceW * 0.5, by - iceH + 4 * PetScale, iceW, iceH);
            dc.DrawRoundedRectangle(HitPadBrush, null, _iceBodyRect, 18, 18);

            if (!IsFullyThawedOnDuty)
            {
                double backIceAlpha = (1.0 - ComputeCurrentEffectiveDefrost01()) * 0.45 + 0.12;
                Rect backRect = _iceBodyRect;
                backRect.Inflate(4 * PetScale, 2 * PetScale);
                // If head/mouth already shattered out early, crop back ice wall down to neck level so head sticks out cleanly into open air!
                if (IsMouthExposedEarly)
                {
                    double cutTop = backRect.Height * 0.30;
                    backRect = new Rect(backRect.X, backRect.Y + cutTop, backRect.Width, backRect.Height - cutTop);
                }
                LinearGradientBrush backGlass = new LinearGradientBrush(
                    Color.FromArgb((byte)(210 * backIceAlpha), 165, 232, 255),
                    Color.FromArgb((byte)(240 * backIceAlpha), 82, 178, 232),
                    90.0);
                backGlass.Freeze();
                dc.DrawRoundedRectangle(backGlass, MakeFrozenPen(Color.FromArgb((byte)(170 * backIceAlpha), 220, 248, 255), 1.4), backRect, 16, 16);
            }

            // 4. Render Festive Character Sprite Inside / Breaking Out of the Ice!
            ImageSource charImg = SelectCurrentCharacterPose();
            if (charImg != null && charImg.Height > 0)
            {
                double aspect = charImg.Width / charImg.Height;
                double charW = charH * aspect;

                double animSwayDeg = 0.0;
                double breathY = 1.0;
                if (IsFullyThawedOnDuty)
                {
                    // Joyful festive supermarket greeting sway!
                    animSwayDeg = Math.Sin(now * 6.2) * 2.8;
                    breathY = 1.0 + Math.Abs(Math.Sin(now * 6.2)) * 0.025;
                }
                else if (IsMouthExposedEarly)
                {
                    // Shivering body + enthusiastic singing head!
                    sx += Math.Sin(now * 46.0) * 1.6;
                    breathY = 1.0 + Math.Sin(now * 8.0) * 0.015;
                }

                dc.PushTransform(new TranslateTransform(cx + sx * 0.25, by));
                if (Math.Abs(animSwayDeg) > 0.01)
                    dc.PushTransform(new RotateTransform(animSwayDeg));
                dc.PushTransform(new ScaleTransform(_squashX, _squashY * breathY));
                dc.DrawImage(charImg, new Rect(-charW * 0.5, -charH, charW, charH));
                dc.Pop();
                if (Math.Abs(animSwayDeg) > 0.01)
                    dc.Pop();
                dc.Pop();
            }

            // 5. Front Layer: 3x3 Interactive Translucent 3D Crystal Glacier Ice Armor Plates + Dynamic Cracks!
            if (!IsFullyThawedOnDuty)
            {
                DrawInteractive3DIceGrid(dc, _iceBodyRect);
            }

            // 6. Two Floating Transparent 3D Props beside the Ice Block (🔥 Red-Gold Hairdryer & ❄️ Cryo Freeze Spray — ZERO boxes, ZERO text clutter!)
            DrawFloatingProps(dc, cx, by, now);

            // 7. Compact Festive 2027 Spring Festival Live Countdown & Defrost % Pedestal Plaque
            DrawCompactCountdownPlaque(dc, cx, by + 6 * PetScale);

            // 8. Physical Flying Ice Shards, Melted Water Drops, Red Envelopes & Musical Notes
            DrawParticles(dc);

            // 9. Equipped Red-Gold Hairdryer attached to Player's Mouse Cursor
            if (HairdryerEquipped && _cursorKnown && Sprites.PropHairdryer != null)
            {
                double wobble = Math.Sin(now * 38.0) * (_leftMouseHeld ? 2.2 : 0.8);
                dc.PushTransform(new TranslateTransform(_cursorPos.X + 26, _cursorPos.Y + 18 + wobble));
                // Flip horizontally so golden nozzle points LEFT toward the ice block!
                dc.PushTransform(new ScaleTransform(-1.0, 1.0));
                dc.DrawImage(Sprites.PropHairdryer, new Rect(-34, -36, 68, 72));
                dc.Pop();
                dc.Pop();
            }
        }

        private void DrawInteractive3DIceGrid(DrawingContext dc, Rect bounds)
        {
            double cellW = bounds.Width / 3.0;
            double cellH = bounds.Height / 3.0;

            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    IceArmorChunk ck = _iceGrid[r, c];
                    Rect cr = new Rect(bounds.X + c * cellW, bounds.Y + r * cellH, cellW + 0.8, cellH + 0.8);
                    ck.LastScreenRect = cr;

                    if (ck.IceHealth <= 0.015) continue;

                    double h = ck.IceHealth; // 0 .. 1
                    // Crystal-clear enough to always recognize him & his "恭喜发財" scroll inside, while unmistakably encased in glossy glacier ice!
                    byte fillA = (byte)Math.Min(195, (int)(52 + 128 * h));
                    byte rimA = (byte)Math.Min(235, (int)(95 + 130 * h));

                    Color topIce = ck.HitFlashTimer > 0
                        ? Color.FromArgb((byte)Math.Min(230, fillA + 45), 235, 252, 255)
                        : Color.FromArgb(fillA, 172, 234, 255);
                    Color botIce = Color.FromArgb((byte)(fillA * 0.88), 96, 192, 244);

                    LinearGradientBrush glass = new LinearGradientBrush(topIce, botIce, 55.0);
                    glass.Freeze();

                    double corner = 7.0 * PetScale;
                    dc.DrawRoundedRectangle(glass, MakeFrozenPen(Color.FromArgb(rimA, 226, 250, 255), 1.15), cr, corner, corner);

                    // Diagonal glossy ice specular reflection bar
                    StreamGeometry gloss = new StreamGeometry();
                    using (StreamGeometryContext g = gloss.Open())
                    {
                        g.BeginFigure(new Point(cr.X + cr.Width * 0.14, cr.Y + 3), true, true);
                        g.LineTo(new Point(cr.X + cr.Width * 0.36, cr.Y + 3), false, false);
                        g.LineTo(new Point(cr.X + cr.Width * 0.16, cr.Y + cr.Height * 0.62), false, false);
                        g.LineTo(new Point(cr.X + 3, cr.Y + cr.Height * 0.42), false, false);
                    }
                    gloss.Freeze();
                    dc.DrawGeometry(MakeFrozenBrush(Color.FromArgb((byte)(70 + 75 * h), 255, 255, 255)), null, gloss);

                    // Progressive branching white fracture cracks as IceHealth drops below 0.78!
                    if (h < 0.78)
                    {
                        double dmgFrac = (0.78 - h) / 0.78;
                        Pen crackPen = MakeFrozenPen(Color.FromArgb((byte)Math.Min(245, 110 + 135 * dmgFrac), 245, 253, 255), 1.1 + 0.9 * dmgFrac);
                        Point mid = new Point(cr.X + cr.Width * (0.42 + (ck.CrackSeed % 3) * 0.08), cr.Y + cr.Height * 0.48);
                        double rLen = Math.Min(cr.Width, cr.Height) * (0.28 + 0.24 * dmgFrac);

                        dc.DrawLine(crackPen, mid, new Point(mid.X - rLen * 0.85, mid.Y - rLen * 0.75));
                        dc.DrawLine(crackPen, mid, new Point(mid.X + rLen * 0.90, mid.Y + rLen * 0.65));
                        if (dmgFrac > 0.32)
                        {
                            dc.DrawLine(crackPen, mid, new Point(mid.X + rLen * 0.72, mid.Y - rLen * 0.82));
                            dc.DrawLine(crackPen, mid, new Point(mid.X - rLen * 0.62, mid.Y + rLen * 0.88));
                        }
                    }
                }
            }
        }

        private void DrawFloatingProps(DrawingContext dc, double cx, double by, double now)
        {
            double sideX = cx - 104.0 * PetScale;
            if (sideX < 36.0) sideX = cx + 104.0 * PetScale;

            // 1. Floating Red-Gold Hot Hairdryer (Upper companion prop)
            if (Sprites.PropHairdryer != null)
            {
                double hw = 46.0 * PetScale;
                double hh = 52.0 * PetScale;
                double hy = by - 166.0 * PetScale + Math.Sin(now * 3.1) * 4.0 * PetScale;
                _hairdryerSlotRect = new Rect(sideX - hw * 0.5 - 6, hy - hh * 0.5 - 6, hw + 12, hh + 12);
                dc.DrawEllipse(HitPadBrush, null, new Point(sideX, hy), hw * 0.6, hh * 0.6);

                if (_hoverHairdryer && !HairdryerEquipped)
                {
                    RadialGradientBrush glow = new RadialGradientBrush(Color.FromArgb(105, 255, 148, 56), Color.FromArgb(0, 255, 148, 56));
                    glow.Freeze();
                    dc.DrawEllipse(glow, null, new Point(sideX, hy), hw * 0.82, hh * 0.82);
                }

                double op = HairdryerEquipped ? 0.26 : 1.0;
                double sc = (_hoverHairdryer && !HairdryerEquipped) ? 1.14 : 1.0;
                dc.PushOpacity(op);
                dc.PushTransform(new TranslateTransform(sideX, hy));
                dc.PushTransform(new ScaleTransform(sc, sc));
                dc.DrawImage(Sprites.PropHairdryer, new Rect(-hw * 0.5, -hh * 0.5, hw, hh));
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }

            // 2. Floating Icy-Blue Cryo Freeze Spray Can (Lower companion prop — 1 click re-freezes him instantly!)
            if (Sprites.PropFreezeSpray != null)
            {
                double sw = 26.0 * PetScale;
                double sh = 58.0 * PetScale;
                double sy = by - 86.0 * PetScale + Math.Sin(now * 3.1 + 1.4) * 4.0 * PetScale;
                _freezeSpraySlotRect = new Rect(sideX - sw * 0.5 - 10, sy - sh * 0.5 - 6, sw + 20, sh + 12);
                dc.DrawEllipse(HitPadBrush, null, new Point(sideX, sy), sw * 0.9, sh * 0.6);

                if (_hoverFreezeSpray)
                {
                    RadialGradientBrush glow = new RadialGradientBrush(Color.FromArgb(115, 118, 224, 255), Color.FromArgb(0, 118, 224, 255));
                    glow.Freeze();
                    dc.DrawEllipse(glow, null, new Point(sideX, sy), sh * 0.68, sh * 0.68);
                }

                double tiltDeg = _sprayAnimTimer > 0 ? 26.0 : 0.0;
                double sc = _hoverFreezeSpray ? 1.14 : 1.0;
                dc.PushTransform(new TranslateTransform(sideX, sy));
                dc.PushTransform(new RotateTransform(tiltDeg));
                dc.PushTransform(new ScaleTransform(sc, sc));
                dc.DrawImage(Sprites.PropFreezeSpray, new Rect(-sw * 0.5, -sh * 0.5, sw, sh));
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }
        }

        private void DrawCompactCountdownPlaque(DrawingContext dc, double cx, double topY)
        {
            double pw = 204.0 * Math.Max(0.84, Math.Min(1.18, PetScale));
            double ph = 46.0 * Math.Max(0.86, Math.Min(1.15, PetScale));
            _plaqueRect = new Rect(cx - pw * 0.5, topY, pw, ph);
            if (_plaqueRect.Left < 8) _plaqueRect.X = 8;
            if (_plaqueRect.Right > Width - 8) _plaqueRect.X = Width - 8 - pw;

            Color bgCol = IsFullyThawedOnDuty
                ? Color.FromArgb(232, 86, 14, 18)
                : Color.FromArgb(224, 12, 24, 36);
            Color bdCol = IsFullyThawedOnDuty
                ? Color.FromRgb(255, 212, 96)
                : Color.FromArgb(185, 138, 224, 255);

            dc.DrawRoundedRectangle(MakeFrozenBrush(bgCol), MakeFrozenPen(bdCol, 1.35), _plaqueRect, 12, 12);

            // Line 1: Live 2027 Spring Festival / Eve Countdown
            TimeSpan rem = GetTargetFestivalTime() - DateTime.Now;
            string festName = CountToNewYearsEve ? "2027除夕" : "2027春节";
            string line1;
            if (rem.TotalSeconds <= 0)
            {
                line1 = "🧧 2027丁未羊年 · 恭喜发财!";
            }
            else
            {
                int days = (int)Math.Floor(rem.TotalDays);
                line1 = string.Format("{0}  {1}天 {2:00}:{3:00}:{4:00}", festName, days, rem.Hours, rem.Minutes, rem.Seconds);
            }

            DrawText(dc, line1, new Point(_plaqueRect.X + 11, _plaqueRect.Y + 5), 11.2,
                IsFullyThawedOnDuty ? Color.FromRgb(255, 236, 162) : Color.FromRgb(234, 248, 255), true);

            // Tiny 1-click Mute/Unmute Speaker Icon at top-right of plaque
            _muteBtnRect = new Rect(_plaqueRect.Right - 26, _plaqueRect.Y + 3, 22, 20);
            DrawText(dc, Audio.Muted ? "🔇" : "🔊", new Point(_muteBtnRect.X + 3, _muteBtnRect.Y + 2), 10.5, Colors.White, false);

            // Line 2: Sleek Defrost Progress Bar + Concise Meme Status
            double eff = ComputeCurrentEffectiveDefrost01();
            double barX = _plaqueRect.X + 11;
            double barY = _plaqueRect.Bottom - 15;
            double barW = 74.0;
            double barH = 6.5;

            dc.DrawRoundedRectangle(MakeFrozenBrush(Color.FromArgb(140, 6, 10, 14)), null, new Rect(barX, barY, barW, barH), 3.2, 3.2);
            Color fillCol = IsFullyThawedOnDuty
                ? Color.FromRgb(255, 206, 74)
                : (IsMouthExposedEarly ? Color.FromRgb(255, 132, 74) : Color.FromRgb(92, 218, 255));
            dc.DrawRoundedRectangle(MakeFrozenBrush(fillCol), null, new Rect(barX, barY, Math.Max(4.0, barW * eff), barH), 3.2, 3.2);

            string statusTxt;
            if (IsFullyThawedOnDuty)
                statusTxt = "100% 恭喜你发财";
            else if (IsMouthExposedEarly)
                statusTxt = string.Format("{0:0}% 嘴先化开唱!", eff * 100.0);
            else
                statusTxt = string.Format("解冻 {0:0.0}%", eff * 100.0);

            DrawText(dc, statusTxt, new Point(barX + barW + 7, _plaqueRect.Bottom - 20), 10.2,
                IsFullyThawedOnDuty ? Color.FromRgb(255, 218, 118) : Color.FromRgb(166, 234, 255), true);
        }

        private void DrawParticles(DrawingContext dc)
        {
            for (int i = 0; i < _particles.Count; i++)
            {
                ThawParticle p = _particles[i];
                double alpha = Math.Max(0.0, Math.Min(1.0, (p.Life / Math.Max(0.01, p.MaxLife)) * 1.35));
                dc.PushOpacity(alpha);

                if (!string.IsNullOrEmpty(p.Symbol))
                {
                    DrawText(dc, p.Symbol, new Point(p.X - p.Size * 0.5, p.Y - p.Size * 0.5), p.Size, p.Color, true);
                }
                else if (p.Kind == ParticleKind.IceShard)
                {
                    dc.PushTransform(new TranslateTransform(p.X, p.Y));
                    dc.PushTransform(new RotateTransform(p.RotDeg));
                    StreamGeometry shard = new StreamGeometry();
                    using (StreamGeometryContext g = shard.Open())
                    {
                        g.BeginFigure(new Point(0, -p.Size), true, true);
                        g.LineTo(new Point(p.Size * 0.75, p.Size * 0.25), false, false);
                        g.LineTo(new Point(-p.Size * 0.20, p.Size * 0.90), false, false);
                        g.LineTo(new Point(-p.Size * 0.80, -p.Size * 0.15), false, false);
                    }
                    shard.Freeze();
                    dc.DrawGeometry(MakeFrozenBrush(p.Color), null, shard);
                    dc.Pop();
                    dc.Pop();
                }
                else
                {
                    dc.DrawEllipse(MakeFrozenBrush(p.Color), null, new Point(p.X, p.Y), p.Size, p.Size);
                }

                dc.Pop();
            }
        }

        private static void DrawText(DrawingContext dc, string txt, Point topLeft, double size, Color col, bool bold)
        {
            FormattedText ft = new FormattedText(
                txt,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                bold ? BoldFont : RegFont,
                size,
                MakeFrozenBrush(col),
                1.25);
            dc.DrawText(ft, topLeft);
        }

        // ==================== Mouse & Keyboard Input ====================

        private void OnLeftDown(object sender, MouseButtonEventArgs e)
        {
            Point pt = e.GetPosition(this);
            _cursorPos = pt;
            _cursorKnown = true;
            _leftMouseHeld = true;

            // 1. Mute icon on plaque
            if (_muteBtnRect.Contains(pt))
            {
                Audio.Muted = !Audio.Muted;
                if (OnStateChangedForTray != null) OnStateChangedForTray();
                e.Handled = true;
                return;
            }

            // 2. Dragging by Countdown Pedestal Plaque (or Alt+Drag anywhere)
            if (_plaqueRect.Contains(pt) || ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt && _iceBodyRect.Contains(pt)))
            {
                _isDraggingPet = true;
                _dragOffset = new Vector(PetX - pt.X, PetBaseY - pt.Y);
                CaptureMouse();
                e.Handled = true;
                return;
            }

            // 3. Floating Hairdryer Prop -> Equip / Unequip!
            if (_hairdryerSlotRect.Contains(pt))
            {
                HairdryerEquipped = !HairdryerEquipped;
                if (HairdryerEquipped) _audibleWakeTimer = Math.Max(_audibleWakeTimer, 4.5);
                if (OnStateChangedForTray != null) OnStateChangedForTray();
                e.Handled = true;
                return;
            }

            // 4. Floating Cryo Freeze Spray Can -> 1-Click Instant Re-Freeze ("还没存够钱过年，快把他冻回去！")
            if (_freezeSpraySlotRect.Contains(pt))
            {
                ResetToCalendarNaturalDefrost(true);
                e.Handled = true;
                return;
            }

            // 5. Clicking / Chipping the Ice Block (or dragging if held & moved > 12px)
            if (_iceBodyRect.Contains(pt))
            {
                if (!HairdryerEquipped)
                {
                    ChipIceAtPoint(pt, 0.13);
                    _potentialDragOnBody = true;
                    _downPt = pt;
                    _dragOffset = new Vector(PetX - pt.X, PetBaseY - pt.Y);
                    CaptureMouse();
                }
                e.Handled = true;
            }
        }

        private void OnMouseMoved(object sender, MouseEventArgs e)
        {
            Point pt = e.GetPosition(this);
            _cursorPos = pt;
            _cursorKnown = true;
            _leftMouseHeld = (e.LeftButton == MouseButtonState.Pressed);

            if (_potentialDragOnBody && !_isDraggingPet)
            {
                if (!_leftMouseHeld)
                {
                    _potentialDragOnBody = false;
                    ReleaseMouseCapture();
                }
                else if ((pt - _downPt).Length > 12.0)
                {
                    _isDraggingPet = true;
                }
            }

            if (_isDraggingPet)
            {
                if (!_leftMouseHeld)
                {
                    _isDraggingPet = false;
                    _potentialDragOnBody = false;
                    ReleaseMouseCapture();
                    return;
                }
                PetX = Math.Max(115.0, Math.Min(Width - 115.0, pt.X + _dragOffset.X));
                PetBaseY = Math.Max(220.0, Math.Min(Height - 56.0, pt.Y + _dragOffset.Y));
                return;
            }

            _hoverHairdryer = _hairdryerSlotRect.Contains(pt);
            _hoverFreezeSpray = _freezeSpraySlotRect.Contains(pt);

            if (_hoverHairdryer || _hoverFreezeSpray || _iceBodyRect.Contains(pt) || _muteBtnRect.Contains(pt))
                Cursor = Cursors.Hand;
            else if (_plaqueRect.Contains(pt))
                Cursor = Cursors.SizeAll;
            else
                Cursor = Cursors.Arrow;
        }

        private void OnLeftUp(object sender, MouseButtonEventArgs e)
        {
            _leftMouseHeld = false;
            if (_isDraggingPet || _potentialDragOnBody)
            {
                _isDraggingPet = false;
                _potentialDragOnBody = false;
                ReleaseMouseCapture();
                e.Handled = true;
            }
        }

        private void OnRightUp(object sender, MouseButtonEventArgs e)
        {
            Point pt = e.GetPosition(this);
            if (HairdryerEquipped)
            {
                HairdryerEquipped = false;
                if (OnStateChangedForTray != null) OnStateChangedForTray();
                e.Handled = true;
                return;
            }

            if (_iceBodyRect.Contains(pt) || _plaqueRect.Contains(pt) || _hairdryerSlotRect.Contains(pt) || _freezeSpraySlotRect.Contains(pt))
            {
                if (RequestContextMenuAtCursor != null) RequestContextMenuAtCursor();
                e.Handled = true;
            }
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            double delta = e.Delta > 0 ? 0.07 : -0.07;
            PetScale = Math.Max(0.55, Math.Min(1.55, PetScale + delta));
            e.Handled = true;
        }

        private void OnKeyPressed(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && HairdryerEquipped)
            {
                HairdryerEquipped = false;
                if (OnStateChangedForTray != null) OnStateChangedForTray();
                e.Handled = true;
            }
        }
    }
}
