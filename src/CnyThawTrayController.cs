using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CnyThawPet
{
    public class CnyThawTrayController : IDisposable
    {
        private NotifyIcon _tray;
        private readonly CnyThawWindow _win;
        private readonly System.Windows.Application _app;
        private Icon _icon;
        private IntPtr _hIcon = IntPtr.Zero;

        public CnyThawTrayController(CnyThawWindow win, System.Windows.Application app)
        {
            _win = win;
            _app = app;

            _icon = CreateFestiveIceTrayIcon(out _hIcon);
            _tray = new NotifyIcon();
            _tray.Icon = _icon;
            _tray.Text = "2027春节《恭喜发财》解冻倒数桌宠 (敲冰/吹风机加速解冻 · 急冻喷雾冻回去)";
            _tray.Visible = true;
            _tray.ContextMenuStrip = BuildMenu();
            _tray.DoubleClick += delegate { _win.InstantDefrost100(); };

            _win.OnStateChangedForTray = RebuildMenu;
            _win.RequestContextMenuAtCursor = ShowMenuAtCursor;
        }

        public void ShowMenuAtCursor()
        {
            RebuildMenu();
            if (_tray != null && _tray.ContextMenuStrip != null)
            {
                _tray.ContextMenuStrip.Show(Cursor.Position);
            }
        }

        private void RebuildMenu()
        {
            if (_tray == null) return;
            ContextMenuStrip old = _tray.ContextMenuStrip;
            _tray.ContextMenuStrip = BuildMenu();
            if (old != null) old.Dispose();
        }

        private ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            menu.Items.Add("🧧 一键破冰 100% (恭喜你发财!)", null, delegate
            {
                _win.InstantDefrost100();
            });

            menu.Items.Add("❄️ 极寒冰封回去 (恢复2027真实日历解冻进度)", null, delegate
            {
                _win.ResetToCalendarNaturalDefrost(true);
            });

            menu.Items.Add(_win.HairdryerEquipped ? "🔥 放下热风吹风机" : "🔥 拿起红金热风吹风机吹冰", null, delegate
            {
                _win.HairdryerEquipped = !_win.HairdryerEquipped;
                RebuildMenu();
            });

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem songMenu = new ToolStripMenuItem("🎵 切换《恭喜发财》版本 (3版)");
            AddSubRadio(songMenu, "1. 经典超市原版《恭喜发财》", _win.Audio.TrackMode == SongTrackMode.OriginalSupermarket, delegate
            {
                _win.Audio.TrackMode = SongTrackMode.OriginalSupermarket;
                _win.Audio.RestartChorusFromHook();
            });
            AddSubRadio(songMenu, "2. 现场清唱版《恭喜发财》", _win.Audio.TrackMode == SongTrackMode.LiveAcappella, delegate
            {
                _win.Audio.TrackMode = SongTrackMode.LiveAcappella;
                _win.Audio.RestartChorusFromHook();
            });
            AddSubRadio(songMenu, "3. 抖音38万赞 R&B 改编版", _win.Audio.TrackMode == SongTrackMode.ViralRnb38w, delegate
            {
                _win.Audio.TrackMode = SongTrackMode.ViralRnb38w;
                _win.Audio.RestartChorusFromHook();
            });
            menu.Items.Add(songMenu);

            ToolStripMenuItem humItem = new ToolStripMenuItem("🧊 冰封时也持续漏出微弱闷哼歌声");
            humItem.CheckOnClick = true;
            humItem.Checked = _win.Audio.AlwaysLeakMuffledHum;
            humItem.CheckedChanged += delegate { _win.Audio.AlwaysLeakMuffledHum = humItem.Checked; };
            menu.Items.Add(humItem);

            ToolStripMenuItem targetMenu = new ToolStripMenuItem("📅 切换2027倒计时节点");
            AddSubRadio(targetMenu, "2027丁未羊年春节 (2027-02-06 正月初一)", !_win.CountToNewYearsEve, delegate
            {
                _win.CountToNewYearsEve = false;
            });
            AddSubRadio(targetMenu, "2027除夕夜 (2027-02-05 腊月廿九)", _win.CountToNewYearsEve, delegate
            {
                _win.CountToNewYearsEve = true;
            });
            menu.Items.Add(targetMenu);

            ToolStripMenuItem muteItem = new ToolStripMenuItem("🔇 静音模式");
            muteItem.CheckOnClick = true;
            muteItem.Checked = _win.Audio.Muted;
            muteItem.CheckedChanged += delegate { _win.Audio.Muted = muteItem.Checked; };
            menu.Items.Add(muteItem);

            menu.Items.Add("📍 重置桌宠位置", null, delegate
            {
                System.Windows.Rect work = System.Windows.SystemParameters.WorkArea;
                _win.PetX = Math.Max(220.0, work.Right - 230.0);
                _win.PetBaseY = work.Bottom - 68.0;
                _win.PetScale = 0.88;
            });

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出解冻桌宠", null, delegate
            {
                _win.Audio.Dispose();
                _win.Close();
                _app.Shutdown();
            });

            return menu;
        }

        private static void AddSubRadio(ToolStripMenuItem parent, string text, bool isChecked, Action onClick)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text);
            item.Checked = isChecked;
            item.Click += delegate { onClick(); };
            parent.DropDownItems.Add(item);
        }

        private static Icon CreateFestiveIceTrayIcon(out IntPtr outHandle)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                // Ice cube outer rounded box
                using (Brush ice = new SolidBrush(Color.FromArgb(120, 212, 250)))
                    g.FillRectangle(ice, 3, 3, 26, 26);
                // Festive crimson Tang-suit core inside ice cube!
                using (Brush redCore = new SolidBrush(Color.FromArgb(216, 36, 44)))
                    g.FillEllipse(redCore, 8, 8, 16, 18);
                using (Brush gold = new SolidBrush(Color.FromArgb(255, 214, 82)))
                    g.FillRectangle(gold, 13, 12, 6, 9);
                outHandle = bmp.GetHicon();
                return Icon.FromHandle(outHandle);
            }
        }

        public void Dispose()
        {
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
            if (_icon != null)
            {
                _icon.Dispose();
                _icon = null;
            }
            if (_hIcon != IntPtr.Zero)
            {
                Win32Helper.DestroyIcon(_hIcon);
                _hIcon = IntPtr.Zero;
            }
        }
    }
}
