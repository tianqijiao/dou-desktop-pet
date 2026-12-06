using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("兜学姐")]
[assembly: AssemblyDescription("WorkBuddy 本地状态桌宠")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace DouDesktopPet
{
    internal static class Program
    {
        private const int ShutdownTimeoutMs = 6500;

        [STAThread]
        private static int Main(string[] args)
        {
            Options options;
            try
            {
                options = Options.Parse(args);
            }
            catch (ArgumentException ex)
            {
                ConnectConsole();
                Console.Error.WriteLine(ex.Message);
                PrintUsage();
                return 2;
            }
            catch (NotSupportedException ex)
            {
                ConnectConsole();
                Console.Error.WriteLine(ex.Message);
                return 2;
            }

            if (options.Command != Command.Show)
                ConnectConsole();
            try
            {
                switch (options.Command)
                {
                    case Command.Help:
                        PrintUsage();
                        return 0;
                    case Command.Validate:
                        return Validate(options);
                    case Command.SelfTest:
                        SelfTest(options);
                        return 0;
                    case Command.Shutdown:
                        return RequestShutdown(new InstanceNames(options.StateDirectory));
                    default:
                        return Show(options);
                }
            }
            catch (Exception ex)
            {
                if (options.Command == Command.Show)
                {
                    try
                    {
                        Directory.CreateDirectory(options.StateDirectory);
                        File.AppendAllText(Path.Combine(options.StateDirectory, "startup-error.log"),
                            DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + " " + ex + Environment.NewLine,
                            new UTF8Encoding(false));
                    }
                    catch { }
                    MessageBox.Show("兜学姐启动失败：" + ex.Message +
                        "\n\n可重新安装修复，或查看状态目录中的 startup-error.log。",
                        "兜学姐桌宠", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                    Console.Error.WriteLine("DouDesktopPet: " + ex.Message);
                return 1;
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("DouDesktopPet.exe [--image <png> | --motion-pack <dir>] [--state-dir <dir>]");
            Console.WriteLine("                 [--size <128|192|256>] [--stale-seconds <seconds>]");
            Console.WriteLine("                 [--validate | --self-test | --shutdown | --help]");
        }

        private static int Show(Options options)
        {
            Directory.CreateDirectory(options.StateDirectory);
            var names = new InstanceNames(options.StateDirectory);
            using (var instance = new Mutex(false, names.Mutex))
            using (var sizes = new DisplaySizeRequests(names.SizeRequests))
            {
                if (!AcquireMutex(instance, 0))
                {
                    if (options.DisplaySize.HasValue)
                        sizes.Send(options.DisplaySize.Value);
                    try
                    {
                        using (EventWaitHandle wake = EventWaitHandle.OpenExisting(names.WakeEvent))
                            wake.Set();
                    }
                    catch (WaitHandleCannotBeOpenedException) { }
                    catch (UnauthorizedAccessException) { }
                    return 0;
                }
                try
                {
                    using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, names.StopEvent))
                    using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, names.WakeEvent))
                    {
                        stop.Reset();
                        wake.Reset();
                        using (PetArtwork artwork = options.MotionPack == null ? PetArtwork.Load(options.Image) : null)
                        using (MotionPack motions = options.MotionPack != null ? MotionPack.Load(options.MotionPack) : null)
                        using (var window = new PetWindow(artwork, motions,
                            new StatusFile(options.StateDirectory, options.StaleAfter), options.StateDirectory, stop,
                            options.DisplaySize, sizes, wake))
                        {
                            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                            if (!stop.WaitOne(0))
                            {
                                window.ShowPet();
                                Application.Run();
                            }
                        }
                    }
                }
                finally
                {
                    instance.ReleaseMutex();
                }
            }
            return 0;
        }

        private static int RequestShutdown(InstanceNames names)
        {
            Mutex instance;
            try { instance = Mutex.OpenExisting(names.Mutex); }
            catch (WaitHandleCannotBeOpenedException) { return 0; }

            using (instance)
            {
                var timeout = Stopwatch.StartNew();
                while (timeout.ElapsedMilliseconds < ShutdownTimeoutMs)
                {
                    if (AcquireMutex(instance, 0))
                    {
                        instance.ReleaseMutex();
                        return 0;
                    }

                    EventWaitHandle stop;
                    try { stop = EventWaitHandle.OpenExisting(names.StopEvent); }
                    catch (WaitHandleCannotBeOpenedException)
                    {
                        Thread.Sleep(25);
                        continue;
                    }

                    using (stop)
                        stop.Set();
                    int remaining = Math.Max(0, ShutdownTimeoutMs - (int)timeout.ElapsedMilliseconds);
                    if (AcquireMutex(instance, remaining))
                    {
                        instance.ReleaseMutex();
                        return 0;
                    }
                    break;
                }
            }
            Console.Error.WriteLine("The selected desktop pet did not exit within the timeout.");
            return 1;
        }

        private static bool AcquireMutex(Mutex mutex, int milliseconds)
        {
            try { return mutex.WaitOne(milliseconds); }
            catch (AbandonedMutexException) { return true; }
        }

        private static int Validate(Options options)
        {
            if (options.MotionPack == null)
            {
                using (PetArtwork artwork = PetArtwork.Load(options.Image))
                    PrintImageInfo(artwork);
            }
            else
            {
                using (MotionPack pack = MotionPack.Load(options.MotionPack))
                    PrintMotionInfo(pack);
            }

            PetStatus status = new StatusFile(options.StateDirectory, options.StaleAfter).Read(DateTimeOffset.UtcNow);
            Console.WriteLine("status: " + status.State);
            return status.State == "invalid" || status.State == "unreadable" ? 1 : 0;
        }

        private static void PrintImageInfo(PetArtwork artwork)
        {
            Console.WriteLine("PNG: {0}x{1}; sprite: {2}x{3}; alpha pixels clear={4}, partial={5}, opaque={6}",
                artwork.SourceSize.Width, artwork.SourceSize.Height, artwork.Sprite.Width, artwork.Sprite.Height,
                artwork.Alpha.Clear, artwork.Alpha.Partial, artwork.Alpha.Opaque);
        }

        private static void PrintMotionInfo(MotionPack pack)
        {
            Console.WriteLine("Motion pack: {0}; {1} actions; 256x256 premultiplied frames", pack.DirectoryPath,
                pack.Actions.Length);
            foreach (MotionAction action in pack.Actions)
                Console.WriteLine("  {0}: {1}; atlas frames={2}; sequence={3}; cycle={4} ms",
                    action.Id, action.Name, action.Frames.Length, action.FrameIndices.Length, action.CycleDurationMs);
        }

        private static void SelfTest(Options options)
        {
            if (options.MotionPack != null)
            {
                using (MotionPack pack = MotionPack.Load(options.MotionPack))
                {
                    PrintMotionInfo(pack);
                    MotionSelfTest.Verify(pack);
                }
            }
            else
            {
                using (PetArtwork artwork = PetArtwork.Load(options.Image))
                using (var surface = new LayeredSurface(new Size(artwork.Sprite.Width + 4, artwork.Sprite.Height + 4)))
                {
                    PrintImageInfo(artwork);
                    using (Graphics graphics = Graphics.FromImage(surface.Bitmap))
                    {
                        graphics.Clear(Color.Transparent);
                        graphics.DrawImageUnscaled(artwork.Sprite, 2, 2);
                    }
                    AlphaPixels frame = AlphaPixels.Measure(surface.Bitmap);
                    if (frame.Clear < artwork.Alpha.Clear || frame.Partial != artwork.Alpha.Partial ||
                        frame.Opaque != artwork.Alpha.Opaque || frame.InvalidPremultiply != 0)
                        throw new InvalidDataException("The premultiplied DIB did not preserve sprite alpha.");
                    MotionSelfTest.VerifyDisplaySizes(artwork.Sprite);
                }
                Console.WriteLine("DIB: transparency and premultiplied pixels verified without opening a window.");
            }

            string directory = Path.Combine(Path.GetTempPath(), "DouDesktopPet-self-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string statusPath = Path.Combine(directory, "status.json");
            string replacement = Path.Combine(directory, "status.test-replacement");
            string opaqueImage = Path.Combine(directory, "opaque.test.png");
            try
            {
                MotionSelfTest.VerifyPreferences(directory);
                var now = new DateTimeOffset(2026, 11, 17, 9, 18, 30, TimeSpan.Zero);
                var reader = new StatusFile(directory, TimeSpan.FromSeconds(120));
                ExpectStatus(reader, now, "missing", PetDialogue.QuietIdle);
                foreach (string state in new[] { "idle", "thinking", "working", "waiting_user", "responded", "disconnected", "error" })
                {
                    WriteExample(statusPath, state, now.ToString("o", CultureInfo.InvariantCulture));
                    ExpectStatus(reader, now, state, "测试状态");
                }

                using (var old = new FileStream(statusPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    WriteExample(replacement, "responded", "2026-11-17T09:18:30Z");
                    File.Replace(replacement, statusPath, null, true);
                    ExpectStatus(reader, now, "responded", "测试状态");
                }
                ExpectStatus(reader, now.AddSeconds(120), "stale", "歇一会儿，随时等你发号施令~");

                PetStatus counted = reader.Read(now);
                if (counted.Event != "SelfTest" || counted.ActiveSessionCount != 2 || counted.ActiveToolCount != 3)
                    throw new InvalidDataException("Optional event metadata was lost.");
                File.WriteAllText(statusPath, new JavaScriptSerializer().Serialize(new
                {
                    schemaVersion = 1, state = "working", message = "测试状态",
                    updatedAt = "2026-11-17T09:18:30Z", source = "workbuddy-hook"
                }));
                PetStatus legacy = reader.Read(now);
                if (legacy.State != "working" || legacy.Event != null || legacy.ActiveSessionCount != 0 ||
                    legacy.ActiveToolCount != 0)
                    throw new InvalidDataException("Legacy status without optional fields was rejected.");

                var invalidJson = new[] { "", "{\"schemaVersion\":", "[]", "{\"schemaVersion\":2}",
                    "{\"schemaVersion\":1,\"message\":\"\\uZZZZ\"}" };
                foreach (string data in invalidJson)
                {
                    File.WriteAllText(statusPath, data);
                    ExpectStatus(reader, now, "invalid", "状态有点迷糊，歇会儿等你叫我~");
                }
                File.WriteAllBytes(statusPath, new byte[] { 0xc0, 0xaf });
                ExpectStatus(reader, now, "invalid");
                File.WriteAllText(statusPath, new string(' ', 20000));
                ExpectStatus(reader, now, "invalid");
                WriteExample(statusPath, "success", "2026-11-17T09:18:30Z");
                ExpectStatus(reader, now, "invalid");
                WriteExample(statusPath, "working", "2026-11-17T10:18:30+01:00");
                ExpectStatus(reader, now, "invalid");
                WriteExample(statusPath, "thinking", "2026-11-17T09:18:30.123Z");
                using (var locked = new FileStream(statusPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    ExpectStatus(reader, now, "unreadable", "状态文件正忙，等会儿再看~");
                ExpectStatus(reader, now, "thinking", "测试状态");
                File.Delete(statusPath);
                ExpectStatus(reader, now, "missing");

                using (var bitmap = new Bitmap(8, 8, PixelFormat.Format32bppArgb))
                {
                    using (Graphics graphics = Graphics.FromImage(bitmap))
                        graphics.Clear(Color.White);
                    bitmap.Save(opaqueImage, ImageFormat.Png);
                }
                bool rejected = false;
                try { using (PetArtwork ignored = PetArtwork.Load(opaqueImage)) { } }
                catch (InvalidDataException) { rejected = true; }
                if (!rejected)
                    throw new InvalidDataException("An opaque PNG was accepted.");
            }
            finally
            {
                File.Delete(statusPath);
                File.Delete(replacement);
                File.Delete(opaqueImage);
                Directory.Delete(directory);
            }
            Console.WriteLine("Self-test passed: opaque PNG rejection, 7 states, extra fields, atomic replacement, " +
                "staleness, missing, malformed and locked status, and recovery.");
        }

        private static void WriteExample(string path, string state, string timestamp)
        {
            var data = new
            {
                schemaVersion = 1, state = state, message = "测试状态", updatedAt = timestamp,
                source = "self-test", @event = "SelfTest", activeSessionCount = 2, activeToolCount = 3
            };
            File.WriteAllText(path, new JavaScriptSerializer().Serialize(data), new UTF8Encoding(false));
        }

        private static void ExpectStatus(StatusFile reader, DateTimeOffset now, string expected, string message = null)
        {
            PetStatus actual = reader.Read(now);
            if (actual.State != expected || (message != null && actual.Message != message))
                throw new InvalidDataException("Expected status '" + expected + "', received '" + actual.State + "'.");
        }

        private static void ConnectConsole()
        {
            const int StdOutput = -11;
            IntPtr output = GetStdHandle(StdOutput);
            if (output == IntPtr.Zero || output == new IntPtr(-1))
                AttachConsole(uint.MaxValue);
            // Redirected validation logs use UTF-8, while an attached terminal keeps its own encoding.
            uint mode;
            if (!GetConsoleMode(GetStdHandle(StdOutput), out mode))
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
                    { AutoFlush = true });
            const int StdError = -12;
            if (!GetConsoleMode(GetStdHandle(StdError), out mode))
                Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false))
                    { AutoFlush = true });
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetStdHandle(int handle);

        [DllImport("kernel32.dll")]
        private static extern bool GetConsoleMode(IntPtr handle, out uint mode);

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(uint processId);

        private enum Command { Show, Validate, SelfTest, Shutdown, Help }

        private sealed class Options
        {
            internal Command Command;
            internal string Image;
            internal string MotionPack;
            internal string StateDirectory;
            internal int? DisplaySize;
            internal TimeSpan StaleAfter = TimeSpan.FromSeconds(120);

            internal static Options Parse(string[] args)
            {
                var options = new Options();
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
                string packagedImage = Path.Combine(root, @"art\motions\standing.png");
                options.Image = File.Exists(packagedImage) ? packagedImage :
                    Path.Combine(root, @"art\series-01-classic\motion-pack\standing.png");
                options.StateDirectory = Path.Combine(root, "state");
                bool imageSelected = false;
                for (int i = 0; i < args.Length; i++)
                {
                    string option = args[i];
                    switch (option)
                    {
                        case "--image":
                            options.Image = Path.GetFullPath(NextValue(args, ref i));
                            imageSelected = true;
                            break;
                        case "--motion-pack":
                            options.MotionPack = Path.GetFullPath(NextValue(args, ref i));
                            break;
                        case "--state-dir":
                            options.StateDirectory = Path.GetFullPath(NextValue(args, ref i));
                            break;
                        case "--size":
                            int pixels;
                            if (!Int32.TryParse(NextValue(args, ref i), NumberStyles.None, CultureInfo.InvariantCulture,
                                out pixels) || !PetPreferences.SupportsSize(pixels))
                                throw new ArgumentException("--size requires 128, 192 or 256.");
                            options.DisplaySize = pixels;
                            break;
                        case "--stale-seconds":
                            int seconds;
                            if (!Int32.TryParse(NextValue(args, ref i), NumberStyles.None, CultureInfo.InvariantCulture,
                                out seconds) || seconds <= 0)
                                throw new ArgumentException("--stale-seconds requires a positive whole number.");
                            options.StaleAfter = TimeSpan.FromSeconds(seconds);
                            break;
                        case "--validate": options.SetCommand(Command.Validate); break;
                        case "--self-test": options.SetCommand(Command.SelfTest); break;
                        case "--shutdown": options.SetCommand(Command.Shutdown); break;
                        case "--help": options.SetCommand(Command.Help); break;
                        default: throw new ArgumentException("Unrecognized argument: " + option);
                    }
                }
                if (imageSelected && options.MotionPack != null)
                    throw new ArgumentException("Choose --image or --motion-pack, not both.");
                return options;
            }

            private static string NextValue(string[] args, ref int i)
            {
                string name = args[i];
                if (i + 1 >= args.Length || String.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException(name + " requires a value.");
                return args[++i];
            }

            private void SetCommand(Command command)
            {
                if (Command != Command.Show)
                    throw new ArgumentException("Choose only one command mode.");
                Command = command;
            }
        }

        private sealed class InstanceNames
        {
            internal readonly string Mutex;
            internal readonly string StopEvent;
            internal readonly string WakeEvent;
            internal readonly string SizeRequests;

            internal InstanceNames(string stateDirectory)
            {
                string path = Path.GetFullPath(stateDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                byte[] hash;
                using (SHA256 sha = SHA256.Create())
                    hash = sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToUpperInvariant()));
                string prefix = @"Local\DouDesktopPet." + BitConverter.ToString(hash).Replace("-", "");
                Mutex = prefix + ".instance";
                StopEvent = prefix + ".shutdown";
                WakeEvent = prefix + ".wake";
                SizeRequests = prefix + ".display-size";
            }
        }
    }

    // The singleton and its CLI callers share one aligned integer per state directory.
    // The event also delivers repeated requests for the same size after a menu change.
    internal sealed class DisplaySizeRequests : IDisposable
    {
        private readonly MemoryMappedFile mapping;
        private readonly MemoryMappedViewAccessor value;
        private readonly EventWaitHandle changed;

        internal DisplaySizeRequests(string name)
        {
            mapping = MemoryMappedFile.CreateOrOpen(name, sizeof(int), MemoryMappedFileAccess.ReadWrite);
            try
            {
                value = mapping.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.ReadWrite);
                changed = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".changed");
            }
            catch { Dispose(); throw; }
        }

        internal void Send(int size)
        {
            value.Write(0, size);
            changed.Set();
        }

        internal int? Take()
        {
            if (!changed.WaitOne(0))
                return null;
            int size = value.ReadInt32(0);
            return PetPreferences.SupportsSize(size) ? (int?)size : null;
        }

        public void Dispose()
        {
            if (changed != null) changed.Dispose();
            if (value != null) value.Dispose();
            mapping.Dispose();
        }
    }
}
