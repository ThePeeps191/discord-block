// Discord Block: a countdown window that closes the Discord app until the timer ends.
// Built with the C# 5 compiler that ships with Windows (see install.ps1), so no newer syntax here.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

[assembly: AssemblyTitle("Discord Block")]
[assembly: AssemblyProduct("Discord Block")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace DiscordBlock
{
    static class App
    {
#if TEST
        // Test build: separate names and a stand-in target, so tests never touch the real Discord.
        public const string Id = "DiscordBlockTest";
        public static readonly string[] Targets = { "DiscordBlockDummy" };
        public static readonly string DataDir = Application.StartupPath;
#else
        public const string Id = "DiscordBlock";
        public static readonly string[] Targets = { "Discord", "DiscordCanary", "DiscordPTB", "DiscordDevelopment" };
        public static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscordBlock");
#endif
        public const int MaxMinutes = 24 * 60;
        public const string MainMutex = @"Local\" + Id + ".Main";
        public const string GuardMutex = @"Local\" + Id + ".Guard";
        public const string ShowEvent = @"Local\" + Id + ".Show";

        public static string MainExe { get { return Path.Combine(Application.StartupPath, "DiscordBlock.exe"); } }
        public static string GuardExe { get { return Path.Combine(Application.StartupPath, "DiscordBlockGuard.exe"); } }

        [STAThread]
        static void Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "";
            Directory.CreateDirectory(DataDir);

            // Helpers are started through a short-lived middle process so that they are not
            // children of each other, and ending one process tree does not take both down.
            if (mode == "--spawn") { Run(Application.ExecutablePath, "--guard"); return; }
            if (mode == "--relaunch") { Run(Application.ExecutablePath, "--resume"); return; }
            if (mode == "--guard") { Guard(); return; }

            bool first;
            using (Mutex mutex = new Mutex(true, MainMutex, out first))
            {
                if (!first)
                {
                    if (mode != "--resume") SignalRunningWindow();
                    return;
                }

                Session session = Session.Load();
                if (mode == "--resume" && session == null)
                {
                    Autostart(false);
                    return;
                }

                // Without its own taskbar identity, a window opened from a shortcut shows the
                // shortcut's fixed icon instead of the hours-left number.
                Native.SetCurrentProcessExplicitAppUserModelID(Id + ".Window");
                Native.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(session));
            }
        }

        // Second process that brings the countdown back if it is ended early.
        static void Guard()
        {
            bool first;
            using (Mutex mutex = new Mutex(true, GuardMutex, out first))
            {
                if (!first) return;
                while (File.Exists(Session.FilePath))
                {
                    if (!MutexExists(MainMutex) && !Native.ShuttingDown)
                    {
                        Run(MainExe, "--relaunch");
                        Thread.Sleep(2000);
                    }
                    Thread.Sleep(250);
                }
            }
        }

        public static bool MutexExists(string name)
        {
            Mutex m;
            if (!Mutex.TryOpenExisting(name, out m)) return false;
            m.Dispose();
            return true;
        }

        public static void Run(string exe, string arguments)
        {
            try { Process.Start(exe, arguments); }
            catch (Exception ex) { Debug.WriteLine(ex.Message); }
        }

        static void SignalRunningWindow()
        {
            EventWaitHandle show;
            if (EventWaitHandle.TryOpenExisting(ShowEvent, out show))
                using (show) show.Set();
        }

        // While a session is running, restart it at sign-in so a reboot does not end it.
        public static void Autostart(bool on)
        {
            try
            {
                using (RegistryKey run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (on) run.SetValue(Id, "\"" + MainExe + "\" --resume");
                    else run.DeleteValue(Id, false);
                }
            }
            catch (Exception ex) { Debug.WriteLine(ex.Message); }
        }
    }

    // The running countdown, saved to disk so it survives a crash or reboot.
    // Within one boot it counts with the system uptime clock, so changing the PC's time does nothing.
    sealed class Session
    {
        public static readonly string FilePath = Path.Combine(App.DataDir, "session.txt");

        public long DurationMs;
        long remainingAtAnchor;
        ulong anchorTick;

        public long RemainingMs
        {
            get { return Math.Max(0, remainingAtAnchor - (long)(Native.GetTickCount64() - anchorTick)); }
        }

        public static Session Start(long durationMs)
        {
            Session s = new Session();
            s.DurationMs = durationMs;
            s.remainingAtAnchor = durationMs;
            s.anchorTick = Native.GetTickCount64();
            s.Save();
            return s;
        }

        public static Session Load()
        {
            if (!File.Exists(FilePath)) return null;
            try
            {
                string[] p = File.ReadAllText(FilePath).Split(' ');
                long duration = long.Parse(p[0], CultureInfo.InvariantCulture);
                long remaining = long.Parse(p[1], CultureInfo.InvariantCulture);
                ulong tick = ulong.Parse(p[2], CultureInfo.InvariantCulture);
                long utc = long.Parse(p[3], CultureInfo.InvariantCulture);
                int boot = int.Parse(p[4], CultureInfo.InvariantCulture);
                if (duration <= 0 || duration > App.MaxMinutes * 60000L) throw new InvalidDataException();

                ulong now = Native.GetTickCount64();
                bool sameBoot = boot >= 0 && boot == BootId() && now >= tick;
                long elapsed = sameBoot
                    ? (long)(now - tick)
                    : Math.Max(0, (DateTime.UtcNow.Ticks - utc) / TimeSpan.TicksPerMillisecond);

                Session s = new Session();
                s.DurationMs = duration;
                s.remainingAtAnchor = Math.Max(0, Math.Min(duration, remaining - elapsed));
                s.anchorTick = now;
                s.Save();
                return s;
            }
            catch (Exception)
            {
                Delete();
                return null;
            }
        }

        public void Save()
        {
            try
            {
                string text = string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3} {4}",
                    DurationMs, RemainingMs, Native.GetTickCount64(), DateTime.UtcNow.Ticks, BootId());
                string temp = FilePath + ".tmp";
                File.WriteAllText(temp, text);
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                else File.Move(temp, FilePath);
            }
            catch (IOException ex) { Debug.WriteLine(ex.Message); }
        }

        public static void Delete()
        {
            try { File.Delete(FilePath); }
            catch (IOException ex) { Debug.WriteLine(ex.Message); }
        }

        static int BootId()
        {
            object value = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters",
                "BootId", -1);
            return value is int ? (int)value : -1;
        }
    }

    static class Blocker
    {
        public static int KillAll()
        {
            int killed = 0;
            foreach (string name in App.Targets)
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try { p.Kill(); killed++; }
                    catch (Exception ex) { Debug.WriteLine(ex.Message); } // already exiting, or not ours to end
                    finally { p.Dispose(); }
                }
            }
            return killed;
        }

        public static bool AnyRunning()
        {
            foreach (string name in App.Targets)
                if (Process.GetProcessesByName(name).Length > 0) return true;
            return false;
        }
    }

    static class Ui
    {
        public static readonly Color Back = Color.FromArgb(30, 31, 34);
        public static readonly Color Field = Color.FromArgb(49, 51, 56);
        public static readonly Color Text = Color.FromArgb(242, 243, 245);
        public static readonly Color Muted = Color.FromArgb(160, 164, 172);
        public static readonly Color Accent = Color.FromArgb(88, 101, 242);
        public static readonly Color Busy = Color.FromArgb(200, 50, 60);
        public static readonly Color Good = Color.FromArgb(35, 134, 84);

        public static float Scale = 1f;

        public static int Px(int value) { return (int)Math.Round(value * Scale); }

        public static Label Label(Control parent, string text, float size, FontStyle style, Color color,
                                  int x, int y, int w, int h, ContentAlignment align)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Segoe UI", size, style);
            l.ForeColor = color;
            l.TextAlign = align;
            l.SetBounds(Px(x), Px(y), Px(w), Px(h));
            parent.Controls.Add(l);
            return l;
        }

        public static Button Button(Control parent, string text, Color back, int x, int y, int w, int h)
        {
            Button b = new Button();
            b.Text = text;
            b.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = back;
            b.ForeColor = Text;
            b.Cursor = Cursors.Hand;
            b.SetBounds(Px(x), Px(y), Px(w), Px(h));
            parent.Controls.Add(b);
            return b;
        }

        public static string Duration(long ms)
        {
            long minutes = (long)Math.Round(ms / 60000.0);
            long h = minutes / 60, m = minutes % 60;
            if (h == 0) return m + " min";
            return m == 0 ? h + "h" : h + "h " + m + "m";
        }

        public static string Clock(long ms)
        {
            TimeSpan t = TimeSpan.FromSeconds(Math.Ceiling(ms / 1000.0));
            return t.TotalHours >= 1
                ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                : string.Format("{0:00}:{1:00}", t.Minutes, t.Seconds);
        }

        public static string EndsAt(long ms)
        {
            DateTime end = DateTime.Now.AddMilliseconds(ms);
            string day = end.Date == DateTime.Today ? "" : " tomorrow";
            return "Ends at " + end.ToShortTimeString() + day;
        }

        // A square icon filled with a short piece of text, as large as it will fit.
        public static IntPtr TextIcon(string text, Color back)
        {
            int size = Math.Max(32, SystemInformation.IconSize.Width);
            using (Bitmap bitmap = new Bitmap(size, size))
            using (Graphics g = Graphics.FromImage(bitmap))
            using (GraphicsPath path = new GraphicsPath())
            using (GraphicsPath box = new GraphicsPath())
            using (SolidBrush fill = new SolidBrush(back))
            using (FontFamily family = new FontFamily("Segoe UI"))
            using (Matrix matrix = new Matrix())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float r = size * 0.3f;
                box.AddArc(0, 0, r, r, 180, 90);
                box.AddArc(size - r - 1, 0, r, r, 270, 90);
                box.AddArc(size - r - 1, size - r - 1, r, r, 0, 90);
                box.AddArc(0, size - r - 1, r, r, 90, 90);
                box.CloseFigure();
                g.FillPath(fill, box);

                path.AddString(text, family, (int)FontStyle.Bold, 100f, Point.Empty, StringFormat.GenericTypographic);
                RectangleF b = path.GetBounds();
                float sx = Math.Min(size * 0.92f / b.Width, size * 0.8f / b.Height);
                float sy = Math.Min(size * 0.8f / b.Height, sx * 1.6f); // stretch a little taller for legibility
                matrix.Translate(size / 2f, size / 2f);
                matrix.Scale(sx, sy);
                matrix.Translate(-(b.X + b.Width / 2f), -(b.Y + b.Height / 2f));
                path.Transform(matrix);
                g.FillPath(Brushes.White, path);
                return bitmap.GetHicon();
            }
        }
    }

    sealed class MainForm : Form
    {
        readonly Panel setupPanel = new Panel();
        readonly Panel runPanel = new Panel();
        readonly Panel donePanel = new Panel();

        TextBox amount;
        RadioButton minutesChoice, hoursChoice;
        Label preview, clock, endsAt, attemptsLabel, doneSummary;
        Panel barTrack, barFill;

        readonly Timer timer = new Timer();
        Session session;
        BlockedPopup popup;
        NotifyIcon tray;
        EventWaitHandle showSignal;
        IntPtr iconHandle;
        string iconKey = "";
        int attempts;
        ulong lastKillTick, startedTick, guardStartedTick;

        public MainForm(Session existing)
        {
            using (Graphics g = CreateGraphics()) Ui.Scale = g.DpiX / 96f;

            Text = "Discord Block";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ui.Px(340), Ui.Px(260));
            BackColor = Ui.Back;
            ForeColor = Ui.Text;

            foreach (Panel p in new[] { setupPanel, runPanel, donePanel })
            {
                p.Dock = DockStyle.Fill;
                p.Visible = false;
                Controls.Add(p);
            }
            BuildSetup();
            BuildRun();
            BuildDone();

            timer.Interval = 400;
            timer.Tick += delegate { Tick(); };
            session = existing;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.DarkTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, App.ShowEvent);
            ThreadPool.RegisterWaitForSingleObject(showSignal,
                delegate { BeginInvoke(new MethodInvoker(BringUp)); }, null, -1, false);

            if (session != null) BeginSession(session);
            else ShowSetup();
        }

        // ---------- setup ----------

        void BuildSetup()
        {
            Ui.Label(setupPanel, "Block Discord for", 14f, FontStyle.Bold, Ui.Text, 20, 14, 300, 30, ContentAlignment.MiddleLeft);

            amount = new TextBox();
            amount.Name = "amount";
            amount.Font = new Font("Segoe UI", 20f);
            amount.BackColor = Ui.Field;
            amount.ForeColor = Ui.Text;
            amount.BorderStyle = BorderStyle.FixedSingle;
            amount.TextAlign = HorizontalAlignment.Center;
            amount.MaxLength = 7;
            amount.Text = "25";
            amount.SetBounds(Ui.Px(20), Ui.Px(54), Ui.Px(150), Ui.Px(44));
            amount.TextChanged += delegate { UpdatePreview(); };
            amount.KeyPress += delegate(object sender, KeyPressEventArgs e)
            {
                char c = e.KeyChar; // digits, a decimal point and editing keys only
                e.Handled = !(char.IsControl(c) || char.IsDigit(c) || c == '.' || c == ',');
            };
            setupPanel.Controls.Add(amount);

            minutesChoice = Choice("minutes", 52);
            hoursChoice = Choice("hours", 78);
            minutesChoice.Checked = true;

            Preset("25 min", "25", false, 20);
            Preset("45 min", "45", false, 96);
            Preset("1 hour", "1", true, 172);
            Preset("2 hours", "2", true, 248);

            preview = Ui.Label(setupPanel, "", 9.5f, FontStyle.Regular, Ui.Muted, 20, 158, 300, 24, ContentAlignment.MiddleCenter);
            preview.Name = "preview";

            Button start = Ui.Button(setupPanel, "Start blocking", Ui.Accent, 20, 192, 300, 46);
            start.Name = "start";
            start.Click += delegate { ConfirmAndStart(); };
            AcceptButton = start;
        }

        RadioButton Choice(string text, int y)
        {
            RadioButton r = new RadioButton();
            r.Text = text;
            r.Name = text;
            r.Font = new Font("Segoe UI", 11f);
            r.ForeColor = Ui.Text;
            r.SetBounds(Ui.Px(190), Ui.Px(y), Ui.Px(130), Ui.Px(26));
            r.CheckedChanged += delegate { UpdatePreview(); };
            setupPanel.Controls.Add(r);
            return r;
        }

        void Preset(string text, string value, bool hours, int x)
        {
            Button b = Ui.Button(setupPanel, text, Ui.Field, x, 116, 72, 32);
            b.Font = new Font("Segoe UI", 9f);
            b.Click += delegate
            {
                amount.Text = value;
                if (hours) hoursChoice.Checked = true;
                else minutesChoice.Checked = true;
            };
        }

        bool TryReadDuration(out long ms, out string problem)
        {
            ms = 0;
            double value;
            string text = amount.Text.Trim().Replace(',', '.');
            if (!double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
            {
                problem = "Type a number, like 45 or 1.5";
                return false;
            }
            double minutes = hoursChoice.Checked ? value * 60 : value;
            if (minutes < 1) { problem = "At least 1 minute"; return false; }
            if (minutes > App.MaxMinutes) { problem = "24 hours is the most you can block"; return false; }
            ms = (long)Math.Round(minutes * 60000);
            problem = null;
            return true;
        }

        void UpdatePreview()
        {
            if (preview == null) return;
            long ms;
            string problem;
            preview.Text = TryReadDuration(out ms, out problem)
                ? Ui.Duration(ms) + "  •  " + Ui.EndsAt(ms)
                : problem;
        }

        void ConfirmAndStart()
        {
            long ms;
            string problem;
            if (!TryReadDuration(out ms, out problem))
            {
                UpdatePreview();
                SystemSounds.Beep.Play();
                return;
            }

            string message = "Block Discord for " + Ui.Duration(ms) + "?\n" + Ui.EndsAt(ms) + "." +
                "\n\nThere is no pause, stop or close until the time is up." +
                (Blocker.AnyRunning() ? "\n\nDiscord is open and will be closed now." : "");
            if (MessageBox.Show(this, message, "Lock it in?", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            BeginSession(Session.Start(ms));
        }

        void ShowSetup()
        {
            Text = "Discord Block";
            SetIcon("go", null);
            Swap(setupPanel);
            UpdatePreview();
            amount.Focus();
            amount.SelectAll();
        }

        // ---------- countdown ----------

        void BuildRun()
        {
            Ui.Label(runPanel, "Discord is blocked", 12f, FontStyle.Bold, Ui.Muted, 0, 16, 340, 26, ContentAlignment.MiddleCenter);
            clock = Ui.Label(runPanel, "", 40f, FontStyle.Bold, Ui.Text, 0, 46, 340, 78, ContentAlignment.MiddleCenter);
            clock.Name = "clock";
            endsAt = Ui.Label(runPanel, "", 10f, FontStyle.Regular, Ui.Muted, 0, 126, 340, 22, ContentAlignment.MiddleCenter);

            barTrack = new Panel();
            barTrack.BackColor = Ui.Field;
            barTrack.SetBounds(Ui.Px(24), Ui.Px(160), Ui.Px(292), Ui.Px(8));
            runPanel.Controls.Add(barTrack);
            barFill = new Panel();
            barFill.BackColor = Ui.Accent;
            barFill.SetBounds(0, 0, 0, Ui.Px(8));
            barTrack.Controls.Add(barFill);

            attemptsLabel = Ui.Label(runPanel, "", 10f, FontStyle.Regular, Ui.Text, 0, 182, 340, 24, ContentAlignment.MiddleCenter);
            attemptsLabel.Name = "attempts";
            Ui.Label(runPanel, "Minimize me and get to work.", 9f, FontStyle.Italic, Ui.Muted, 0, 222, 340, 22, ContentAlignment.MiddleCenter);
        }

        void BeginSession(Session s)
        {
            session = s;
            attempts = 0;
            lastKillTick = 0;
            startedTick = Native.GetTickCount64();
            AcceptButton = null;

            if (session.RemainingMs <= 0) { Finish(); return; }

            App.Autostart(true);
            SetCloseEnabled(false);
            Swap(runPanel);
            endsAt.Text = Ui.EndsAt(session.RemainingMs);
            UpdateAttempts();
            Blocker.KillAll();
            timer.Start();
            Tick();
        }

        void Tick()
        {
            if (session == null) return;
            long left = session.RemainingMs;
            if (left <= 0) { Finish(); return; }

            ulong now = Native.GetTickCount64();
            if (!File.Exists(Session.FilePath)) session.Save();
            if (!App.MutexExists(App.GuardMutex) && File.Exists(App.GuardExe) && now - guardStartedTick > 3000)
            {
                guardStartedTick = now;
                App.Run(App.GuardExe, "--spawn");
            }

            // Kills in quick succession are one attempt. Ignore the ones from closing Discord at the start.
            if (Blocker.KillAll() > 0 && now - startedTick > 4000)
            {
                if (lastKillTick == 0 || now - lastKillTick > 5000)
                {
                    attempts++;
                    UpdateAttempts();
                    ShowBlockedPopup(left);
                }
                lastKillTick = now;
            }

            string time = Ui.Clock(left);
            if (clock.Text != time) clock.Text = time;
            barFill.Width = (int)(barTrack.Width * (1.0 - (double)left / session.DurationMs));

            // Taskbar: hours left to the nearest tenth (never showing 0.0 while time remains).
            double tenths = Math.Max(0.1, Math.Round(left / 3600000.0, 1, MidpointRounding.AwayFromZero));
            string hours = tenths.ToString("0.0", CultureInfo.InvariantCulture);
            if (SetIcon(hours, Ui.Busy)) Text = hours + "h left - Discord Block";
        }

        void UpdateAttempts()
        {
            attemptsLabel.Text = attempts == 0 ? "No slip-ups so far."
                : attempts == 1 ? "Blocked 1 attempt to open it."
                : "Blocked " + attempts + " attempts to open it.";
        }

        void ShowBlockedPopup(long left)
        {
            if (popup != null && !popup.IsDisposed) popup.Close();
            popup = new BlockedPopup(left, Icon);
            popup.Show();
            popup.Activate();
            SystemSounds.Exclamation.Play();
        }

        // ---------- done ----------

        void BuildDone()
        {
            Ui.Label(donePanel, "Time's up!", 24f, FontStyle.Bold, Ui.Text, 0, 36, 340, 52, ContentAlignment.MiddleCenter);
            doneSummary = Ui.Label(donePanel, "", 11f, FontStyle.Regular, Ui.Muted, 20, 96, 300, 72, ContentAlignment.MiddleCenter);
            doneSummary.Name = "summary";
            Button again = Ui.Button(donePanel, "Go again", Ui.Field, 20, 192, 144, 46);
            again.Name = "again";
            again.Click += delegate { AcceptButton = null; BuildAgain(); };
            Button close = Ui.Button(donePanel, "Close", Ui.Good, 176, 192, 144, 46);
            close.Name = "close";
            close.Click += delegate { Close(); };
        }

        void BuildAgain()
        {
            TopMost = false;
            HideTray();
            AcceptButton = (Button)setupPanel.Controls["start"];
            ShowSetup();
        }

        void Finish()
        {
            long duration = session.DurationMs;
            session = null;
            timer.Stop();
            Session.Delete();
            App.Autostart(false);
            if (popup != null && !popup.IsDisposed) popup.Close();

            SetCloseEnabled(true);
            doneSummary.Text = "Discord is unblocked.\nYou stayed off it for " + Ui.Duration(duration) + "." +
                (attempts > 0 ? "\nAttempts blocked: " + attempts : "");
            Swap(donePanel);
            Text = "Done! - Discord Block";
            SetIcon("✓", Ui.Good);

            BringUp();
            Native.Flash(Handle);
            SystemSounds.Asterisk.Play();

            HideTray();
            tray = new NotifyIcon();
            tray.Icon = Icon;
            tray.Text = "Discord Block";
            tray.Visible = true;
            tray.BalloonTipClicked += delegate { BringUp(); };
            tray.ShowBalloonTip(10000, "Time's up!", "Discord is unblocked. Nice work.", ToolTipIcon.Info);
        }

        // ---------- window plumbing ----------

        void Swap(Panel visible)
        {
            foreach (Panel p in new[] { setupPanel, runPanel, donePanel }) p.Visible = p == visible;
        }

        void BringUp()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            // Jump to the front once, without staying always-on-top.
            TopMost = true;
            TopMost = false;
            Activate();
        }

        // Returns true when the icon actually changed. A null color means the app's own icon.
        bool SetIcon(string key, Color? back)
        {
            if (key == iconKey) return false;
            iconKey = key;
            IntPtr old = iconHandle;
            if (back.HasValue)
            {
                iconHandle = Ui.TextIcon(key, back.Value);
                Icon = Icon.FromHandle(iconHandle);
            }
            else
            {
                iconHandle = IntPtr.Zero;
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            if (old != IntPtr.Zero) Native.DestroyIcon(old);
            return true;
        }

        void SetCloseEnabled(bool enabled)
        {
            Native.EnableCloseButton(Handle, enabled);
        }

        void HideTray()
        {
            if (tray == null) return;
            tray.Visible = false;
            tray.Dispose();
            tray = null;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Refuse Alt+F4, the X button and "close window" while counting down. Shutting down is allowed.
            if (session != null && e.CloseReason != CloseReason.WindowsShutDown)
            {
                e.Cancel = true;
                return;
            }
            HideTray();
            base.OnFormClosing(e);
        }
    }

    sealed class BlockedPopup : Form
    {
        readonly Timer autoClose = new Timer();

        public BlockedPopup(long left, Icon icon)
        {
            Text = "Discord is blocked";
            Icon = icon;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ui.Px(340), Ui.Px(170));
            BackColor = Ui.Back;

            Ui.Label(this, "Not right now.", 18f, FontStyle.Bold, Ui.Text, 0, 16, 340, 40, ContentAlignment.MiddleCenter);
            Ui.Label(this, "Discord is blocked for another " + Ui.Clock(left) + ".\nBack to studying.",
                     10.5f, FontStyle.Regular, Ui.Muted, 10, 60, 320, 46, ContentAlignment.MiddleCenter);
            Button ok = Ui.Button(this, "OK", Ui.Accent, 110, 118, 120, 36);
            ok.Click += delegate { Close(); };
            CancelButton = ok;

            autoClose.Interval = 6000;
            autoClose.Tick += delegate { Close(); };
            autoClose.Start();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.DarkTitleBar(Handle);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            autoClose.Dispose();
            base.OnFormClosed(e);
        }
    }

    static class Native
    {
        [DllImport("kernel32.dll")] public static extern ulong GetTickCount64();
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SetCurrentProcessExplicitAppUserModelID(string id);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr handle);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr window, bool revert);
        [DllImport("user32.dll")] static extern bool EnableMenuItem(IntPtr menu, uint item, uint flags);
        [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FlashInfo info);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [StructLayout(LayoutKind.Sequential)]
        struct FlashInfo
        {
            public uint Size;
            public IntPtr Window;
            public uint Flags;
            public uint Count;
            public uint Timeout;
        }

        public static bool ShuttingDown { get { return GetSystemMetrics(0x2000) != 0; } }

        public static void EnableCloseButton(IntPtr window, bool enabled)
        {
            const uint Close = 0xF060, Grayed = 0x1;
            EnableMenuItem(GetSystemMenu(window, false), Close, enabled ? 0u : Grayed);
        }

        public static void Flash(IntPtr window)
        {
            FlashInfo info = new FlashInfo();
            info.Size = (uint)Marshal.SizeOf(typeof(FlashInfo));
            info.Window = window;
            info.Flags = 3 | 12; // title bar and taskbar, until the window is focused
            FlashWindowEx(ref info);
        }

        public static void DarkTitleBar(IntPtr window)
        {
            int on = 1;
            DwmSetWindowAttribute(window, 20, ref on, sizeof(int));
        }
    }
}
