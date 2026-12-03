using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace DouDesktopPet
{
    internal sealed class PetWindow : NativeWindow, IDisposable
    {
        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsExTopmost = 0x00000008;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExLayered = 0x00080000;
        private const int WsExNoActivate = 0x08000000;
        private const int WmMouseActivate = 0x0021;
        private const int WmClose = 0x0010;
        private const int WmDisplayChange = 0x007e;
        private const int WmMouseMove = 0x0200;
        private const int WmLeftDown = 0x0201;
        private const int WmLeftUp = 0x0202;
        private const int WmLeftDoubleClick = 0x0203;
        private const int WmRightUp = 0x0205;
        private const int WmMouseLeave = 0x02a3;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const int MenuGraceMs = 450;
        private const string Greeting = "嗨～需要帮忙随时叫我";

        private readonly PetArtwork artwork;
        private readonly MotionPack motionPack;
        private readonly MotionPlayback motion;
        private readonly StatusFile statusFile;
        private readonly WaitHandle stopRequest;
        private readonly DisplaySizeRequests sizeRequests;
        private readonly string stateDirectory;
        private readonly int pid;
        private readonly PetPreferences preferences;
        private readonly Size sourceSize;
        private readonly Timer pollTimer = new Timer { Interval = 400 };
        private readonly Timer dragTimer = new Timer { Interval = 16 };
        private readonly Timer animationTimer = new Timer { Interval = 16 };
        private readonly Timer clickTimer = new Timer { Interval = SystemInformation.DoubleClickTime };
        private readonly Timer menuTimer = new Timer { Interval = 40 };
        private readonly Stopwatch clock = new Stopwatch();
        private PetLayout layout;
        private LayeredSurface surface;
        private NotifyIcon tray;
        private ContextMenu trayMenu;
        private Icon trayIcon;
        private IntPtr iconHandle;
        private bool started;
        private bool infoPending;
        private bool preferenceWritePending;
        private long nextPreferenceRetry;
        private Rectangle menuBounds;
        private int menuHover = -1;
        private long menuOutsideSince = -1;
        private bool menuButtonDown;
        private Point location;
        private Point dragCursorOrigin;
        private Point dragWindowOrigin;
        private Point lastPressedPoint;
        private bool dragging;
        private bool secondClick;
        private Point firstClick;
        private long firstClickAt;
        private long greetingUntil;
        private bool showGreetingBubble;
        private PetStatus status;
        private int lastActionIndex = -1;
        private int lastAtlasFrame = -1;
        private long renderedFrameCount;
        private long animationTickCount;
        private long lastInfoWriteMs;

        internal PetWindow(PetArtwork artwork, MotionPack motionPack, StatusFile statusFile, string stateDirectory,
            WaitHandle stopRequest, int? sizeOverride, DisplaySizeRequests sizeRequests)
        {
            this.artwork = artwork;
            this.motionPack = motionPack;
            if (motionPack != null)
                motion = new MotionPlayback(motionPack);
            this.statusFile = statusFile;
            this.stateDirectory = stateDirectory;
            this.stopRequest = stopRequest;
            this.sizeRequests = sizeRequests;
            using (Process process = Process.GetCurrentProcess())
                pid = process.Id;
            preferences = PetPreferences.Load(stateDirectory);
            sourceSize = artwork == null ? new Size(PetArtwork.TargetSize, PetArtwork.TargetSize) : artwork.Sprite.Size;
            layout = new PetLayout(sizeOverride ?? preferences.DisplaySize, sourceSize);
            surface = new LayeredSurface(layout.WindowSize);
            pollTimer.Tick += PollStatus;
            dragTimer.Tick += DragTick;
            animationTimer.Tick += Animate;
            clickTimer.Tick += delegate { CommitSingleClick(); };
            menuTimer.Tick += delegate { CheckMenuCursor(); };
        }

        private bool Interacting { get { return greetingUntil > 0 || (motion != null && motion.Interacting); } }
        private bool BubbleOnScreen { get { return preferences.BubbleVisible || (Interacting && showGreetingBubble); } }

        internal void ShowPet()
        {
            location = DefaultLocation();
            if (preferences.Location.HasValue)
            {
                var savedLayout = new PetLayout(preferences.DisplaySize, sourceSize);
                Point saved = preferences.Location.Value;
                Rectangle work = Screen.FromPoint(saved).WorkingArea;
                saved = savedLayout.Clamp(saved, work);
                location = layout.Clamp(savedLayout.AnchorTo(saved, layout), work);
            }
            DateTimeOffset utcNow = DateTimeOffset.UtcNow;
            status = statusFile.Read(utcNow);
            clock.Start();
            if (motion != null)
                motion.Follow(status, utcNow, clock.ElapsedMilliseconds);
            CreateHandle(new CreateParams
            {
                Caption = "兜学姐", Style = WsPopup,
                ExStyle = WsExLayered | WsExNoActivate | WsExToolWindow | WsExTopmost,
                X = location.X, Y = location.Y, Width = layout.WindowSize.Width, Height = layout.WindowSize.Height
            });
            Draw();
            BringToTop();
            CreateTray();
            started = true;
            ReportChange();
            pollTimer.Start();
            if (motion != null)
                animationTimer.Start();
        }

        private void BringToTop()
        {
            if (!SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0,
                SwpNoSize | SwpNoMove | SwpNoActivate | SwpShowWindow))
                throw new Win32Exception();
        }

        private void PollStatus(object sender, EventArgs args)
        {
            if (stopRequest.WaitOne(0))
            {
                Application.ExitThread();
                return;
            }
            int? requestedSize = dragTimer.Enabled ? null : sizeRequests.Take();
            if (requestedSize.HasValue && requestedSize.Value != layout.DisplaySize)
            {
                CloseMenu();
                SetDisplaySize(requestedSize.Value, false);
            }
            if (preferenceWritePending && !dragTimer.Enabled && clock.ElapsedMilliseconds >= nextPreferenceRetry)
                FlushPreferences();
            DateTimeOffset utcNow = DateTimeOffset.UtcNow;
            PetStatus next = statusFile.Read(utcNow);
            bool contentChanged = status.State != next.State || status.Message != next.Message;
            if (contentChanged || status.UpdatedAt != next.UpdatedAt || status.Event != next.Event ||
                status.ActiveSessionCount != next.ActiveSessionCount || status.ActiveToolCount != next.ActiveToolCount)
                infoPending = true;
            status = next;
            long now = clock.ElapsedMilliseconds;
            bool actionChanged = motion != null && motion.FollowStatus(status, utcNow, now);
            if ((contentChanged && BubbleOnScreen) || actionChanged)
                Draw();
            if (infoPending || actionChanged || (motion != null && now - lastInfoWriteMs >= 1000))
                ReportChange();
        }

        private void Animate(object sender, EventArgs args)
        {
            animationTickCount++;
            long now = clock.ElapsedMilliseconds;
            bool changed = motion != null && motion.Update(now);
            if (greetingUntil > 0 && now >= greetingUntil)
            {
                greetingUntil = 0;
                changed = true;
                if (motion == null)
                    animationTimer.Stop();
            }
            if (changed)
            {
                Draw();
                ReportChange();
            }
            else if (motion != null && (motion.ActionIndex != lastActionIndex || CurrentFrame(now) != lastAtlasFrame))
                Draw();
        }

        private int CurrentFrame(long now)
        {
            return motion.Action.FrameIndices[motion.Action.SequenceAt(motion.Elapsed(now))];
        }

        protected override void WndProc(ref Message message)
        {
            Point cursor = ClientCoordinates(message.LParam);
            Point screen = new Point(location.X + cursor.X, location.Y + cursor.Y);
            switch (message.Msg)
            {
                case WmMouseActivate:
                    message.Result = new IntPtr(3); // MA_NOACTIVATE
                    return;
                case WmClose:
                    Application.ExitThread();
                    return;
                case WmDisplayChange:
                    if (started)
                    {
                        Point clamped = layout.Clamp(location, CurrentWorkArea());
                        if (clamped != location)
                        {
                            Move(clamped);
                            SavePreferences();
                            ReportChange();
                        }
                    }
                    break;
                case WmLeftDown:
                case WmLeftDoubleClick:
                    if (menuBounds.IsEmpty)
                        BeginPress(screen);
                    else if (!menuBounds.Contains(cursor))
                        CloseMenu();
                    return;
                case WmLeftUp:
                    if (dragTimer.Enabled)
                        FinishPress(screen, true);
                    else if (!menuBounds.IsEmpty)
                        ChooseMenuItem(MenuItemAt(cursor));
                    return;
                case WmRightUp:
                    if (dragTimer.Enabled)
                        FinishPress(screen, false);
                    clickTimer.Stop();
                    if (menuBounds.IsEmpty)
                        OpenMenu(cursor);
                    else
                        CloseMenu();
                    return;
                case WmMouseMove:
                    if (dragTimer.Enabled && (message.WParam.ToInt64() & 1) != 0)
                        TrackDrag(screen);
                    if (!menuBounds.IsEmpty && menuHover != MenuItemAt(cursor))
                    {
                        menuHover = MenuItemAt(cursor);
                        Draw();
                    }
                    break;
                case WmMouseLeave:
                    if (!menuBounds.IsEmpty)
                        CheckMenuCursor();
                    return;
            }
            base.WndProc(ref message);
        }

        private void BeginPress(Point screen)
        {
            Size distance = SystemInformation.DoubleClickSize;
            secondClick = clickTimer.Enabled && clock.ElapsedMilliseconds - firstClickAt <= SystemInformation.DoubleClickTime &&
                Math.Abs(screen.X - firstClick.X) <= distance.Width / 2 && Math.Abs(screen.Y - firstClick.Y) <= distance.Height / 2;
            if (clickTimer.Enabled && !secondClick)
                CommitSingleClick();
            clickTimer.Stop();
            dragCursorOrigin = screen;
            lastPressedPoint = screen;
            dragWindowOrigin = location;
            dragging = false;
            SetCapture(Handle);
            dragTimer.Start();
        }

        private static bool LeftButtonDown()
        {
            return (GetAsyncKeyState(SystemInformation.MouseButtonsSwapped ? 0x02 : 0x01) & 0x8000) != 0;
        }

        private void DragTick(object sender, EventArgs args)
        {
            Point cursor = Cursor.Position;
            if (LeftButtonDown())
                TrackDrag(cursor);
            else
                FinishPress(lastPressedPoint, true);
        }

        private void TrackDrag(Point cursor)
        {
            lastPressedPoint = cursor;
            long dx = (long)cursor.X - dragCursorOrigin.X;
            long dy = (long)cursor.Y - dragCursorOrigin.Y;
            if (!dragging && dx * dx + dy * dy < 25)
                return;
            dragging = true;
            Move(new Point(dragWindowOrigin.X + (int)dx, dragWindowOrigin.Y + (int)dy));
        }

        private void FinishPress(Point screen, bool allowClick)
        {
            dragTimer.Stop();
            TrackDrag(screen);
            if (GetCapture() == Handle)
                ReleaseCapture();
            if (dragging)
            {
                Move(layout.Clamp(location, CurrentWorkArea()));
                SavePreferences();
                ReportChange();
            }
            else if (allowClick)
            {
                if (secondClick)
                    ToggleBubble();
                else
                {
                    firstClick = screen;
                    firstClickAt = clock.ElapsedMilliseconds;
                    clickTimer.Start();
                }
            }
        }

        private void CommitSingleClick()
        {
            clickTimer.Stop();
            BeginInteraction();
        }

        private void BeginInteraction()
        {
            long now = clock.ElapsedMilliseconds;
            if (motion != null)
                motion.Interact(now);
            if (motion == null || !motion.Interacting)
                greetingUntil = now + 1800;
            showGreetingBubble = true;
            animationTimer.Start();
            Draw();
            ReportChange();
        }

        private void Move(Point next)
        {
            if (location == next)
                return;
            if (!SetWindowPos(Handle, IntPtr.Zero, next.X, next.Y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate))
                throw new Win32Exception();
            location = next;
        }

        private Rectangle CurrentWorkArea()
        {
            return Screen.FromRectangle(new Rectangle(location, layout.WindowSize)).WorkingArea;
        }

        private Point DefaultLocation()
        {
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            return layout.Clamp(new Point(work.Right - layout.WindowSize.Width - 24,
                work.Bottom - layout.WindowSize.Height - 220), work);
        }

        private void SavePreferences()
        {
            // A command-line size is local to this launch. Store the same feet position at the chosen menu size.
            var savedLayout = new PetLayout(preferences.DisplaySize, sourceSize);
            preferences.Location = savedLayout.Clamp(layout.AnchorTo(location, savedLayout), CurrentWorkArea());
            FlushPreferences();
        }

        private void FlushPreferences()
        {
            preferenceWritePending = !preferences.Save(stateDirectory);
            if (preferenceWritePending)
                nextPreferenceRetry = clock.ElapsedMilliseconds + 2000;
        }

        private void SetDisplaySize(int pixels, bool remember = true)
        {
            if (layout.DisplaySize != pixels)
            {
                var next = new PetLayout(pixels, sourceSize);
                Rectangle work = CurrentWorkArea();
                var replacement = new LayeredSurface(next.WindowSize);
                location = next.Clamp(layout.AnchorTo(location, next), work);
                surface.Dispose();
                surface = replacement;
                layout = next;
            }
            if (remember)
            {
                preferences.DisplaySize = pixels;
                SavePreferences();
            }
            Draw();
            ReportChange();
        }

        private void ToggleBubble()
        {
            preferences.BubbleVisible = !preferences.BubbleVisible;
            showGreetingBubble = false;
            SavePreferences();
            Draw();
            ReportChange();
        }

        private void OpenMenu(Point cursor)
        {
            menuBounds = layout.MenuAt(cursor);
            menuHover = MenuItemAt(cursor);
            menuOutsideSince = -1;
            menuButtonDown = LeftButtonDown();
            var track = new MouseTrack { Size = (uint)Marshal.SizeOf(typeof(MouseTrack)), Flags = 2, Window = Handle };
            TrackMouseEvent(ref track);
            menuTimer.Start();
            Draw();
            ReportChange();
        }

        private void CheckMenuCursor()
        {
            Rectangle screenBounds = menuBounds;
            screenBounds.Offset(location);
            bool down = LeftButtonDown();
            if (screenBounds.Contains(Cursor.Position))
                menuOutsideSince = -1;
            else
            {
                long now = clock.ElapsedMilliseconds;
                if (menuOutsideSince < 0)
                    menuOutsideSince = now;
                if ((down && !menuButtonDown) || now - menuOutsideSince >= MenuGraceMs)
                    CloseMenu();
            }
            menuButtonDown = down;
        }

        private int MenuItemAt(Point cursor)
        {
            return menuBounds.Contains(cursor) ? (cursor.Y - menuBounds.Y) / layout.RowHeight : -1;
        }

        private void ChooseMenuItem(int item)
        {
            CloseMenu();
            if (item >= 0 && item < 3 && motion != null)
            {
                long now = clock.ElapsedMilliseconds;
                if (item == 0)
                    motion.Next(now);
                else if (item == 1)
                    motion.ToggleCycle(now);
                else
                    motion.Follow(status, DateTimeOffset.UtcNow, now);
                Draw();
                ReportChange();
            }
            else if (item == 3)
                SetDisplaySize(layout.DisplaySize == 256 ? 128 : layout.DisplaySize + 64);
            else if (item == 4)
                ToggleBubble();
            else if (item == 5)
                Application.ExitThread();
        }

        private void CloseMenu()
        {
            if (menuBounds.IsEmpty)
                return;
            menuTimer.Stop();
            menuBounds = Rectangle.Empty;
            menuHover = -1;
            Draw();
            ReportChange();
        }

        private string[] MenuLabels()
        {
            return new[] { "下一个动作", motion != null && motion.Mode == "cycle" ? "停止自动轮播" : "自动轮播动作",
                "跟随 WorkBuddy", "尺寸：" + layout.DisplaySize + "px（点击切换）",
                preferences.BubbleVisible ? "隐藏状态" : "显示状态", "退出兜学姐" };
        }

        private void CreateTray()
        {
            Bitmap source = artwork != null ? artwork.Sprite : motion.Action.FrameAt(0);
            using (var small = new Bitmap(32, 32, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(small))
                {
                    int w = Math.Max(1, source.Width * 32 / PetArtwork.TargetSize);
                    int h = Math.Max(1, source.Height * 32 / PetArtwork.TargetSize);
                    PetArtwork.DrawSprite(g, source, new Rectangle((32 - w) / 2, (32 - h) / 2, w, h));
                }
                iconHandle = small.GetHicon();
            }
            trayIcon = Icon.FromHandle(iconHandle);
            trayMenu = new ContextMenu();
            trayMenu.MenuItems.Add("回到默认位置", delegate
            {
                Move(DefaultLocation());
                SavePreferences();
                ReportChange();
            });
            var sizeItems = new MenuItem[3];
            string[] sizes = { "小 (128px)", "中 (192px)", "大 (256px)" };
            for (int i = 0; i < sizes.Length; i++)
            {
                int pixels = 128 + 64 * i;
                sizeItems[i] = trayMenu.MenuItems.Add("尺寸：" + sizes[i], delegate { SetDisplaySize(pixels); });
            }
            MenuItem bubbleItem = trayMenu.MenuItems.Add("", delegate { ToggleBubble(); });
            MenuItem nextItem = trayMenu.MenuItems.Add("下一个动作", delegate { ChooseMenuItem(0); });
            MenuItem cycleItem = trayMenu.MenuItems.Add("自动轮播动作", delegate { ChooseMenuItem(1); });
            MenuItem followItem = trayMenu.MenuItems.Add("跟随 WorkBuddy", delegate { ChooseMenuItem(2); });
            nextItem.Enabled = cycleItem.Enabled = followItem.Enabled = motion != null;
            trayMenu.MenuItems.Add("退出兜学姐", delegate { Application.ExitThread(); });
            trayMenu.Popup += delegate
            {
                CloseMenu();
                for (int i = 0; i < sizeItems.Length; i++)
                    sizeItems[i].Checked = layout.DisplaySize == 128 + 64 * i;
                bubbleItem.Text = preferences.BubbleVisible ? "隐藏状态气泡" : "显示状态气泡";
                cycleItem.Checked = motion != null && motion.Mode == "cycle";
                followItem.Checked = motion != null && motion.Mode == "follow-state";
            };
            tray = new NotifyIcon { Text = "兜学姐", Icon = trayIcon, ContextMenu = trayMenu };
            tray.MouseDoubleClick += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button == MouseButtons.Left)
                {
                    CloseMenu();
                    BringToTop();
                    BeginInteraction();
                }
            };
            tray.Visible = true;
        }

        private void Draw()
        {
            int frame = motion == null ? -1 : CurrentFrame(clock.ElapsedMilliseconds);
            Bitmap sprite = artwork != null ? artwork.Sprite : motion.Action.Frames[frame];
            using (Graphics graphics = Graphics.FromImage(surface.Bitmap))
            {
                graphics.Clear(Color.Transparent);
                PetArtwork.DrawSprite(graphics, sprite, layout.Sprite);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                if (BubbleOnScreen)
                {
                    string title = motion == null ? "兜学姐" : "兜学姐 · " + motion.Action.Name;
                    string message = status.Message;
                    if (Interacting)
                        message = Greeting;
                    else if (motion != null && motion.Mode != "follow-state")
                        message = (motion.Mode == "cycle" ? "轮播 " : "试看 ") + (motion.ActionIndex + 1) +
                            "/" + motionPack.Actions.Length + "：" + motion.Action.Cue;
                    layout.DrawBubble(graphics, title, message);
                }
                if (!menuBounds.IsEmpty)
                    layout.DrawMenu(graphics, menuBounds, menuHover, MenuLabels(), motion != null);
            }
            surface.Present(Handle, location);
            renderedFrameCount++;
            lastActionIndex = motion == null ? -1 : motion.ActionIndex;
            lastAtlasFrame = frame;
        }

        private void ReportChange()
        {
            infoPending = !WriteRuntimeInfo(true);
        }

        private bool WriteRuntimeInfo(bool running)
        {
            long now = clock.ElapsedMilliseconds;
            long elapsedMs = motion == null ? 0 : motion.Elapsed(now);
            int sequence = motion == null ? -1 : motion.Action.SequenceAt(elapsedMs);
            var info = new
            {
                schemaVersion = 1, pid = pid, windowHandle = running ? Handle.ToInt64() : 0, running = running,
                lastRenderedState = status.State, updatedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                statusUpdatedAt = status.UpdatedAt.HasValue
                    ? status.UpdatedAt.Value.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) : null,
                imageWidth = artwork != null ? artwork.SourceSize.Width : 256,
                imageHeight = artwork != null ? artwork.SourceSize.Height : 256,
                petWidth = layout.Sprite.Width, petHeight = layout.Sprite.Height,
                windowX = location.X, windowY = location.Y, windowWidth = layout.WindowSize.Width,
                windowHeight = layout.WindowSize.Height, bubbleVisible = preferences.BubbleVisible,
                artMode = motion == null ? "image" : "motion-pack", motionPack = motionPack == null ? null : motionPack.DirectoryPath,
                playbackMode = motion == null ? null : motion.Mode, actionId = motion == null ? null : motion.Action.Id,
                actionName = motion == null ? null : motion.Action.Name, actionElapsedMs = elapsedMs,
                actionCycleMs = motion == null ? 0 : motion.Action.CycleDurationMs, sequenceIndex = sequence,
                atlasFrame = motion == null ? -1 : motion.Action.FrameIndices[sequence],
                frameDurationMs = motion == null ? 0 : motion.Action.DurationsMs[sequence],
                lastRenderedAtlasFrame = lastAtlasFrame, renderedFrameCount = renderedFrameCount,
                animationTickCount = animationTickCount, menuOpen = !menuBounds.IsEmpty,
                menuX = menuBounds.X, menuY = menuBounds.Y, menuWidth = menuBounds.Width, menuHeight = menuBounds.Height,
                displaySize = layout.DisplaySize, interacting = Interacting, bubbleOnScreen = BubbleOnScreen,
                trayVisible = tray != null && tray.Visible,
                activeSessionCount = status.ActiveSessionCount, activeToolCount = status.ActiveToolCount, @event = status.Event
            };
            bool written = AtomicJson.Write(Path.Combine(stateDirectory, "runtime-info.json"), info);
            if (written)
                lastInfoWriteMs = now;
            return written;
        }

        private static Point ClientCoordinates(IntPtr lParam)
        {
            long value = lParam.ToInt64();
            return new Point(unchecked((short)value), unchecked((short)(value >> 16)));
        }

        public void Dispose()
        {
            pollTimer.Dispose();
            dragTimer.Dispose();
            clickTimer.Dispose();
            menuTimer.Dispose();
            animationTimer.Dispose();
            clock.Stop();
            if (tray != null)
            {
                tray.Visible = false;
                tray.Dispose();
            }
            if (trayMenu != null)
                trayMenu.Dispose();
            if (trayIcon != null)
                trayIcon.Dispose();
            if (iconHandle != IntPtr.Zero)
            {
                DestroyIcon(iconHandle);
                iconHandle = IntPtr.Zero;
            }
            if (Handle != IntPtr.Zero)
                DestroyHandle();
            surface.Dispose();
            if (started)
            {
                started = false;
                if (preferenceWritePending)
                    FlushPreferences();
                WriteRuntimeInfo(false);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseTrack
        {
            internal uint Size;
            internal uint Flags;
            internal IntPtr Window;
            internal uint HoverTime;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width,
            int height, uint flags);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);
        [DllImport("user32.dll")]
        private static extern IntPtr SetCapture(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetCapture();
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern bool TrackMouseEvent(ref MouseTrack track);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
