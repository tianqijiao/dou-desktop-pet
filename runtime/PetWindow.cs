using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace DouDesktopPet
{
    internal sealed class PetWindow : NativeWindow, IDisposable
    {
        internal const string TrayBowResourceName = "DouDesktopPet.tray-bow.png";
        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsExTopmost = 0x00000008;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExLayered = 0x00080000;
        private const int WmActivate = 0x0006;
        private const int WmSetCursor = 0x0020;
        private const int HtClient = 1;
        private const int IdcArrow = 32512;
        private const int IdcHand = 32649;
        private const int IdcSizeAll = 32646;
        private const int WmClose = 0x0010;
        private const int WmDisplayChange = 0x007e;
        private const int WmMouseMove = 0x0200;
        private const int WmLeftDown = 0x0201;
        private const int WmLeftUp = 0x0202;
        private const int WmLeftDoubleClick = 0x0203;
        private const int WmRightDown = 0x0204;
        private const int WmRightUp = 0x0205;
        private const int WmCaptureChanged = 0x0215;
        private const int WmMouseLeave = 0x02a3;
        private const int MkLButton = 0x0001;
        private const int WaInactive = 0;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const int MenuGraceMs = 450;
        private static readonly HashSet<string> GenericStatusMessages = new HashSet<string>(StringComparer.Ordinal)
        {
            "等你开始新的任务", "已接入 WorkBuddy，等你开工", "收到啦，陪你一起想",
            "正在使用工具，陪你忙一会儿", "刚才的工具出了点问题，等后续处理", "工具已返回，继续处理中",
            "需要你在 WorkBuddy 中处理授权", "这次工具授权未通过，等待后续处理", "WorkBuddy 正在等你的回应",
            "我在这里，随时陪你开工", "收到一条 WorkBuddy 通知", "回复结束啦，去看看结果吧",
            "这轮回复出现异常，请看 WorkBuddy", "会话已结束，等你下次来", "有多个 WorkBuddy 任务正在进行",
            "等待 WorkBuddy 事件", "状态格式无效，等待新事件", "状态暂不可读，等待新事件", "歇一会儿，等你随时叫我",
            "来啦来啦，今天一起搞定什么？", "收到！让我想想怎么拆解最顺手…", "动手干活啦，进度我帮你盯着~",
            "火力全开！好几个活一起冲刺中~", "呼唤本尊！WorkBuddy 等你点确认~", "搞定啦！快去看看新鲜结果吧~",
            "哎呀刚才卡壳了，去看看啥情况吧~", "我就安静蹲在桌角，随时陪你开工~",
            "这次授权没通过，我们再想想别的办法~", "状态有点迷糊，歇会儿等你叫我~",
            "状态文件正忙，等会儿再看~", "歇一会儿，随时等你发号施令~",
            "铛铛！兜学姐闪亮登场，今天冲哪项？", "收到！大脑 CPU 疯狂冒烟运转中…",
            "开工干活！键盘敲出火星子啦~", "火力全开！抱紧本子百米冲刺中~",
            "呼唤本尊！WorkBuddy 举手等你翻牌~", "搞定收工！新鲜成果已出炉，快去查收~",
            "哎呀绊了一跤，快回窗口瞅瞅报错~", "我就安静蹲在桌角，随时等你召唤~",
            PetDialogue.QuietIdle
        };

        private readonly PetArtwork artwork;
        private readonly MotionPack motionPack;
        private readonly MotionPlayback motion;
        private readonly StatusFile statusFile;
        private readonly WaitHandle stopRequest;
        private readonly WaitHandle wakeRequest;
        private readonly DisplaySizeRequests sizeRequests;
        private readonly string stateDirectory;
        private readonly int pid;
        private readonly PetPreferences preferences;
        private readonly Size sourceSize;
        private readonly Timer pollTimer = new Timer { Interval = 400 };
        private readonly Timer animationTimer = new Timer { Interval = 16 };
        private readonly Timer clickTimer = new Timer { Interval = SystemInformation.DoubleClickTime };
        private readonly Timer menuTimer = new Timer { Interval = 40 };
        private readonly Stopwatch clock = new Stopwatch();
        private readonly Random idleBubbleRandom = new Random();
        private readonly IntPtr cursorArrow;
        private readonly IntPtr cursorHand;
        private readonly IntPtr cursorSizeAll;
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
        private Point location;
        private Point dragCursorOrigin;
        private Point dragWindowOrigin;
        private Point lastPressedPoint;
        private bool pressing;
        private bool dragging;
        private bool secondClick;
        private Point firstClick;
        private long firstClickAt;
        private string temporaryBubbleText;
        private long temporaryBubbleUntil;
        private long directInteractionUntil;
        private string followBubbleText = PetDialogue.QuietIdle;
        private int pendingStatusBubbleDuration;
        private long lastIdleBubbleAt = -20000;
        private long lastWorkBubbleAt = -12000;
        private long lastRespondedBubbleAt = -10000;
        private string lastWorkToolLabel;
        private string lastWorkTaskTitle;
        private PetStatus status;
        private int lastActionIndex = -1;
        private int lastAtlasFrame = -1;
        private long renderedFrameCount;
        private long animationTickCount;
        private long lastInfoWriteMs;

        internal PetWindow(PetArtwork artwork, MotionPack motionPack, StatusFile statusFile, string stateDirectory,
            WaitHandle stopRequest, int? sizeOverride, DisplaySizeRequests sizeRequests, WaitHandle wakeRequest = null)
        {
            cursorArrow = LoadCursor(IntPtr.Zero, new IntPtr(IdcArrow));
            cursorHand = LoadCursor(IntPtr.Zero, new IntPtr(IdcHand));
            cursorSizeAll = LoadCursor(IntPtr.Zero, new IntPtr(IdcSizeAll));
            this.artwork = artwork;
            this.motionPack = motionPack;
            if (motionPack != null)
                motion = new MotionPlayback(motionPack);
            this.statusFile = statusFile;
            this.stateDirectory = stateDirectory;
            this.stopRequest = stopRequest;
            this.wakeRequest = wakeRequest;
            this.sizeRequests = sizeRequests;
            using (Process process = Process.GetCurrentProcess())
                pid = process.Id;
            preferences = PetPreferences.Load(stateDirectory);
            sourceSize = artwork == null ? new Size(PetArtwork.TargetSize, PetArtwork.TargetSize) : artwork.Sprite.Size;
            layout = new PetLayout(sizeOverride ?? preferences.DisplaySize, sourceSize);
            surface = new LayeredSurface(layout.WindowSize);
            pollTimer.Tick += PollStatus;
            animationTimer.Tick += Animate;
            clickTimer.Tick += delegate { CommitSingleClick(); };
            menuTimer.Tick += delegate { CheckMenuCursor(); };
        }

        private bool Interacting
        {
            get { return dragging || (motion != null ? motion.Interacting : directInteractionUntil > clock.ElapsedMilliseconds); }
        }
        private bool DirectInteractionActive { get { return Interacting || directInteractionUntil > clock.ElapsedMilliseconds; } }
        private bool TemporaryBubbleActive { get { return temporaryBubbleUntil > clock.ElapsedMilliseconds; } }
        private bool BubbleOnScreen { get { return preferences.BubbleVisible || TemporaryBubbleActive || dragging; } }
        private bool Previewing { get { return motion != null && motion.Mode != "follow-state"; } }
        private string BubbleText
        {
            get
            {
                if (Previewing)
                    return motion.Action.Name + "（" + (motion.ActionIndex + 1) + "/" + motionPack.Actions.Length + "）";
                return dragging || TemporaryBubbleActive ? temporaryBubbleText : followBubbleText;
            }
        }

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
            int initialDuration;
            followBubbleText = StatusDialogue(status, utcNow, out initialDuration);
            RecordStatusBubble(status, clock.ElapsedMilliseconds);
            ShowTemporaryBubble(PetDialogue.NextStartup(), 6500, clock.ElapsedMilliseconds);
            CreateHandle(new CreateParams
            {
                Caption = "兜学姐", Style = WsPopup,
                ExStyle = WsExLayered | WsExToolWindow | WsExTopmost,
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
            if (wakeRequest != null && wakeRequest.WaitOne(0))
            {
                CloseMenu();
                BringToTop();
                BeginWake();
            }
            int? requestedSize = pressing ? null : sizeRequests.Take();
            if (requestedSize.HasValue && requestedSize.Value != layout.DisplaySize)
            {
                CloseMenu();
                SetDisplaySize(requestedSize.Value, false);
            }
            if (preferenceWritePending && !pressing && clock.ElapsedMilliseconds >= nextPreferenceRetry)
                FlushPreferences();
            DateTimeOffset utcNow = DateTimeOffset.UtcNow;
            PetStatus next = statusFile.Read(utcNow);
            bool contentChanged = StatusContentChanged(status, next);
            bool statusChanged = contentChanged || status.UpdatedAt != next.UpdatedAt || status.Event != next.Event;
            bool activityChanged = status.ActiveSessionCount != next.ActiveSessionCount ||
                status.ActiveToolCount != next.ActiveToolCount;
            long now = clock.ElapsedMilliseconds;
            bool refreshDialogue = ShouldRefreshDialogue(status, next, now - lastWorkBubbleAt,
                lastWorkTaskTitle, lastWorkToolLabel, now - lastRespondedBubbleAt);
            if (statusChanged || activityChanged)
                infoPending = true;
            status = next;
            bool actionChanged = motion != null && motion.FollowStatus(status, utcNow, now);
            bool bubbleChanged = false;
            if (refreshDialogue)
            {
                int duration;
                followBubbleText = StatusDialogue(status, utcNow, out duration);
                RecordStatusBubble(status, now);
                pendingStatusBubbleDuration = 0;
                if (!Previewing)
                {
                    if (DirectInteractionActive)
                        pendingStatusBubbleDuration = duration;
                    else
                    {
                        if (duration > 0)
                            ShowTemporaryBubble(followBubbleText, duration, now);
                        else
                            temporaryBubbleUntil = 0;
                        bubbleChanged = true;
                    }
                }
            }
            if ((contentChanged && BubbleOnScreen) || actionChanged || bubbleChanged)
                Draw();
            if (infoPending || actionChanged || bubbleChanged || (motion != null && now - lastInfoWriteMs >= 1000))
                ReportChange();
        }

        private static bool IsBusy(PetStatus current)
        {
            return current.ActiveSessionCount > 1 || current.ActiveToolCount >= 2;
        }

        private static bool IsWorkState(PetStatus current)
        {
            return current.State == "thinking" || current.State == "working";
        }

        private static string WorkToolLabel(PetStatus current)
        {
            return String.IsNullOrWhiteSpace(current.ToolName) ? null : PetDialogue.DescribeTool(current.ToolName);
        }

        private static bool StatusContentChanged(PetStatus current, PetStatus next)
        {
            bool contextChanged = current.TaskTitle != next.TaskTitle || current.ToolName != next.ToolName;
            return current.State != next.State || current.Message != next.Message || contextChanged;
        }

        internal static bool ShouldRefreshDialogue(PetStatus current, PetStatus next, long elapsed,
            string shownTaskTitle, string shownToolLabel, long respondedElapsed)
        {
            bool statusChanged = StatusContentChanged(current, next) || current.UpdatedAt != next.UpdatedAt ||
                current.Event != next.Event;
            bool busyChanged = IsBusy(current) != IsBusy(next);
            if (IsWorkState(current) && IsWorkState(next))
            {
                if (busyChanged)
                    return true;
                string nextToolLabel = WorkToolLabel(next);
                return nextToolLabel != shownToolLabel && elapsed >= (nextToolLabel == null ? 4500 : 3500);
            }
            if (current.State == "responded" && next.State == "responded" && current.TaskTitle == next.TaskTitle &&
                respondedElapsed < 5000)
                return false;
            return statusChanged || busyChanged;
        }

        private void RecordStatusBubble(PetStatus current, long now)
        {
            if (IsWorkState(current))
            {
                lastWorkBubbleAt = now;
                lastWorkTaskTitle = current.TaskTitle;
                lastWorkToolLabel = WorkToolLabel(current);
            }
            if (current.State == "responded")
                lastRespondedBubbleAt = now;
        }

        internal static string StatusDialogue(PetStatus current, DateTimeOffset utcNow, out int duration)
        {
            duration = 0;
            string text;
            if (current.IsGreetingAt(utcNow))
            {
                duration = 6500;
                text = PetDialogue.NextStartup();
            }
            else
            {
                switch (current.State)
                {
                    case "thinking": duration = 8000; text = PetDialogue.NextThinking(current.TaskTitle); break;
                    case "working":
                        duration = 8000;
                        text = IsBusy(current) ? PetDialogue.NextBusy(current.TaskTitle, current.ToolName) :
                            PetDialogue.NextWorking(current.TaskTitle, current.ToolName);
                        break;
                    case "waiting_user": duration = 12000; text = PetDialogue.NextWaitingUser(current.TaskTitle); break;
                    case "responded": duration = 16000; text = PetDialogue.NextResponded(current.TaskTitle); break;
                    case "error": duration = 8000; text = PetDialogue.NextError(current.TaskTitle); break;
                    default: text = PetDialogue.NextQuietIdle(); break;
                }
            }
            if (current.State != "stale" && current.State != "missing" &&
                !String.IsNullOrWhiteSpace(current.Message) && !GenericStatusMessages.Contains(current.Message))
            {
                if (duration == 0)
                    duration = 6500;
                return current.Message;
            }
            return text;
        }

        private void ShowTemporaryBubble(string text, int duration, long now)
        {
            temporaryBubbleText = text;
            temporaryBubbleUntil = now + duration;
            animationTimer.Start();
        }

        private void Animate(object sender, EventArgs args)
        {
            animationTickCount++;
            long now = clock.ElapsedMilliseconds;
            bool changed = motion != null && motion.Update(now);
            if (pendingStatusBubbleDuration > 0 && !DirectInteractionActive && !Previewing)
            {
                ShowTemporaryBubble(followBubbleText, pendingStatusBubbleDuration, now);
                RecordStatusBubble(status, now);
                pendingStatusBubbleDuration = 0;
                changed = true;
            }
            if (motion != null && motion.ConsumeIdleActivityStarted())
            {
                string idleLine = PetDialogue.NextIdle(motion.Action.Id, DateTime.Now);
                followBubbleText = idleLine;
                if (!preferences.BubbleVisible && !Previewing && !DirectInteractionActive && !TemporaryBubbleActive &&
                    now - lastIdleBubbleAt >= 15000 && idleBubbleRandom.Next(4) != 0)
                {
                    ShowTemporaryBubble(idleLine, 6500, now);
                    lastIdleBubbleAt = now;
                }
                changed = true;
            }
            if (motion != null && motion.ConsumeWorkActivityChanged())
            {
                string workLine = PetDialogue.NextForWorkAction(motion.Action.Id, status.TaskTitle, status.ToolName);
                followBubbleText = workLine;
                if (!Previewing && !Interacting)
                {
                    ShowTemporaryBubble(workLine, 6500, now);
                    RecordStatusBubble(status, now);
                }
                changed = true;
            }
            if (temporaryBubbleUntil > 0 && now >= temporaryBubbleUntil)
            {
                temporaryBubbleUntil = 0;
                changed = true;
            }
            if (changed)
            {
                Draw();
                ReportChange();
            }
            else if (motion != null && (motion.ActionIndex != lastActionIndex || CurrentFrame(now) != lastAtlasFrame))
                Draw();
            if (motion == null && !TemporaryBubbleActive && !DirectInteractionActive && pendingStatusBubbleDuration == 0)
                animationTimer.Stop();
        }

        private int CurrentFrame(long now)
        {
            return motion.Action.FrameIndices[motion.Action.SequenceAt(motion.Elapsed(now))];
        }

        protected override void WndProc(ref Message message)
        {
            Point cursor = ClientCoordinates(message.LParam);
            switch (message.Msg)
            {
                case WmSetCursor:
                    if ((message.LParam.ToInt32() & 0xFFFF) == HtClient)
                    {
                        SetCursor(dragging ? cursorSizeAll : (!menuBounds.IsEmpty && menuHover >= 0 ? cursorHand : cursorArrow));
                        message.Result = new IntPtr(1);
                        return;
                    }
                    break;
                case WmActivate:
                    if ((message.WParam.ToInt64() & 0xFFFF) == WaInactive)
                        CloseMenu();
                    break;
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
                        BeginPress(Cursor.Position);
                    else if (!menuBounds.Contains(cursor))
                        CloseMenu();
                    return;
                case WmLeftUp:
                    if (pressing)
                        FinishPress(Cursor.Position, true);
                    else if (!menuBounds.IsEmpty)
                        ChooseMenuItem(MenuItemAt(cursor));
                    return;
                case WmCaptureChanged:
                    if (pressing)
                        FinishPress(lastPressedPoint, false);
                    return;
                case WmRightDown:
                    if (pressing)
                        FinishPress(Cursor.Position, false);
                    return;
                case WmRightUp:
                    if (pressing)
                        FinishPress(Cursor.Position, false);
                    clickTimer.Stop();
                    if (menuBounds.IsEmpty)
                        OpenMenu(cursor);
                    else
                        CloseMenu();
                    return;
                case WmMouseMove:
                    if (pressing)
                    {
                        if ((message.WParam.ToInt64() & MkLButton) != 0)
                            TrackDrag(Cursor.Position);
                        else
                            FinishPress(Cursor.Position, true);
                    }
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
            pressing = true;
            dragging = false;
            dragCursorOrigin = screen;
            lastPressedPoint = screen;
            dragWindowOrigin = location;
            SetCapture(Handle);
        }

        private void TrackDrag(Point cursor)
        {
            lastPressedPoint = cursor;
            long dx = (long)cursor.X - dragCursorOrigin.X;
            long dy = (long)cursor.Y - dragCursorOrigin.Y;
            if (!dragging && dx * dx + dy * dy < 25)
                return;
            bool beganDrag = !dragging;
            if (beganDrag)
            {
                dragging = true;
                long now = clock.ElapsedMilliseconds;
                if (motion != null)
                    motion.StartDrag(now);
                directInteractionUntil = 0;
                ShowTemporaryBubble(PetDialogue.NextDrag(), 4500, now);
                SetCursor(cursorSizeAll);
            }
            Move(new Point(dragWindowOrigin.X + (int)dx, dragWindowOrigin.Y + (int)dy));
            if (beganDrag)
            {
                Draw();
                ReportChange();
            }
        }

        private void FinishPress(Point screen, bool allowClick)
        {
            if (!pressing)
                return;
            pressing = false;
            if (dragging || allowClick)
                TrackDrag(screen);
            if (GetCapture() == Handle)
                ReleaseCapture();
            if (dragging)
            {
                long now = clock.ElapsedMilliseconds;
                dragging = false;
                if (motion != null)
                    motion.EndDrag(now);
                directInteractionUntil = now + 3500;
                ShowTemporaryBubble(PetDialogue.NextDrop(), 3500, now);
                SetCursor(cursorArrow);
                Move(layout.Clamp(location, CurrentWorkArea()));
                BringToTop();
                SavePreferences();
                Draw();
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
            directInteractionUntil = now + 4500;
            ShowTemporaryBubble(PetDialogue.NextClick(), 4500, now);
            Draw();
            ReportChange();
        }

        private void BeginWake()
        {
            long now = clock.ElapsedMilliseconds;
            if (motion != null)
                motion.Interact(now);
            directInteractionUntil = now + 4500;
            ShowTemporaryBubble(PetDialogue.NextWake(), 4500, now);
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
            SavePreferences();
            Draw();
            ReportChange();
        }

        private void OpenMenu(Point cursor)
        {
            menuBounds = layout.MenuAt(cursor);
            menuHover = MenuItemAt(cursor);
            menuOutsideSince = -1;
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
            if (screenBounds.Contains(Cursor.Position))
                menuOutsideSince = -1;
            else
            {
                long now = clock.ElapsedMilliseconds;
                if (menuOutsideSince < 0)
                    menuOutsideSince = now;
                if (now - menuOutsideSince >= MenuGraceMs)
                    CloseMenu();
            }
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
                temporaryBubbleUntil = 0;
                directInteractionUntil = 0;
                pendingStatusBubbleDuration = 0;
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
            return new[] { "换个动作", motion != null && motion.Mode == "cycle" ? "停止轮播" : "轮播预览",
                "智能伴随", "尺寸：" + layout.DisplaySize + "px（切换）",
                preferences.BubbleVisible ? "关闭常驻气泡" : "常驻显示气泡", "退出兜学姐" };
        }

        private void CreateTray()
        {
            int targetSize = Math.Max(16, Math.Min(64, Math.Max(SystemInformation.SmallIconSize.Width, SystemInformation.SmallIconSize.Height)));
            using (Stream bowStream = OpenEmbeddedTrayBowStream())
            using (Bitmap small = RenderTrayIconBitmap(SelectTraySource(), targetSize, bowStream))
            {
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
            MenuItem nextItem = trayMenu.MenuItems.Add("换个动作", delegate { ChooseMenuItem(0); });
            MenuItem cycleItem = trayMenu.MenuItems.Add("轮播预览", delegate { ChooseMenuItem(1); });
            MenuItem followItem = trayMenu.MenuItems.Add("智能伴随", delegate { ChooseMenuItem(2); });
            nextItem.Enabled = cycleItem.Enabled = followItem.Enabled = motion != null;
            trayMenu.MenuItems.Add("退出兜学姐", delegate { Application.ExitThread(); });
            trayMenu.Popup += delegate
            {
                CloseMenu();
                for (int i = 0; i < sizeItems.Length; i++)
                    sizeItems[i].Checked = layout.DisplaySize == 128 + 64 * i;
                bubbleItem.Text = preferences.BubbleVisible ? "关闭常驻气泡" : "常驻显示气泡";
                cycleItem.Text = motion != null && motion.Mode == "cycle" ? "停止轮播" : "轮播预览";
                cycleItem.Checked = motion != null && motion.Mode == "cycle";
                followItem.Checked = motion != null && motion.Mode == "follow-state";
            };
            tray = new NotifyIcon { Text = "兜学姐", Icon = trayIcon, ContextMenu = trayMenu };
            tray.MouseClick += delegate(object sender, MouseEventArgs args)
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

        internal static Stream OpenEmbeddedTrayBowStream()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(TrayBowResourceName);
        }

        internal static Bitmap RenderTrayIconBitmap(Bitmap fallbackSource, int iconSize, Stream embeddedStream)
        {
            int size = Math.Max(16, Math.Min(64, iconSize));
            var small = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            try
            {
                using (Graphics g = Graphics.FromImage(small))
                {
                    g.Clear(Color.Transparent);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                    if (embeddedStream != null)
                    {
                        try
                        {
                            using (var bow = new Bitmap(embeddedStream))
                            {
                                var bounds = new Rectangle(0, 0, bow.Width, bow.Height);
                                g.DrawImage(bow, TrayIconDestination(bounds, size, size), bounds, GraphicsUnit.Pixel);
                            }
                            return small;
                        }
                        catch (ArgumentException) { }
                        catch (ExternalException) { }
                        catch (IOException) { }
                        catch (OutOfMemoryException) { } // GDI+ can report invalid image data as out of memory.
                        g.Clear(Color.Transparent);
                    }

                    if (fallbackSource == null)
                        throw new ArgumentNullException("fallbackSource");
                    Rectangle head = HeadCropBounds(fallbackSource);
                    g.DrawImage(fallbackSource, TrayIconDestination(head, size, size - 2), head, GraphicsUnit.Pixel);
                }
                return small;
            }
            catch
            {
                small.Dispose();
                throw;
            }
        }

        private static Rectangle TrayIconDestination(Rectangle source, int canvasSize, int maxSide)
        {
            float scale = Math.Min((float)maxSide / source.Width, (float)maxSide / source.Height);
            int width = Math.Max(1, (int)Math.Round(source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(source.Height * scale));
            return new Rectangle((canvasSize - width) / 2, (canvasSize - height) / 2, width, height);
        }

        private Bitmap SelectTraySource()
        {
            if (artwork != null)
                return artwork.Sprite;
            if (motionPack != null)
            {
                int wave = motionPack.IndexOf("07-high-five");
                if (wave >= 0)
                    return motionPack.Actions[wave].FrameAt(0);
            }
            return motion.Action.FrameAt(0);
        }

        private static Rectangle HeadCropBounds(Bitmap source)
        {
            Rectangle full = OpaqueBounds(source, 0, source.Height);
            if (full.Width <= 0 || full.Height <= 0)
                return new Rectangle(0, 0, source.Width, source.Height);
            int headHeight = Math.Max(1, (int)Math.Round(full.Height * 0.56));
            Rectangle head = OpaqueBounds(source, full.Top, Math.Min(source.Height, full.Top + headHeight));
            return head.Width > 0 && head.Height > 0 ? head : full;
        }

        private static Rectangle OpaqueBounds(Bitmap bitmap, int topLimit, int bottomLimit)
        {
            int minX = bitmap.Width, minY = bottomLimit, maxX = -1, maxY = -1;
            for (int y = Math.Max(0, topLimit); y < Math.Min(bitmap.Height, bottomLimit); y++)
            {
                for (int x = 0; x < bitmap.Width; x++)
                {
                    if (bitmap.GetPixel(x, y).A > 16)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            return maxX >= minX && maxY >= minY
                ? new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1)
                : Rectangle.Empty;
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
                    layout.DrawBubble(graphics, BubbleText);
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
                temporaryBubbleRemainingMs = Math.Max(0, temporaryBubbleUntil - now),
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
            if (pressing)
                FinishPress(lastPressedPoint, false);
            pollTimer.Dispose();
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
        private static extern IntPtr SetCapture(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetCapture();
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern bool TrackMouseEvent(ref MouseTrack track);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")]
        private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);
        [DllImport("user32.dll")]
        private static extern IntPtr SetCursor(IntPtr hCursor);
    }
}
