// 打鍵音: キーを打つたび、マウスを押すたびに短いクリック音を鳴らす常駐アプリ。
// 打ったキーは音の種類を選ぶのにだけ使い、保存も送信もしない。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("打鍵音")]
[assembly: AssemblyProduct("打鍵音")]
[assembly: AssemblyDescription("キーを打つたびにクリック音を鳴らす")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace KeyClick
{
    static class Program
    {
        public const string Title = "打鍵音";

        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "Local\\KeyClickApp", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
            }
        }
    }

    // ---------------------------------------------------------------- 設定
    class Settings
    {
        public volatile bool Enabled = true;
        public volatile bool ImeOnly = false;
        public volatile bool Mouse = true;
        public volatile int Volume = 40;
        public volatile string Sound = "";

        static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyClick"); } }
        static string File_ { get { return Path.Combine(Dir, "settings.txt"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (var line in File.ReadAllLines(File_, Encoding.UTF8))
                {
                    int i = line.IndexOf('='); if (i < 0) continue;
                    string k = line.Substring(0, i), v = line.Substring(i + 1);
                    int n;
                    if (k == "enabled") s.Enabled = v == "1";
                    else if (k == "imeOnly") s.ImeOnly = v == "1";
                    else if (k == "mouse") s.Mouse = v == "1";
                    else if (k == "volume" && int.TryParse(v, out n)) s.Volume = Math.Max(5, Math.Min(100, n));
                    else if (k == "sound") s.Sound = v;
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(File_, new[] { "enabled=" + (Enabled ? 1 : 0), "imeOnly=" + (ImeOnly ? 1 : 0), "mouse=" + (Mouse ? 1 : 0), "volume=" + Volume, "sound=" + Sound }, new UTF8Encoding(false));
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- 日本語入力がオンか
    static class Ime
    {
        [StructLayout(LayoutKind.Sequential)]
        struct GuiInfo { public int Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public int L, T, R, B; }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
        [DllImport("imm32.dll")] static extern IntPtr ImmGetDefaultIMEWnd(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);

        public static bool IsOn()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return false;
            var g = new GuiInfo(); g.Size = Marshal.SizeOf(typeof(GuiInfo));
            if (GetGUIThreadInfo(GetWindowThreadProcessId(h, IntPtr.Zero), ref g) && g.Focus != IntPtr.Zero) h = g.Focus;
            return Query(h) == 1;
        }

        // 1 = オン、0 = オフ、-1 = 読み取れない
        public static int Query(IntPtr h)
        {
            IntPtr ime = ImmGetDefaultIMEWnd(h), r;
            if (ime == IntPtr.Zero) return -1;
            if (SendMessageTimeout(ime, 0x283, (IntPtr)5, IntPtr.Zero, 2, 100, out r) == IntPtr.Zero) return -1;   // WM_IME_CONTROL / IMC_GETOPENSTATUS
            return r != IntPtr.Zero ? 1 : 0;
        }
    }

    // ---------------------------------------------------------------- 全画面のアプリ (ゲームなど) では鳴らさない
    static class Screen_
    {
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);

        public static bool IsFull() { return IsFull(GetForegroundWindow()); }

        public static bool IsFull(IntPtr h)
        {
            Rect r;
            if (h == IntPtr.Zero || (GetWindowLong(h, -16) & 0x01000000) != 0 || !GetWindowRect(h, out r)) return false;   // 最大化は全画面に数えない
            var c = new StringBuilder(64); GetClassName(h, c, 64);
            string n = c.ToString();
            if (n == "Progman" || n == "WorkerW" || n == "Windows.UI.Core.CoreWindow" || n == "XamlExplorerHostIslandWindow") return false;   // デスクトップ・スタート・検索
            var b = Screen.FromHandle(h).Bounds;
            return r.L <= b.Left && r.T <= b.Top && r.R >= b.Right && r.B >= b.Bottom;
        }
    }

    // ---------------------------------------------------------------- 音
    class Clip
    {
        public int Rate, Channels;
        public short[] Data;

        // iPhone の打鍵音を測った高さと長さに合わせて合成した音。順に 文字・削除・空白や改行・マウスの左・マウスの右や中
        public static Clip[] BuiltIn()
        {
            return new[] {
                Tap(1798.1, 0.00010, 0.0016065, 1.3224, 2047.9, 0.064364, 4.8293, 6.3),
                Tap(717.2, 0.00012436, 0.0037746, 2.6603, 946.3, 0.47242, 4.3768, 6.3),
                Tap(1301.2, 0.00018544, 0.0017121, 0.99942, 1502.1, 0.32367, 2.3617, 0),
                Tap(1530, 0.00010, 0.0018, 1.3224, 1740, 0.064364, 4.8293, 6.3),
                Tap(1130, 0.00010, 0.0022, 1.3224, 1290, 0.064364, 4.8293, 6.3) };
        }

        static Clip Tap(double f1, double attack, double decay, double shape, double f2, double a2, double p1, double p2)
        {
            var x = new double[48000 * 30 / 1000]; double peak = 0;   // 音は 5 ミリ秒ほど、残りは無音
            for (int i = 0; i < 576; i++)
            {
                double t = i / 48000.0;
                x[i] = Math.Min(1, t / attack) * Math.Exp(-Math.Pow(t / decay, shape))
                     * (Math.Sin(2 * Math.PI * f1 * t + p1) + a2 * Math.Sin(2 * Math.PI * f2 * t + p2));
                peak = Math.Max(peak, Math.Abs(x[i]));
            }
            return new Clip { Rate = 48000, Channels = 1, Data = x.Select(v => (short)(v / peak * 30000)).ToArray() };
        }

        public static Clip FromWav(string path)
        {
            if (new FileInfo(path).Length > 20000000) throw new InvalidDataException("ファイルが大きすぎます");
            byte[] b = File.ReadAllBytes(path);
            if (b.Length < 44 || Encoding.ASCII.GetString(b, 0, 4) != "RIFF" || Encoding.ASCII.GetString(b, 8, 4) != "WAVE") throw new InvalidDataException("WAV ファイルではありません");
            int fmt = 0, ch = 0, rate = 0, bits = 0;
            for (int p = 12; p + 8 <= b.Length; )
            {
                string id = Encoding.ASCII.GetString(b, p, 4); long size = BitConverter.ToUInt32(b, p + 4); int at = p + 8;
                if (id == "fmt " && size >= 16 && at + 16 <= b.Length)
                {
                    fmt = BitConverter.ToUInt16(b, at); ch = BitConverter.ToUInt16(b, at + 2); rate = BitConverter.ToInt32(b, at + 4); bits = BitConverter.ToUInt16(b, at + 14);
                    if (fmt == 0xFFFE && size >= 26 && at + 26 <= b.Length) fmt = BitConverter.ToUInt16(b, at + 24);
                }
                else if (id == "data")
                {
                    int w = bits / 8;
                    bool ok = (fmt == 1 && (bits == 8 || bits == 16 || bits == 24 || bits == 32)) || (fmt == 3 && bits == 32);
                    if (!ok || ch < 1 || ch > 2 || rate < 8000 || rate > 192000) throw new InvalidDataException("この形式の WAV は使えません");
                    long n = Math.Min(size, b.Length - at) / w;
                    n = Math.Min(n, (long)rate * ch * 2);   // 長い音は 2 秒まで
                    n -= n % ch;
                    if (n <= 0) throw new InvalidDataException("音が入っていません");
                    var d = new short[n];
                    for (int i = 0; i < n; i++)
                    {
                        int o = at + i * w;
                        if (fmt == 3) d[i] = (short)(Math.Max(-1f, Math.Min(1f, BitConverter.ToSingle(b, o))) * 32767);
                        else if (w == 1) d[i] = (short)((b[o] - 128) << 8);
                        else d[i] = (short)(b[o + w - 2] | (b[o + w - 1] << 8));
                    }
                    return new Clip { Rate = rate, Channels = ch, Data = d };
                }
                long next = at + size + (size & 1);
                if (next > b.Length) break;
                p = (int)next;
            }
            throw new InvalidDataException("音が入っていません");
        }
    }

    // 1 つの出力口。重なって鳴らせるように何本か持つ
    class Voice
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct Fmt { public ushort Tag, Ch; public uint Rate, Bytes; public ushort Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct Hdr { public IntPtr Data; public uint Len, Rec; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Res; }
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, uint dev, ref Fmt f, IntPtr cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);

        static readonly int HdrSize = Marshal.SizeOf(typeof(Hdr));
        static readonly int FlagsAt = (int)Marshal.OffsetOf(typeof(Hdr), "Flags");
        IntPtr dev, hdr, buf;
        bool prepared;
        public long Started;

        public bool Open(int rate, int ch)
        {
            var f = new Fmt { Tag = 1, Ch = (ushort)ch, Rate = (uint)rate, Bits = 16, Align = (ushort)(ch * 2), Bytes = (uint)(rate * ch * 2) };
            return waveOutOpen(out dev, 0xFFFFFFFF, ref f, IntPtr.Zero, IntPtr.Zero, 0) == 0;
        }

        public bool Busy { get { return prepared && (Marshal.ReadInt32(hdr, FlagsAt) & 1) == 0; } }

        public bool Play(short[] d)
        {
            Release();
            buf = Marshal.AllocHGlobal(d.Length * 2); Marshal.Copy(d, 0, buf, d.Length);
            hdr = Marshal.AllocHGlobal(HdrSize);
            Marshal.StructureToPtr(new Hdr { Data = buf, Len = (uint)(d.Length * 2) }, hdr, false);
            if (waveOutPrepareHeader(dev, hdr, HdrSize) != 0) { Free(); return false; }
            prepared = true;
            Started = Stopwatch.GetTimestamp();
            return waveOutWrite(dev, hdr, HdrSize) == 0;
        }

        void Release()
        {
            if (prepared) { if (Busy) waveOutReset(dev); waveOutUnprepareHeader(dev, hdr, HdrSize); prepared = false; }
            Free();
        }

        void Free()
        {
            if (hdr != IntPtr.Zero) Marshal.FreeHGlobal(hdr);
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            hdr = buf = IntPtr.Zero;
        }

        public void Close() { waveOutReset(dev); Release(); waveOutClose(dev); }
    }

    class Player
    {
        readonly Settings s;
        readonly BlockingCollection<int> q = new BlockingCollection<int>(32);   // 中身は合図だけ (0〜4 = 音の種類、8 = 試し鳴らし、9 = 音の作り直し)
        readonly List<Voice> voices = new List<Voice>();
        Clip[] clips = Clip.BuiltIn();
        public int Played;

        public Player(Settings st)
        {
            s = st;
            new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        }

        public void Post(int what) { q.TryAdd(what); }

        void Loop()
        {
            LoadClips();
            while (true)
            {
                int what;
                // しばらく打たなければ出力口を閉じる (開けたままだと PC がスリープしないことがあるため)
                if (!q.TryTake(out what, 15000)) { CloseAll(); continue; }
                try
                {
                    if (what == 9) { CloseAll(); LoadClips(); continue; }
                    if (what != 8 && (!s.Enabled || Screen_.IsFull() || (s.ImeOnly && what < 3 && !Ime.IsOn()))) continue;
                    int kind = what == 8 ? 0 : what;
                    if (!PlayOne(kind)) { CloseAll(); PlayOne(kind); }   // 出力先が変わったときは開き直す
                }
                catch { CloseAll(); }
            }
        }

        void LoadClips()
        {
            string p = s.Sound;
            if (p != "") { try { clips = new[] { Clip.FromWav(p) }; return; } catch { } }
            clips = Clip.BuiltIn();
        }

        bool PlayOne(int kind)
        {
            var c = clips[kind % clips.Length];
            double v = s.Volume / 100.0;
            var d = new short[c.Data.Length];
            for (int i = 0; i < d.Length; i++) d[i] = (short)(c.Data[i] * v);

            var voice = voices.FirstOrDefault(x => !x.Busy);
            if (voice == null)
            {
                if (voices.Count < 6)
                {
                    voice = new Voice();
                    if (!voice.Open(c.Rate, c.Channels)) return false;
                    voices.Add(voice);
                }
                else voice = voices.OrderBy(x => x.Started).First();
            }
            if (!voice.Play(d)) return false;
            Interlocked.Increment(ref Played);
            return true;
        }

        void CloseAll() { foreach (var v in voices) v.Close(); voices.Clear(); }
    }

    // ---------------------------------------------------------------- キーの知らせを受け取る窓
    class KeyWindow : NativeWindow
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Dev { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(Dev[] d, uint n, uint size);
        [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint cmd, byte[] data, ref uint size, uint headerSize);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        readonly Player player;
        readonly byte[] raw = new byte[256];

        public KeyWindow(Player p)
        {
            player = p;
            CreateHandle(new CreateParams { Caption = "KeyClickWindow" });
            Register(6, true);
        }

        // 6 = キーボード、2 = マウス。裏にいても受け取る (0x100)、やめる (1)
        void Register(ushort usage, bool on)
        {
            var d = new[] { new Dev { Page = 1, Usage = usage, Flags = on ? 0x100u : 1u, Target = on ? Handle : IntPtr.Zero } };
            if (!RegisterRawInputDevices(d, 1, (uint)Marshal.SizeOf(typeof(Dev))) && on) throw new System.ComponentModel.Win32Exception();
        }

        // マウスは動かすだけで大量に知らせが来るので、使わないときは受け取らない
        bool mouse;
        public void SetMouse(bool on) { if (on != mouse) { mouse = on; Register(2, on); } }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00FF) OnInput(m.LParam);
            else if (m.Msg == 0x8001) { m.Result = (IntPtr)player.Played; return; }   // 動作確認用: 鳴らした回数
            base.WndProc(ref m);
        }

        void OnInput(IntPtr h)
        {
            uint head = (uint)(8 + IntPtr.Size * 2), size = (uint)raw.Length;
            uint n = GetRawInputData(h, 0x10000003, raw, ref size, head);
            if (n == 0xFFFFFFFF || n < head + 8) return;
            int type = raw[0];
            if (type == 0)
            {
                int b = raw[head + 4] | (raw[head + 5] << 8);
                if ((b & 1) != 0) player.Post(3); else if ((b & 0x154) != 0) player.Post(4);   // 左を押した、右・中・横を押した
                return;
            }
            if (type != 1) return;
            int flags = BitConverter.ToUInt16(raw, (int)head + 2), vk = BitConverter.ToUInt16(raw, (int)head + 6);
            if (vk <= 0 || vk >= 255) return;
            if ((flags & 1) != 0) return;   // 離したとき。押しっぱなしの間は何度も届くので、その数だけ鳴る

            if ((vk >= 0x10 && vk <= 0x12) || vk == 0x14 || vk == 0x5B || vk == 0x5C || (vk >= 0xA0 && vk <= 0xA5)) return;   // Shift・Ctrl・Alt・CapsLock・Win だけ
            if (Held(0x11) || Held(0x12) || Held(0x5B) || Held(0x5C)) return;   // Ctrl+C などの操作
            player.Post(vk == 0x08 || vk == 0x2E ? 1 : vk == 0x20 || vk == 0x0D || vk == 0x09 ? 2 : 0);   // 種類だけを渡す
        }

        static bool Held(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
    }

    // ---------------------------------------------------------------- 画面右下のアイコン
    class TrayApp : ApplicationContext
    {
        readonly Settings s = Settings.Load();
        readonly Player player;
        readonly KeyWindow win;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly Icon icoOn = Draw(Color.FromArgb(33, 118, 210)), icoOff = Draw(Color.FromArgb(140, 140, 140));
        readonly ToolStripMenuItem miOn, miIme, miMouse, miVol, miDefault;

        public TrayApp()
        {
            player = new Player(s);
            win = new KeyWindow(player);
            var menu = new ContextMenuStrip();
            miOn = new ToolStripMenuItem("音を鳴らす", null, (a, b) => Toggle());
            miIme = new ToolStripMenuItem("日本語入力がオンのときだけ", null, (a, b) => { s.ImeOnly = !s.ImeOnly; Changed(); });
            miMouse = new ToolStripMenuItem("マウスのクリックでも鳴らす", null, (a, b) => { s.Mouse = !s.Mouse; Changed(); });
            miVol = new ToolStripMenuItem("音量");
            foreach (int v in new[] { 10, 20, 40, 60, 80, 100 })
            {
                int vol = v;
                miVol.DropDownItems.Add(new ToolStripMenuItem(v + "%", null, (a, b) => { s.Volume = vol; Changed(); player.Post(8); }) { Tag = v });
            }
            miDefault = new ToolStripMenuItem("最初の音に戻す", null, (a, b) => { s.Sound = ""; Changed(); player.Post(9); player.Post(8); });
            menu.Items.AddRange(new ToolStripItem[] {
                miOn, miIme, miMouse, new ToolStripSeparator(), miVol,
                new ToolStripMenuItem("音のファイルを選ぶ", null, (a, b) => PickSound()), miDefault,
                new ToolStripSeparator(), new ToolStripMenuItem("終了", null, (a, b) => { tray.Visible = false; ExitThread(); }) });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (a, b) => Toggle();
            Refresh_();
            tray.Visible = true;
        }

        void Toggle() { s.Enabled = !s.Enabled; Changed(); if (s.Enabled) player.Post(8); }
        void Changed() { s.Save(); Refresh_(); }

        void Refresh_()
        {
            miOn.Checked = s.Enabled; miIme.Checked = s.ImeOnly; miMouse.Checked = s.Mouse; win.SetMouse(s.Enabled && s.Mouse); miDefault.Enabled = s.Sound != "";
            foreach (ToolStripMenuItem i in miVol.DropDownItems) i.Checked = (int)i.Tag == s.Volume;
            tray.Icon = s.Enabled ? icoOn : icoOff;
            tray.Text = Program.Title + (s.Enabled ? "" : "（オフ）");
        }

        void PickSound()
        {
            using (var d = new OpenFileDialog { Filter = "WAV ファイル|*.wav", Title = Program.Title })
            {
                if (d.ShowDialog() != DialogResult.OK) return;
                try { Clip.FromWav(d.FileName); }
                catch (Exception e) { MessageBox.Show(e.Message, Program.Title); return; }
                s.Sound = d.FileName; Changed(); player.Post(9); player.Post(8);
            }
        }

        static Icon Draw(Color c)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                using (var b = new SolidBrush(c))
                using (var p = new GraphicsPath())
                using (var f = new Font("Yu Gothic UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    p.AddArc(2, 2, 10, 10, 180, 90); p.AddArc(20, 2, 10, 10, 270, 90); p.AddArc(20, 20, 10, 10, 0, 90); p.AddArc(2, 20, 10, 10, 90, 90); p.CloseFigure();
                    g.FillPath(b, p);
                    g.DrawString("あ", f, Brushes.White, new RectangleF(0, 0, 32, 33), sf);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }
}
