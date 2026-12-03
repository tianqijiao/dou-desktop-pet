using System;
using System.Drawing;
using System.IO;

namespace DouDesktopPet
{
    internal static class MotionSelfTest
    {
        internal static void Verify(MotionPack pack)
        {
            int frameCount = 0;
            using (var surface = new LayeredSurface(new Size(260, 260)))
            {
                foreach (MotionAction action in pack.Actions)
                {
                    long boundary = 0;
                    for (int i = 0; i < action.DurationsMs.Length; i++)
                    {
                        if (action.SequenceAt(boundary) != i ||
                            action.SequenceAt(boundary + action.DurationsMs[i] - 1) != i ||
                            action.SequenceAt((long)action.CycleDurationMs * 1000000 + boundary) != i)
                            throw new InvalidDataException("Frame timing boundary failed for " + action.Id);
                        boundary += action.DurationsMs[i];
                    }
                    if (action.SequenceAt(boundary) != 0)
                        throw new InvalidDataException("Motion cycle did not wrap for " + action.Id);
                    foreach (Bitmap frame in action.Frames)
                    {
                        AlphaPixels source = AlphaPixels.Measure(frame);
                        using (Graphics graphics = Graphics.FromImage(surface.Bitmap))
                        {
                            graphics.Clear(Color.Transparent);
                            graphics.DrawImageUnscaled(frame, 2, 2);
                        }
                        AlphaPixels output = AlphaPixels.Measure(surface.Bitmap);
                        if (source.Partial != output.Partial || source.Opaque != output.Opaque ||
                            output.Clear != source.Clear + 260 * 260 - 256 * 256 || output.InvalidPremultiply != 0)
                            throw new InvalidDataException("A motion frame did not preserve alpha in the DIB.");
                        VerifyDisplaySizes(frame);
                        frameCount++;
                    }
                }
            }

            int runIndex = pack.IndexOf("05-run");
            if (Path.GetFileName(pack.DirectoryPath) == "20261125-q225-polished" &&
                (frameCount != 273 || pack.Actions.Length != 8 || runIndex < 0 || pack.Actions[runIndex].Frames.Length != 64))
                throw new InvalidDataException("The polished fixture requires 8 actions, 273 atlas frames and a 64-frame run.");

            var playback = new MotionPlayback(pack);
            DateTimeOffset utc = DateTimeOffset.UtcNow;
            string[] states = { "idle", "thinking", "working", "waiting_user", "responded", "disconnected",
                "error", "missing", "stale", "invalid", "unreadable" };
            string[] ids = { "01-knee-blink", "03-thinking", "04-notes", "06-listen", "08-memo", "06-listen",
                "06-listen", "01-knee-blink", "02-stretch", "06-listen", "06-listen" };
            for (int i = 0; i < states.Length; i++)
            {
                string state = states[i];
                playback.Follow(new PetStatus(state, ""), utc, 1000);
                if (playback.ActionIndex != Math.Max(0, pack.IndexOf(ids[i])) ||
                    playback.ActionIndex != pack.ActionForState(state) || playback.Elapsed(1000) != 0)
                    throw new InvalidDataException("State selection failed for " + state);
            }
            int first = playback.ActionIndex;
            for (int i = 0; i < pack.Actions.Length; i++)
                playback.Next(2000 + i);
            if (playback.ActionIndex != first || playback.Mode != "selected")
                throw new InvalidDataException("Manual preview did not cycle through every action.");
            playback.FollowStatus(new PetStatus("working", ""), utc, 3000);
            if (playback.Mode != "selected" || playback.ActionIndex != first)
                throw new InvalidDataException("A status update interrupted manual preview.");
            playback.ToggleCycle(4000);
            int dwell = Math.Max(4000, Math.Min(12000, playback.Action.CycleDurationMs * 2));
            if (playback.Update(4000 + dwell - 1) || !playback.Update(4000 + dwell) ||
                playback.ActionIndex != (first + 1) % pack.Actions.Length)
                throw new InvalidDataException("Automatic preview switched at the wrong time.");
            playback.Follow(new PetStatus("thinking", ""), utc, 20000);
            if (playback.Mode != "follow-state" || playback.ActionIndex != pack.ActionForState("thinking"))
                throw new InvalidDataException("Follow-state mode could not be restored.");
            VerifyStatePlayback(pack, utc);

            // The pack keeps decoded frames, not open atlas or manifest file handles.
            foreach (string path in Directory.GetFiles(pack.DirectoryPath, "*.png", SearchOption.AllDirectories))
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            using (new FileStream(Path.Combine(pack.DirectoryPath, "motions.json"), FileMode.Open,
                FileAccess.Read, FileShare.None)) { }
            Console.WriteLine("Motion self-test passed: {0} atlas frames at 128/192/256 px, InvalidPremultiply=0, " +
                "exact frame/loop boundaries, state mapping, timed greetings and memos, interaction restore and released file handles.",
                frameCount);
        }

        private static void VerifyStatePlayback(MotionPack pack, DateTimeOffset utc)
        {
            var player = new MotionPlayback(pack);
            var working = new PetStatus("working", "", utc, "PreToolUse", 1, 1);
            int idle = pack.ActionForState("idle");
            player.Follow(working, utc, 0);
            if (pack.IndexOf("04-notes") >= 0 && player.Action.Id != "04-notes")
                throw new InvalidDataException("Single-tool work did not select notes.");
            if (pack.IndexOf("05-run") >= 0)
            {
                foreach (PetStatus busy in new[] { new PetStatus("working", "", utc, "PreToolUse", 2, 1),
                    new PetStatus("working", "", utc, "PreToolUse", 1, 2) })
                {
                    player.FollowStatus(busy, utc, 10);
                    if (player.Action.Id != "05-run")
                        throw new InvalidDataException("Concurrent work did not select run.");
                    player.FollowStatus(working, utc, 20);
                    if (player.ActionIndex != pack.ActionForState("working"))
                        throw new InvalidDataException("Returning to one tool did not restore notes.");
                }
            }
            if (pack.IndexOf("08-memo") >= 0)
            {
                var reply = new PetStatus("responded", "", utc, "Stop");
                player.Follow(reply, utc, 0);
                int cycle = player.Action.CycleDurationMs;
                foreach (int t in new[] { 0, cycle - 1, cycle, 2 * cycle - 1 })
                {
                    player.FollowStatus(reply, utc.AddMilliseconds(t), t);
                    player.Update(t);
                    if (player.Action.Id != "08-memo" || player.Elapsed(t) != t)
                        throw new InvalidDataException("The memo did not play its two complete cycles.");
                }
                player.Update(2 * cycle);
                player.FollowStatus(reply, utc.AddMilliseconds(2 * cycle), 2 * cycle + 1);
                if (player.ActionIndex != idle || player.Elapsed(2 * cycle + 1) != 1)
                    throw new InvalidDataException("The completed memo restarted on an unchanged reply.");
            }
            if (pack.IndexOf("07-high-five") < 0)
                return;
            var start = new PetStatus("idle", "", utc, "SessionStart");
            player.Follow(start, utc, 0);
            int wave = pack.Actions[pack.IndexOf("07-high-five")].CycleDurationMs;
            int end = Math.Min(wave, 10001);
            if (player.Action.Id != "07-high-five" || player.Update(end - 1) ||
                !player.Update(end) || player.ActionIndex != idle)
                throw new InvalidDataException("SessionStart greeting did not complete at the expected time.");
            player.FollowStatus(start, utc.AddMilliseconds(end), end);
            if (player.ActionIndex != idle)
                throw new InvalidDataException("Polling replayed a completed greeting.");
            player.Follow(start, utc.AddSeconds(10), 100);
            if (player.Action.Id != "07-high-five" || !player.Update(101) || player.ActionIndex != idle)
                throw new InvalidDataException("Greeting freshness did not end after ten seconds.");
            player.Follow(start, utc.AddSeconds(11), 0);
            if (player.ActionIndex != idle)
                throw new InvalidDataException("An expired SessionStart replayed its greeting.");
            player.FollowStatus(new PetStatus("idle", "", utc.AddSeconds(12), "SessionStart"), utc.AddSeconds(12), 100);
            if (player.Action.Id != "07-high-five")
                throw new InvalidDataException("A fresh SessionStart while idle did not greet.");

            foreach (string mode in new[] { "follow-state", "selected", "cycle" })
            {
                player.Follow(working, utc, 0);
                if (mode == "selected") player.Next(0);
                if (mode == "cycle") player.ToggleCycle(0);
                int original = player.ActionIndex;
                player.Interact(150);
                player.FollowStatus(working, utc, 151);
                player.Update(150 + wave - 1);
                if (!player.Interacting || player.Action.Id != "07-high-five" || player.Mode != mode)
                    throw new InvalidDataException("Click interrupted the original mode or ended early.");
                player.Update(150 + wave);
                if (player.Interacting || player.Mode != mode || player.ActionIndex != original ||
                    player.Elapsed(150 + wave) != 150)
                    throw new InvalidDataException("Click did not restore the original frame clock and mode.");
            }
            player.Follow(working, utc, 0);
            player.Interact(10);
            player.FollowStatus(new PetStatus("thinking", ""), utc, 20);
            player.Update(10 + wave);
            if (player.ActionIndex != pack.ActionForState("thinking") || player.Elapsed(10 + wave) != 0)
                throw new InvalidDataException("A state update during a click was lost.");
        }

        internal static void VerifyDisplaySizes(Bitmap sprite)
        {
            foreach (int size in new[] { 128, 192, 256 })
            {
                var layout = new PetLayout(size, sprite.Size);
                using (var surface = new LayeredSurface(layout.WindowSize))
                {
                    using (Graphics g = Graphics.FromImage(surface.Bitmap))
                    {
                        g.Clear(Color.Transparent);
                        PetArtwork.DrawSprite(g, sprite, layout.Sprite);
                    }
                    AlphaPixels output = AlphaPixels.Measure(surface.Bitmap);
                    if (output.InvalidPremultiply != 0 || output.Partial + output.Opaque == 0 || output.Clear == 0 ||
                        Math.Max(layout.Sprite.Width, layout.Sprite.Height) != size)
                        throw new InvalidDataException("Invalid scaled DIB at " + size + " px; InvalidPremultiply=" +
                            output.InvalidPremultiply);
                }
            }
        }

        internal static void VerifyPreferences(string directory)
        {
            foreach (int size in new[] { 128, 192, 256 })
            {
                var layout = new PetLayout(size, new Size(256, 256));
                var window = new Rectangle(Point.Empty, layout.WindowSize);
                using (var surface = new LayeredSurface(layout.WindowSize))
                using (Graphics g = Graphics.FromImage(surface.Bitmap))
                using (var font = new Font("Microsoft YaHei UI", layout.MenuFontSize, GraphicsUnit.Pixel))
                {
                    string label = "尺寸：" + size + "px（点击切换）";
                    SizeF text = g.MeasureString(label, font);
                    foreach (Point corner in new[] { Point.Empty, new Point(window.Right, window.Bottom) })
                    {
                        Rectangle menu = layout.MenuAt(corner);
                        if (!window.Contains(menu) || menu.Height != 6 * layout.RowHeight ||
                            text.Width > menu.Width - 14 || text.Height > layout.RowHeight)
                            throw new InvalidDataException("The menu or its size label was clipped at " + size + " px.");
                    }
                }
            }
            string path = Path.Combine(directory, "preferences.json");
            try
            {
                ExpectDefaults(PetPreferences.Load(directory));
                var prefs = new PetPreferences { DisplaySize = 128, BubbleVisible = false, Location = new Point(-20, 35) };
                if (!prefs.Save(directory))
                    throw new IOException("Could not create preferences.");
                using (var previous = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    prefs.DisplaySize = 256;
                    if (!prefs.Save(directory))
                        throw new IOException("Could not replace preferences while an old reader was open.");
                }
                PetPreferences restored = PetPreferences.Load(directory);
                if (restored.DisplaySize != 256 || restored.Location != prefs.Location || restored.BubbleVisible)
                    throw new InvalidDataException("Preferences did not round-trip.");
                foreach (string bad in new[] { "{", "[]", "{\"schemaVersion\":2}", "{\"displaySize\":33}",
                    new string(' ', 4100) })
                {
                    File.WriteAllText(path, bad);
                    ExpectDefaults(PetPreferences.Load(directory));
                }
                var small = new PetLayout(128, new Size(256, 256));
                var large = new PetLayout(256, new Size(256, 256));
                Point origin = new Point(-200, 75);
                Point moved = small.AnchorTo(origin, large);
                if (origin != large.AnchorTo(moved, small) ||
                    origin.Y + small.Sprite.Bottom != moved.Y + large.Sprite.Bottom ||
                    origin.X + small.WindowSize.Width / 2 != moved.X + large.WindowSize.Width / 2)
                    throw new InvalidDataException("Resizing moved the feet anchor.");
                Rectangle work = new Rectangle(-1920, -240, 1920, 1040);
                Point clamped = large.Clamp(new Point(Int32.MaxValue, Int32.MinValue), work);
                if (!work.Contains(new Rectangle(clamped, large.WindowSize)))
                    throw new InvalidDataException("An off-screen location did not return to the working area.");
            }
            finally { File.Delete(path); }
            Console.WriteLine("Preferences: atomic replacement, defaults, corrupt files, feet anchor and clamp verified.");
        }

        private static void ExpectDefaults(PetPreferences actual)
        {
            if (actual.DisplaySize != 192 || !actual.BubbleVisible || actual.Location.HasValue)
                throw new InvalidDataException("Missing or damaged preferences did not restore defaults.");
        }
    }
}
