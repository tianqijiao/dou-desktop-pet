using System;
using System.Drawing;
using System.Drawing.Imaging;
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
            string[] ids = { "01-knee-blink", "03-thinking", "04-notes", "06-listen", "07-high-five", "06-listen",
                "06-listen", "01-knee-blink", "02-stretch", "06-listen", "06-listen" };
            for (int i = 0; i < states.Length; i++)
            {
                string state = states[i];
                playback.Follow(new PetStatus(state, ""), utc, 1000);
                int expected = pack.IndexOf(ids[i]);
                if (state == "responded" && expected < 0)
                    expected = pack.IndexOf("08-memo");
                if (expected < 0)
                    expected = pack.IndexOf("01-knee-blink");
                if (playback.ActionIndex != Math.Max(0, expected) ||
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
            VerifyDialogue();
            VerifyTrayIcon(pack);

            // The pack keeps decoded frames, not open atlas or manifest file handles.
            foreach (string path in Directory.GetFiles(pack.DirectoryPath, "*.png", SearchOption.AllDirectories))
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            using (new FileStream(Path.Combine(pack.DirectoryPath, "motions.json"), FileMode.Open,
                FileAccess.Read, FileShare.None)) { }
            Console.WriteLine("Motion self-test passed: {0} atlas frames at 128/192/256 px, InvalidPremultiply=0, " +
                "exact frame/loop boundaries, state mapping, completion sequences, idle and work activity, interaction restore, dialogue and released file handles.",
                frameCount);
        }

        private static void VerifyTrayIcon(MotionPack pack)
        {
            Bitmap fallbackSource = pack.Actions[0].FrameAt(0);
            using (Bitmap icon = PetWindow.RenderTrayIconBitmap(fallbackSource, 24, null))
                VerifyTrayIconBitmap(icon, 24, "head crop fallback", false);

            using (var invalid = new MemoryStream(new byte[] { 1, 2, 3, 4 }))
            using (Bitmap icon = PetWindow.RenderTrayIconBitmap(fallbackSource, 24, invalid))
                VerifyTrayIconBitmap(icon, 24, "invalid PNG fallback", false);

            using (var stream = new MemoryStream())
            {
                using (var sample = new Bitmap(8, 6, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(sample))
                    {
                        g.Clear(Color.Transparent);
                        g.FillRectangle(Brushes.Orange, 2, 2, 4, 2);
                    }
                    sample.Save(stream, ImageFormat.Png);
                }
                stream.Position = 0;
                using (Bitmap icon = PetWindow.RenderTrayIconBitmap(null, 24, stream))
                    VerifyTrayIconBitmap(icon, 24, "in-memory PNG", true);
            }

            using (Stream stream = PetWindow.OpenEmbeddedTrayBowStream())
            {
                if (stream == null)
                    return;
                foreach (int size in new[] { 16, 24, 32 })
                {
                    stream.Position = 0;
                    using (Bitmap icon = PetWindow.RenderTrayIconBitmap(null, size, stream))
                        VerifyTrayIconBitmap(icon, size, "embedded PNG", true);
                }
            }
        }

        private static void VerifyTrayIconBitmap(Bitmap icon, int size, string scenario, bool checkCorners)
        {
            if (icon.Width != size || icon.Height != size)
                throw new InvalidDataException("Incorrect tray icon dimensions for " + scenario + ".");
            AlphaPixels pixels = AlphaPixels.Measure(icon);
            if (pixels.InvalidPremultiply != 0 || pixels.Opaque + pixels.Partial == 0 || pixels.Clear == 0)
                throw new InvalidDataException("Invalid tray icon alpha for " + scenario + ".");
            int last = size - 1;
            if (checkCorners && (icon.GetPixel(0, 0).A != 0 || icon.GetPixel(last, 0).A != 0 ||
                icon.GetPixel(0, last).A != 0 || icon.GetPixel(last, last).A != 0))
                throw new InvalidDataException("Tray icon corners are not transparent for " + scenario + ".");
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
                    player = new MotionPlayback(pack);
                    player.Follow(working, utc, 0);
                    player.FollowStatus(busy, utc, 10);
                    if (player.Action.Id != "05-run")
                        throw new InvalidDataException("Concurrent work did not select run.");
                    player.FollowStatus(working, utc, 20);
                    if (player.Action.Id != "05-run" || player.Elapsed(20) != 10)
                        throw new InvalidDataException("Returning to one tool interrupted the current work action.");
                }
            }
            int waveIndex = pack.IndexOf("07-high-five");
            VerifyCompletionSequence(pack, utc, idle);
            VerifyIdleActivity(pack, utc);
            VerifyWorkInterleaving(pack, utc);
            if (waveIndex < 0)
                return;
            player = new MotionPlayback(pack);
            var start = new PetStatus("idle", "", utc, "SessionStart");
            player.Follow(start, utc, 0);
            int wave = pack.Actions[waveIndex].CycleDurationMs;
            int end = Math.Min(wave, 10000);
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
                player = new MotionPlayback(pack);
                player.Follow(new PetStatus("waiting_user", ""), utc, 0);
                if (mode == "selected") player.Next(0);
                if (mode == "cycle") player.ToggleCycle(0);
                int original = player.ActionIndex;
                long now = 0;
                long originalElapsed = 0;
                foreach (string id in new[] { "07-high-five", "02-stretch", "06-listen", "08-memo" })
                {
                    int index = pack.IndexOf(id);
                    if (index < 0)
                        continue;
                    now += 150;
                    originalElapsed += 150;
                    player.Interact(now);
                    player.FollowStatus(new PetStatus("waiting_user", ""), utc, now + 1);
                    int cycle = pack.Actions[index].CycleDurationMs;
                    player.Update(now + cycle - 1);
                    if (!player.Interacting || player.Action.Id != id || player.Mode != mode)
                        throw new InvalidDataException("Click rotation changed mode, skipped an action or ended early.");
                    now += cycle;
                    player.Update(now);
                    if (player.Interacting || player.Mode != mode || player.ActionIndex != original ||
                        player.Elapsed(now) != originalElapsed)
                        throw new InvalidDataException("Click did not restore the original frame clock and mode.");
                }
            }
            player = new MotionPlayback(pack);
            player.Follow(working, utc, 0);
            player.Interact(10);
            player.FollowStatus(new PetStatus("thinking", ""), utc, 20);
            player.Update(10 + wave);
            if (player.ActionIndex != pack.ActionForState(working, utc) || player.Elapsed(10 + wave) != 10)
                throw new InvalidDataException("A work status update interrupted the click-paused work action.");
            VerifyDrag(pack, utc, working, wave);
        }

        private static void VerifyCompletionSequence(MotionPack pack, DateTimeOffset utc, int calm)
        {
            var player = new MotionPlayback(pack);
            var reply = new PetStatus("responded", "", utc, "Stop");
            player.Follow(reply, utc, 0);
            long endedAt = VerifyCompletionRun(player, pack, ref reply, utc, 0,
                new[] { "07-high-five", "08-memo" }, calm, true);
            player.Follow(reply, utc.AddMilliseconds(endedAt + 2), endedAt + 2);
            if (player.ActionIndex != calm || player.Elapsed(endedAt + 2) != 2)
                throw new InvalidDataException("Following an unchanged reply restarted its completed sequence.");
            player.Next(endedAt + 3);
            player.Follow(reply, utc.AddMilliseconds(endedAt + 4), endedAt + 4);
            if (player.Mode != "follow-state" || player.ActionIndex != calm || player.Elapsed(endedAt + 4) != 0)
                throw new InvalidDataException("Returning from preview replayed an unchanged reply.");
            long secondAt = endedAt + 10;
            var fresh = new PetStatus("responded", "", utc.AddMilliseconds(secondAt), "Stop");
            player.FollowStatus(fresh, fresh.UpdatedAt.Value, secondAt);
            VerifyCompletionRun(player, pack, ref fresh, utc, secondAt,
                new[] { "08-memo", "07-high-five" }, calm, false);

            int wave = pack.IndexOf("07-high-five");
            int memo = pack.IndexOf("08-memo");
            if (wave < 0 && memo < 0)
                return;
            int opening = wave >= 0 ? wave : memo;
            int alternate = memo >= 0 ? memo : wave;
            player = new MotionPlayback(pack);
            reply = new PetStatus("responded", "", utc, "Stop");
            player.Follow(reply, utc, 0);
            var merged = new PetStatus("responded", "", utc.AddMilliseconds(4999), "FinalStop");
            if (player.FollowStatus(merged, merged.UpdatedAt.Value, 4999) ||
                player.ActionIndex != opening || player.Elapsed(4999) != 4999)
                throw new InvalidDataException("A reply inside the completion merge window restarted its action.");
            fresh = new PetStatus("responded", "", utc.AddMilliseconds(5000), "Stop");
            if (!player.FollowStatus(fresh, fresh.UpdatedAt.Value, 5000) ||
                player.ActionIndex != alternate || player.Elapsed(5000) != 0)
                throw new InvalidDataException("The completion merge window did not end at five seconds.");

            long firstDuration = (long)Math.Max(2,
                (int)Math.Ceiling(8800.0 / pack.Actions[opening].CycleDurationMs)) *
                pack.Actions[opening].CycleDurationMs;
            long secondDuration = wave >= 0 && memo >= 0 ?
                (long)Math.Max(2, (int)Math.Ceiling(8800.0 / pack.Actions[memo].CycleDurationMs)) *
                pack.Actions[memo].CycleDurationMs : 0;
            player = new MotionPlayback(pack);
            player.Follow(reply, utc, 0);
            long fullDuration = firstDuration + secondDuration;
            player.Update(fullDuration - 1);
            int last = secondDuration > 0 ? memo : opening;
            long lastDuration = secondDuration > 0 ? secondDuration : firstDuration;
            if (player.ActionIndex != last || player.Elapsed(fullDuration - 1) != lastDuration - 1 ||
                !player.Update(fullDuration) || player.ActionIndex != calm || player.Elapsed(fullDuration) != 0)
                throw new InvalidDataException("Sparse polling lost a completion stage boundary.");
            player = new MotionPlayback(pack);
            player.Follow(reply, utc, 0);
            if (!player.Update(fullDuration + 17) || player.ActionIndex != calm ||
                player.Elapsed(fullDuration + 17) != 0)
                throw new InvalidDataException("A sparse update did not finish both elapsed completion stages.");

            player = new MotionPlayback(pack);
            player.Follow(reply, utc, 0);
            player.Interact(1000);
            long pausedFor = player.Action.CycleDurationMs;
            long clickEnd = 1000 + pausedFor;
            player.Update(clickEnd);
            long pausedBoundary = firstDuration + pausedFor;
            if (player.Interacting || player.ActionIndex != opening || player.Elapsed(clickEnd) != 1000 ||
                player.Update(pausedBoundary - 1) || player.ActionIndex != opening ||
                player.Elapsed(pausedBoundary - 1) != firstDuration - 1 || !player.Update(pausedBoundary) ||
                player.ActionIndex != (secondDuration > 0 ? memo : calm) || player.Elapsed(pausedBoundary) != 0)
                throw new InvalidDataException("A click did not preserve the completion action's complete-cycle boundary.");
            if (secondDuration > 0)
            {
                player.Interact(pausedBoundary + 1000);
                long secondPause = player.Action.CycleDurationMs;
                long secondClickEnd = pausedBoundary + 1000 + secondPause;
                player.Update(secondClickEnd);
                long secondBoundary = pausedBoundary + secondDuration + secondPause;
                if (player.Interacting || player.ActionIndex != memo || player.Elapsed(secondClickEnd) != 1000 ||
                    player.Update(secondBoundary - 1) || player.ActionIndex != memo ||
                    player.Elapsed(secondBoundary - 1) != secondDuration - 1 || !player.Update(secondBoundary) ||
                    player.ActionIndex != calm || player.Elapsed(secondBoundary) != 0)
                    throw new InvalidDataException("A click did not preserve the second completion stage's complete-cycle boundary.");
            }

            player = new MotionPlayback(pack);
            player.Follow(reply, utc, 0);
            player.StartDrag(1000);
            fresh = new PetStatus("responded", "", utc.AddMilliseconds(6000), "Stop");
            player.FollowStatus(fresh, fresh.UpdatedAt.Value, 6000);
            player.EndDrag(7000);
            long dragEnd = 7000 + (wave >= 0 ? pack.Actions[wave].CycleDurationMs : 0);
            player.Update(dragEnd);
            if (player.Interacting || player.ActionIndex != alternate || player.Elapsed(dragEnd) != 0)
                throw new InvalidDataException("Dragging extended the completion merge window or lost a fresh reply.");
        }

        private static long VerifyCompletionRun(MotionPlayback player, MotionPack pack, ref PetStatus reply,
            DateTimeOffset utc, long stageAt, string[] order, int calm, bool mergeFinalStop)
        {
            bool played = false;
            bool merged = false;
            foreach (string id in order)
            {
                int index = pack.IndexOf(id);
                if (index < 0)
                    continue;
                played = true;
                int cycle = pack.Actions[index].CycleDurationMs;
                long duration = (long)Math.Max(2, (int)Math.Ceiling(8800.0 / cycle)) * cycle;
                long[] offsets = mergeFinalStop && !merged ?
                    new long[] { 0, cycle - 1, cycle, 2300, duration - 1 } :
                    new long[] { 0, cycle - 1, cycle, duration - 1 };
                Array.Sort(offsets);
                foreach (long offset in offsets)
                {
                    long now = stageAt + offset;
                    if (mergeFinalStop && !merged && offset == 2300)
                    {
                        reply = new PetStatus("responded", "", utc.AddMilliseconds(now), "FinalStop");
                        merged = true;
                    }
                    if (player.FollowStatus(reply, utc.AddMilliseconds(now), now))
                        throw new InvalidDataException("Polling or FinalStop restarted a completion action.");
                    if (offset == cycle)
                        player.Follow(reply, utc.AddMilliseconds(now), now);
                    player.Update(now);
                    if (player.ActionIndex != index || player.Elapsed(now) != offset)
                        throw new InvalidDataException("Completion did not retain its complete-cycle duration for " + id);
                }
                stageAt += duration;
                if (!player.Update(stageAt))
                    throw new InvalidDataException("A completion stage did not end at its final complete-cycle boundary.");
            }
            player.FollowStatus(reply, utc.AddMilliseconds(stageAt + 1), stageAt + 1);
            if (player.ActionIndex != calm || (played && player.Elapsed(stageAt + 1) != 1))
                throw new InvalidDataException("An unchanged reply restarted a completed sequence.");
            return stageAt;
        }

        private static void VerifyIdleActivity(MotionPack pack, DateTimeOffset utc)
        {
            string[] pool = { "06-listen", "03-thinking", "07-high-five", "02-stretch" };
            int available = 0;
            foreach (string id in pool)
                if (pack.IndexOf(id) >= 0)
                    available++;
            if (available == 0)
                return;
            int calm = pack.ActionForState("idle");
            string[] states = { "idle", "missing", "stale", "responded" };
            for (int stateIndex = 0; stateIndex < states.Length; stateIndex++)
            {
                string state = states[stateIndex];
                var player = new MotionPlayback(pack, 1907 + stateIndex);
                var status = new PetStatus(state, "", utc, state == "responded" ? "Stop" : null);
                player.Follow(status, utc, 0);
                long now = 0;
                if (state == "stale" && player.Action.Id == "02-stretch")
                {
                    now = player.Action.CycleDurationMs;
                    player.Update(now);
                }
                else if (state == "responded")
                {
                    foreach (string id in new[] { "07-high-five", "08-memo" })
                    {
                        int index = pack.IndexOf(id);
                        if (index < 0)
                            continue;
                        int cycle = pack.Actions[index].CycleDurationMs;
                        now += (long)Math.Max(2, (int)Math.Ceiling(8800.0 / cycle)) * cycle;
                        player.Update(now);
                    }
                }
                string previous = null;
                int sampleCount = state == "idle" ? 400 : 4;
                var samples = new int[pool.Length];
                for (int activity = 0; activity < sampleCount; activity++)
                {
                    if (player.Update(now + 9999) || player.IsIdleAutonomous || player.ActionIndex != calm)
                        throw new InvalidDataException("An idle activity started before the ten-second minimum delay.");
                    long calmStartedAt = now;
                    now += 10000;
                    while (!player.Update(now) && now - calmStartedAt < 18000)
                        now++;
                    if (!player.IsIdleAutonomous || now - calmStartedAt < 10000 || now - calmStartedAt > 18000)
                        throw new InvalidDataException("An idle activity did not start within its ten-to-eighteen-second delay.");
                    string selected = player.Action.Id;
                    int selectedSlot = Array.IndexOf(pool, selected);
                    if (!player.IsIdleAutonomous || selectedSlot < 0 ||
                        (available > 1 && selected == previous) || !player.ConsumeIdleActivityStarted() ||
                        player.ConsumeIdleActivityStarted())
                        throw new InvalidDataException("Autonomous idle activity did not start once or repeated its predecessor.");
                    samples[selectedSlot]++;
                    int cycle = player.Action.CycleDurationMs;
                    int loops = Math.Max(2, (int)Math.Ceiling(6800.0 / cycle));
                    player.FollowStatus(status, utc.AddMilliseconds(now + 1), now + 1);
                    player.Update(now + (long)loops * cycle - 1);
                    if (!player.IsIdleAutonomous || player.Action.Id != selected ||
                        player.Elapsed(now + (long)loops * cycle - 1) != (long)loops * cycle - 1)
                        throw new InvalidDataException("An idle activity ended before all of its complete cycles.");
                    now += (long)loops * cycle;
                    player.Update(now);
                    if (player.IsIdleAutonomous || player.ActionIndex != calm || player.Elapsed(now) != 0)
                        throw new InvalidDataException("An idle activity did not restore calm after its complete cycles.");
                    previous = selected;
                }
                if (state == "idle" && available == pool.Length)
                {
                    int stretch = samples[Array.IndexOf(pool, "02-stretch")];
                    if (stretch < sampleCount * 0.10 || stretch > sampleCount * 0.28 ||
                        stretch * 3 >= (sampleCount - stretch) * 0.90)
                        throw new InvalidDataException("Stretch did not remain distinctly less frequent than the other idle actions.");
                    for (int slot = 0; slot < pool.Length - 1; slot++)
                        if (samples[slot] < sampleCount * 0.18 || samples[slot] > sampleCount * 0.36)
                            throw new InvalidDataException("The other idle actions did not retain balanced selection weights.");
                }
            }
            foreach (string state in new[] { "thinking", "working", "waiting_user", "error" })
            {
                var player = new MotionPlayback(pack);
                player.Follow(new PetStatus("idle", ""), utc, 0);
                player.SetNextIdleAtForTest(0);
                player.Update(0);
                var active = new PetStatus(state, "", utc.AddMilliseconds(1), "Notification");
                player.FollowStatus(active, utc.AddMilliseconds(1), 1);
                if (player.IsIdleAutonomous || player.ActionIndex != pack.ActionForState(active, utc.AddMilliseconds(1)) ||
                    player.Elapsed(1) != 0)
                    throw new InvalidDataException("An active state did not interrupt autonomous idle activity.");
            }
            foreach (string mode in new[] { "selected", "cycle" })
            {
                var player = new MotionPlayback(pack);
                player.Follow(new PetStatus("idle", ""), utc, 0);
                if (mode == "selected") player.Next(0);
                else player.ToggleCycle(0);
                int original = player.ActionIndex;
                player.SetNextIdleAtForTest(0);
                player.Update(1);
                if (player.IsIdleAutonomous || player.Mode != mode || player.ActionIndex != original)
                    throw new InvalidDataException("Autonomous idle activity interrupted manual preview.");
            }
            if (pack.IndexOf("07-high-five") >= 0)
            {
                var player = new MotionPlayback(pack);
                player.Follow(new PetStatus("idle", ""), utc, 0);
                player.SetNextIdleAtForTest(0);
                player.Update(0);
                player.Interact(10);
                if (player.IsIdleAutonomous || player.Action.Id != "07-high-five")
                    throw new InvalidDataException("Click did not cancel autonomous idle activity.");
                long endedAt = 10 + player.Action.CycleDurationMs;
                player.Update(endedAt);
                if (player.Interacting || player.IsIdleAutonomous || player.ActionIndex != calm ||
                    player.Elapsed(endedAt) != 0)
                    throw new InvalidDataException("Click restored a cancelled autonomous idle activity.");
            }
        }

        private static void VerifyWorkInterleaving(MotionPack pack, DateTimeOffset utc)
        {
            string[] pool = { "03-thinking", "04-notes", "05-run" };
            int available = 0;
            foreach (string id in pool)
                if (pack.IndexOf(id) >= 0)
                    available++;
            var states = new[] { new PetStatus("thinking", "", utc, "UserPromptSubmit"),
                new PetStatus("working", "", utc, "PreToolUse", 1, 1) };
            for (int stateIndex = 0; stateIndex < states.Length; stateIndex++)
            {
                PetStatus status = states[stateIndex];
                var player = new MotionPlayback(pack, 3419 + stateIndex);
                long startedAt = 100;
                player.Follow(new PetStatus("idle", ""), utc, 0);
                int idleEntry = player.ActionIndex;
                player.FollowStatus(status, utc.AddMilliseconds(startedAt), startedAt);
                int entry = pack.ActionForState(status, utc);
                long entryElapsed = entry == idleEntry ? startedAt : 0;
                if (player.ActionIndex != entry || player.Elapsed(startedAt) != entryElapsed ||
                    player.ConsumeWorkActivityChanged())
                    throw new InvalidDataException("A work state did not start with its semantic entry action.");
                startedAt -= entryElapsed;
                if (available < 2)
                {
                    player.Update(startedAt + 3L * player.Action.CycleDurationMs);
                    if (player.ActionIndex != entry || player.ConsumeWorkActivityChanged())
                        throw new InvalidDataException("A partial work pool changed an action without an alternative.");
                    continue;
                }
                var seen = new bool[pool.Length];
                int pollNumber = stateIndex;
                for (int activity = 0; activity < 12; activity++)
                {
                    int previous = player.ActionIndex;
                    int cycle = player.Action.CycleDurationMs;
                    int loops = Math.Max(2, (int)Math.Ceiling(10500.0 / cycle));
                    long boundary = startedAt + (long)loops * cycle;
                    for (long pollAt = startedAt + 2500; pollAt < boundary; pollAt += 2500)
                    {
                        PetStatus next = states[(++pollNumber) % states.Length];
                        var oscillating = new PetStatus(next.State, "", utc.AddMilliseconds(pollAt),
                            next.Event, next.ActiveSessionCount, next.ActiveToolCount);
                        if (player.FollowStatus(oscillating, utc.AddMilliseconds(pollAt), pollAt) ||
                            player.ActionIndex != previous || player.Elapsed(pollAt) != pollAt - startedAt ||
                            player.Update(pollAt) || player.ConsumeWorkActivityChanged())
                            throw new InvalidDataException("Working and thinking oscillation interrupted a complete work action.");
                    }
                    var poll = new PetStatus(status.State, "", utc.AddMilliseconds(boundary - 1),
                        status.Event, status.ActiveSessionCount, status.ActiveToolCount);
                    if (player.FollowStatus(poll, utc.AddMilliseconds(boundary - 1), boundary - 1) ||
                        player.ActionIndex != previous || player.Elapsed(boundary - 1) != (long)loops * cycle - 1 ||
                        player.Update(boundary - 1) || player.ConsumeWorkActivityChanged())
                        throw new InvalidDataException("An unchanged work poll reset the clock or changed an action early.");
                    long now = boundary + (activity % 3 == 0 ? 17 : 0);
                    if (!player.Update(now))
                        throw new InvalidDataException("A work action did not change at its complete-cycle boundary.");
                    int selected = player.ActionIndex;
                    int slot = Array.IndexOf(pool, player.Action.Id);
                    if (slot < 0 || selected == previous || player.Elapsed(now) != now - boundary)
                        throw new InvalidDataException("Work interleaving repeated an action or lost its boundary clock.");
                    seen[slot] = true;
                    if (player.FollowStatus(poll, utc.AddMilliseconds(now), now) ||
                        player.ActionIndex != selected || player.Elapsed(now) != now - boundary ||
                        !player.ConsumeWorkActivityChanged() || player.ConsumeWorkActivityChanged())
                        throw new InvalidDataException("A work change was lost, restarted by polling or consumed more than once.");
                    startedAt = boundary;
                }
                int distinct = 0;
                foreach (bool selected in seen)
                    if (selected)
                        distinct++;
                if (distinct < 2)
                    throw new InvalidDataException("Work interleaving did not visit multiple available actions.");
                int finalCycle = player.Action.CycleDurationMs;
                long finalBoundary = startedAt +
                    (long)Math.Max(2, (int)Math.Ceiling(10500.0 / finalCycle)) * finalCycle;
                player.Update(finalBoundary);
                player.FollowStatus(new PetStatus("waiting_user", ""), utc.AddMilliseconds(finalBoundary + 1),
                    finalBoundary + 1);
                if (player.ConsumeWorkActivityChanged())
                    throw new InvalidDataException("A state change retained an obsolete work notification.");
                player.Follow(status, utc.AddMilliseconds(finalBoundary + 2), finalBoundary + 2);
                int resetCycle = player.Action.CycleDurationMs;
                long resetBoundary = finalBoundary + 2 +
                    (long)Math.Max(2, (int)Math.Ceiling(10500.0 / resetCycle)) * resetCycle;
                player.Update(resetBoundary);
                player.Next(resetBoundary + 1);
                if (player.ConsumeWorkActivityChanged())
                    throw new InvalidDataException("Manual preview retained an obsolete work notification.");
            }
            int run = pack.IndexOf("05-run");
            if (run >= 0)
            {
                foreach (PetStatus entryStatus in states)
                {
                    foreach (int sessions in new[] { 1, 2 })
                    {
                        var concurrent = new PetStatus(entryStatus.State, "", utc, entryStatus.Event,
                            sessions, sessions == 1 ? 2 : 1);
                        var changed = new MotionPlayback(pack, 3471 + sessions);
                        changed.Follow(entryStatus, utc, 100);
                        int entry = changed.ActionIndex;
                        bool actionChanged = changed.FollowStatus(concurrent, utc.AddMilliseconds(2500), 2500);
                        long runStartedAt = entry == run ? 100 : 2500;
                        if (actionChanged != (entry != run) || changed.ActionIndex != run ||
                            changed.Elapsed(2500) != 2500 - runStartedAt)
                            throw new InvalidDataException("A concurrent work threshold did not immediately select run.");
                        var repeated = new PetStatus(concurrent.State, "", utc.AddMilliseconds(2501),
                            concurrent.Event, concurrent.ActiveSessionCount, concurrent.ActiveToolCount);
                        if (changed.FollowStatus(repeated, utc.AddMilliseconds(2501), 2501) ||
                            changed.ActionIndex != run || changed.Elapsed(2501) != 2501 - runStartedAt)
                            throw new InvalidDataException("A repeated concurrent poll reset the run clock.");
                        if (available < 2)
                            continue;
                        int runCycle = pack.Actions[run].CycleDurationMs;
                        long boundary = runStartedAt +
                            (long)Math.Max(2, (int)Math.Ceiling(10500.0 / runCycle)) * runCycle;
                        if (changed.Update(boundary - 1) || !changed.Update(boundary) || changed.ActionIndex == run)
                            throw new InvalidDataException("Concurrent work did not complete its natural run action.");
                        int rotated = changed.ActionIndex;
                        if (changed.FollowStatus(repeated, utc.AddMilliseconds(boundary + 1), boundary + 1) ||
                            changed.ActionIndex != rotated || changed.Elapsed(boundary + 1) != 1 ||
                            !changed.ConsumeWorkActivityChanged() || changed.ConsumeWorkActivityChanged())
                            throw new InvalidDataException("A repeated concurrent poll interrupted natural work rotation.");
                        if (changed.FollowStatus(entryStatus, utc.AddMilliseconds(boundary + 2), boundary + 2) ||
                            changed.ActionIndex != rotated || changed.Elapsed(boundary + 2) != 2)
                            throw new InvalidDataException("A lower work count interrupted the current complete action.");
                        if (!changed.FollowStatus(concurrent, utc.AddMilliseconds(boundary + 3), boundary + 3) ||
                            changed.ActionIndex != run || changed.Elapsed(boundary + 3) != 0)
                            throw new InvalidDataException("A new concurrency increase did not select run immediately.");
                    }
                }
            }
            if (available < 2)
                return;

            bool canClick = false;
            foreach (string id in new[] { "07-high-five", "02-stretch", "06-listen", "08-memo" })
                canClick |= pack.IndexOf(id) >= 0;
            if (!canClick)
                return;
            var paused = new MotionPlayback(pack, 3491);
            paused.Follow(states[0], utc, 0);
            int pausedEntry = paused.ActionIndex;
            int pausedCycle = paused.Action.CycleDurationMs;
            long workAt = (long)Math.Max(2, (int)Math.Ceiling(10500.0 / pausedCycle)) * pausedCycle;
            paused.Interact(workAt - 1);
            long clickEnd = workAt - 1 + paused.Action.CycleDurationMs;
            paused.FollowStatus(states[1], utc.AddMilliseconds(workAt), workAt);
            paused.Update(clickEnd - 1);
            if (!paused.Interacting || paused.ConsumeWorkActivityChanged())
                throw new InvalidDataException("Work interleaving interrupted a click.");
            paused.Update(clickEnd);
            if (paused.Interacting || paused.ActionIndex != pausedEntry ||
                paused.Elapsed(clickEnd) != workAt - 1 || paused.ConsumeWorkActivityChanged())
                throw new InvalidDataException("A click did not pause the work interleaving clock.");
            paused.Update(clickEnd + 1);
            if (paused.ActionIndex == pausedEntry || !paused.ConsumeWorkActivityChanged() ||
                paused.ConsumeWorkActivityChanged())
                throw new InvalidDataException("Work interleaving did not resume after the paused boundary.");
        }

        private static void VerifyDrag(MotionPack pack, DateTimeOffset utc, PetStatus working, int wave)
        {
            if (pack.IndexOf("05-run") < 0)
                return;
            foreach (string mode in new[] { "follow-state", "selected", "cycle" })
            {
                var player = new MotionPlayback(pack);
                player.Follow(new PetStatus("waiting_user", ""), utc, 0);
                if (mode == "selected") player.Next(0);
                if (mode == "cycle") player.ToggleCycle(0);
                int original = player.ActionIndex;
                player.StartDrag(150);
                long dropAt = 150 + 3L * player.Action.CycleDurationMs;
                player.Update(dropAt);
                if (!player.Dragging || player.Mode != mode || player.Action.Id != "05-run")
                    throw new InvalidDataException("Drag did not keep running until release.");
                player.EndDrag(dropAt);
                player.Update(dropAt + wave - 1);
                if (player.Dragging || !player.Interacting || player.Action.Id != "07-high-five")
                    throw new InvalidDataException("Release did not play its complete greeting cycle.");
                player.Update(dropAt + wave);
                if (player.Interacting || player.Dragging || player.Mode != mode || player.ActionIndex != original ||
                    player.Elapsed(dropAt + wave) != 150)
                    throw new InvalidDataException("Drag did not restore the original frame clock and mode.");
            }
            var changed = new MotionPlayback(pack);
            changed.Follow(working, utc, 0);
            changed.StartDrag(10);
            changed.FollowStatus(new PetStatus("thinking", ""), utc, 20);
            changed.EndDrag(50);
            changed.Update(50 + wave);
            if (changed.Interacting || changed.Dragging || changed.ActionIndex != pack.ActionForState(working, utc) ||
                changed.Elapsed(50 + wave) != 10)
                throw new InvalidDataException("A work status update interrupted the drag-paused work action.");
            var idleDrag = new MotionPlayback(pack);
            idleDrag.Follow(new PetStatus("idle", ""), utc, 0);
            idleDrag.SetNextIdleAtForTest(0);
            idleDrag.Update(0);
            if (idleDrag.IsIdleAutonomous)
            {
                idleDrag.StartDrag(10);
                if (idleDrag.IsIdleAutonomous || idleDrag.Action.Id != "05-run")
                    throw new InvalidDataException("Drag did not cancel autonomous idle activity.");
                idleDrag.EndDrag(50);
                idleDrag.Update(50 + wave);
                if (idleDrag.Interacting || idleDrag.Dragging || idleDrag.IsIdleAutonomous ||
                    idleDrag.ActionIndex != pack.ActionForState("idle") || idleDrag.Elapsed(50 + wave) != 0)
                    throw new InvalidDataException("Drag restored a cancelled autonomous idle activity.");
            }
        }

        private static void VerifyDialogue()
        {
            PetDialogue.ResetRandomForTest(20261206);
            if (String.IsNullOrWhiteSpace(PetDialogue.QuietIdle))
                throw new InvalidDataException("The quiet idle default is empty.");
            DateTime day = new DateTime(2026, 1, 1);
            int[] sampleMinutes = { 420, 630, 720, 900, 1140, 1380 };
            string[][] timePools = new string[sampleMinutes.Length][];
            for (int i = 0; i < sampleMinutes.Length; i++)
            {
                timePools[i] = PetDialogue.TimePool(day.AddMinutes(sampleMinutes[i]));
                if (timePools[i] == null || timePools[i].Length < 4 || String.IsNullOrWhiteSpace(timePools[i][0]))
                    throw new InvalidDataException("A time-of-day dialogue pool was incorrect.");
                for (int j = 0; j < i; j++)
                    if (Object.ReferenceEquals(timePools[i], timePools[j]))
                        throw new InvalidDataException("Two time-of-day dialogue buckets shared the same pool.");
            }
            int[] boundaryMinutes = { 0, 359, 360, 599, 600, 689, 690, 839, 840, 1049, 1050, 1259, 1260, 1439 };
            int[] expectedPools = { 5, 5, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5 };
            for (int i = 0; i < boundaryMinutes.Length; i++)
            {
                DateTime boundary = day.AddMinutes(boundaryMinutes[i]);
                if (!Object.ReferenceEquals(PetDialogue.TimePool(boundary), timePools[expectedPools[i]]) ||
                    !Object.ReferenceEquals(PetDialogue.TimePool(boundary.AddSeconds(59)), timePools[expectedPools[i]]))
                    throw new InvalidDataException("A time-of-day dialogue boundary was incorrect.");
            }

            string[][] toolGroups =
            {
                new[] { "跑命令", "Bash", "PowerShell", "runcommand", "run_command", "shell", "terminal", "cmd",
                    "custom_bash", "custom_shell", "custom_command" },
                new[] { "翻文件", "Read", "readfile", "read_file", "viewfile", "view_file", "custom_read" },
                new[] { "改代码", "write", "edit", "multiedit", "editfile", "edit_file", "writefile", "write_file",
                    "notebookedit", "custom_write", "custom_edit" },
                new[] { "找线索", "glob", "grep", "search", "find", "listdir", "list_dir", "find_by_name", "grep_search",
                    "custom_search" },
                new[] { "搜资料", "websearch", "web_search", "webfetch", "web_fetch", "browser", "custom_web" },
                new[] { "子任务", "agent", "task", "subagent", "invoke_subagent" },
                new[] { "理清单", "todowrite", "todo_write" },
                new[] { "技能", "skill" },
                new[] { "用工具", "unknown", "", "   ", null }
            };
            foreach (string[] group in toolGroups)
                for (int i = 1; i < group.Length; i++)
                {
                    string name = group[i];
                    if (PetDialogue.DescribeTool(name) != group[0] ||
                        (name != null && PetDialogue.DescribeTool(name.ToUpperInvariant()) != group[0]))
                        throw new InvalidDataException("A tool dialogue label was incorrect.");
                }

            Func<string>[] pools = { PetDialogue.NextStartup, PetDialogue.NextThinking, PetDialogue.NextWorking,
                PetDialogue.NextBusy, PetDialogue.NextWaitingUser, PetDialogue.NextResponded, PetDialogue.NextError,
                PetDialogue.NextClick, PetDialogue.NextDrag, PetDialogue.NextDrop, PetDialogue.NextWake,
                PetDialogue.NextQuietIdle };
            foreach (Func<string> next in pools)
                VerifyDialoguePool(next);

            const string title = "修复排版";
            VerifyDialoguePool(delegate { return PetDialogue.NextWaitingUser(title); }, title);
            VerifyDialoguePool(delegate { return PetDialogue.NextResponded(title); }, title);
            VerifyDialoguePool(delegate { return PetDialogue.NextError(title); }, title);
            VerifyDialoguePool(delegate
            {
                string text = PetDialogue.NextThinking(title);
                if (text.Contains("「" + title + "」"))
                    throw new InvalidDataException("Thinking dialogue should not embed a conversation title.");
                return text;
            });
            foreach (string name in new[] { "Bash", "PowerShell", "Read", "Edit", "Grep", "WebSearch", "Agent" })
            {
                string tool = name;
                string[] expectedPool = PetDialogue.ToolPool(tool);
                VerifyDialoguePool(delegate
                {
                    string text = PetDialogue.NextWorking(title, tool);
                    if (Array.IndexOf(expectedPool, text) < 0 || text.Contains("「" + title + "」"))
                        throw new InvalidDataException("Working dialogue did not use the matching natural tool pool.");
                    return text;
                });
                VerifyDialoguePool(delegate
                {
                    string text = PetDialogue.NextWorking(null, tool);
                    if (Array.IndexOf(expectedPool, text) < 0)
                        throw new InvalidDataException("Tool-only working dialogue did not use the matching pool.");
                    return text;
                });
                VerifyDialoguePool(delegate
                {
                    string text = PetDialogue.NextBusy(title, tool);
                    if (text.Contains("「" + title + "」"))
                        throw new InvalidDataException("Busy dialogue should not embed a conversation title.");
                    return text;
                });
            }
            Func<string>[] emptyContext =
            {
                delegate { return PetDialogue.NextThinking(null); },
                delegate { return PetDialogue.NextWorking(null, null); },
                delegate { return PetDialogue.NextBusy(null, null); },
                delegate { return PetDialogue.NextWaitingUser(null); },
                delegate { return PetDialogue.NextResponded(null); },
                delegate { return PetDialogue.NextError(null); },
                delegate { return PetDialogue.NextThinking("   "); },
                delegate { return PetDialogue.NextWorking("   ", "   "); },
                delegate { return PetDialogue.NextBusy("   ", "   "); }
            };
            foreach (Func<string> next in emptyContext)
                VerifyDialoguePool(next);
            foreach (string id in new[] { "03-thinking", "04-notes", "05-run", "other", null })
            {
                string actionId = id;
                VerifyDialoguePool(delegate { return PetDialogue.NextForWorkAction(actionId); });
                VerifyDialoguePool(delegate
                {
                    string text = PetDialogue.NextForWorkAction(actionId, title, "Bash");
                    if (text.Contains("「" + title + "」"))
                        throw new InvalidDataException("Work action dialogue should not embed a conversation title.");
                    if (actionId != "05-run" && Array.IndexOf(PetDialogue.ToolPool("Bash"), text) < 0)
                        throw new InvalidDataException("Work action dialogue missed its active tool pool.");
                    return text;
                });
                VerifyDialoguePool(delegate { return PetDialogue.NextForWorkAction(actionId, title); });
                VerifyDialoguePool(delegate
                {
                    string text = PetDialogue.NextForWorkAction(actionId, null, "Read");
                    if (actionId != "05-run" && Array.IndexOf(PetDialogue.ToolPool("Read"), text) < 0)
                        throw new InvalidDataException("Read tool work action missed its tool pool.");
                    return text;
                });
            }
            foreach (string id in new[] { "06-listen", "03-thinking", "07-high-five", "02-stretch", "other", null })
            {
                string actionId = id;
                for (int i = 0; i < sampleMinutes.Length; i++)
                {
                    DateTime localNow = day.AddMinutes(sampleMinutes[i]);
                    VerifyTimedDialogue(delegate { return PetDialogue.NextIdle(actionId, localNow); }, timePools[i]);
                }
            }
            for (int i = 0; i < sampleMinutes.Length; i++)
            {
                DateTime localNow = day.AddMinutes(sampleMinutes[i]);
                VerifyTimedDialogue(delegate { return PetDialogue.NextStartup(localNow); }, timePools[i]);
                VerifyTimedDialogue(delegate { return PetDialogue.NextQuietIdle(localNow); }, timePools[i]);
            }
            VerifyWindowDialogue();

            string[] sequence = new string[120];
            for (int pass = 0; pass < 2; pass++)
            {
                PetDialogue.ResetRandomForTest(260106);
                string previous = null;
                string previousIdle = null;
                for (int i = 0; i < sequence.Length; i++)
                {
                    DateTime localNow = day.AddMinutes(sampleMinutes[i % sampleMinutes.Length]);
                    bool idle = i % 4 == 1 || i % 4 == 2;
                    string text = i % 4 == 0 ? PetDialogue.NextStartup(localNow) :
                        i % 4 == 1 ? PetDialogue.NextQuietIdle(localNow) :
                        i % 4 == 2 ? PetDialogue.NextIdle("03-thinking", localNow) : PetDialogue.NextWorking(title, "Bash");
                    if (text == previous || (idle && text == previousIdle) || (pass == 1 && text != sequence[i]))
                        throw new InvalidDataException("Mixed dialogue was repeated or was not deterministic.");
                    if (pass == 0)
                        sequence[i] = text;
                    previous = text;
                    if (idle)
                        previousIdle = text;
                }
            }
        }

        private static void VerifyDialoguePool(Func<string> next, string taskTitle = null, string toolLabel = null)
        {
            string previous = null;
            for (int i = 0; i < 64; i++)
            {
                string text = next();
                if (String.IsNullOrWhiteSpace(text) || text == previous || text.Contains("{0}") || text.Contains("{1}") ||
                    (taskTitle != null && !text.Contains("「" + taskTitle + "」")) ||
                    (toolLabel != null && !text.Contains(toolLabel)))
                    throw new InvalidDataException("Dialogue was empty, repeated, or missing its context.");
                previous = text;
            }
        }

        private static void VerifyTimedDialogue(Func<string> next, string[] timePool)
        {
            PetDialogue.ResetRandomForTest(260106);
            int timed = 0;
            VerifyDialoguePool(delegate
            {
                string text = next();
                if (Array.IndexOf(timePool, text) >= 0)
                    timed++;
                return text;
            });
            if (timed == 0 || timed == 64)
                throw new InvalidDataException("A timed dialogue selection did not use both pools.");
        }

        private static void VerifyWindowDialogue()
        {
            DateTimeOffset utc = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
            const string title = "修复排版";
            string[] states = { "idle", "thinking", "working", "waiting_user", "responded", "error" };
            int[] durations = { 0, 8000, 8000, 12000, 16000, 8000 };
            foreach (string taskTitle in new[] { null, title })
                for (int i = 0; i < states.Length; i++)
                {
                    int duration;
                    string text = PetWindow.StatusDialogue(new PetStatus(states[i], "", utc, null, 1, 1,
                        taskTitle, states[i] == "working" ? "Bash" : null), utc, out duration);
                    bool expectsTitle = taskTitle != null &&
                        (states[i] == "waiting_user" || states[i] == "responded" || states[i] == "error");
                    if (duration != durations[i] || String.IsNullOrWhiteSpace(text) ||
                        (expectsTitle && !text.Contains("「" + title + "」")) ||
                        (!expectsTitle && text.Contains("「" + title + "」")) ||
                        (states[i] == "working" && Array.IndexOf(PetDialogue.ToolPool("Bash"), text) < 0))
                        throw new InvalidDataException("Window status dialogue lost context or had an incorrect duration.");
                }
            int greetingDuration;
            string greeting = PetWindow.StatusDialogue(new PetStatus("idle", "", utc, "SessionStart"), utc,
                out greetingDuration);
            if (greetingDuration != 6500 || String.IsNullOrWhiteSpace(greeting))
                throw new InvalidDataException("The startup greeting duration was incorrect.");
            foreach (string message in new[] { "动手干活啦，进度我帮你盯着~", "开工干活！键盘敲出火星子啦~" })
            {
                int duration;
                string text = PetWindow.StatusDialogue(new PetStatus("working", message, utc, null, 1, 1, title, "Read"),
                    utc, out duration);
                if (duration != 8000 || Array.IndexOf(PetDialogue.ToolPool("Read"), text) < 0)
                    throw new InvalidDataException("A default bridge message hid the dialogue context.");
            }
            int busyDuration;
            string busyText = PetWindow.StatusDialogue(new PetStatus("working", "", utc, null, 2, 1, title, "Read"),
                utc, out busyDuration);
            if (busyDuration != 8000 || String.IsNullOrWhiteSpace(busyText) || busyText.Contains("「" + title + "」"))
                throw new InvalidDataException("Busy window dialogue had unexpected text.");

            var bash = new PetStatus("working", "", utc, "PreToolUse", 1, 1, title, "Bash");
            var shell = new PetStatus("working", "", utc.AddMilliseconds(2500), "PreToolUse", 1, 1, title, "PowerShell");
            var read = new PetStatus("working", "", utc.AddMilliseconds(2500), "PreToolUse", 1, 1, title, "Read");
            var thinking = new PetStatus("thinking", "", utc.AddMilliseconds(2500), "PostToolUse", 1, 0, title);
            if (PetWindow.ShouldRefreshDialogue(bash, shell, 2500, title, "跑命令", 10000) ||
                PetWindow.ShouldRefreshDialogue(bash, shell, 10000, title, "跑命令", 10000) ||
                PetWindow.ShouldRefreshDialogue(bash, thinking, 2500, title, "跑命令", 10000) ||
                PetWindow.ShouldRefreshDialogue(thinking, shell, 2500, title, "跑命令", 10000))
                throw new InvalidDataException("A same-category tool or a short work transition flickered.");
            if (PetWindow.ShouldRefreshDialogue(bash, read, 3499, title, "跑命令", 10000) ||
                !PetWindow.ShouldRefreshDialogue(read, read, 3500, title, "跑命令", 10000))
                throw new InvalidDataException("A deferred tool category did not refresh at its boundary.");
            if (PetWindow.ShouldRefreshDialogue(thinking, thinking, 4499, title, "跑命令", 10000) ||
                !PetWindow.ShouldRefreshDialogue(thinking, thinking, 4500, title, "跑命令", 10000))
                throw new InvalidDataException("A deferred empty tool category did not refresh at its boundary.");
            var untitled = new PetStatus("working", "", utc, "PreToolUse", 1, 1, null, "Bash");
            var renamed = new PetStatus("working", "", utc, "PreToolUse", 1, 1, title + " 2", "Bash");
            var busy = new PetStatus("working", "", utc, "PreToolUse", 2, 1, title, "Bash");
            var twoTools = new PetStatus("working", "", utc, "PreToolUse", 1, 2, title, "Bash");
            if (PetWindow.ShouldRefreshDialogue(untitled, bash, 0, null, "跑命令", 10000) ||
                PetWindow.ShouldRefreshDialogue(bash, renamed, 0, title, "跑命令", 10000) ||
                !PetWindow.ShouldRefreshDialogue(bash, busy, 0, title, "跑命令", 10000) ||
                !PetWindow.ShouldRefreshDialogue(busy, bash, 0, title, "跑命令", 10000) ||
                !PetWindow.ShouldRefreshDialogue(bash, twoTools, 0, title, "跑命令", 10000))
                throw new InvalidDataException("Work concurrency or title refresh behavior was incorrect.");
            var stop = new PetStatus("responded", "", utc, "Stop", 0, 0, title);
            var finalStop = new PetStatus("responded", "", utc.AddSeconds(1), "FinalStop", 0, 0, title);
            var completedTitle = new PetStatus("responded", "", utc.AddSeconds(1), "FinalStop", 0, 0, title + " 2");
            var untitledStop = new PetStatus("responded", "", utc, "Stop");
            if (PetWindow.ShouldRefreshDialogue(stop, finalStop, 10000, title, null, 4999) ||
                !PetWindow.ShouldRefreshDialogue(stop, finalStop, 10000, title, null, 5000) ||
                !PetWindow.ShouldRefreshDialogue(stop, completedTitle, 0, title, null, 0) ||
                !PetWindow.ShouldRefreshDialogue(untitledStop, finalStop, 0, null, null, 0))
                throw new InvalidDataException("Completion debounce hid a new task or repeated a fresh completion bubble.");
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
                    layout.DrawBubble(g, PetDialogue.NextResponded("润色子女战略工作总结"));
                    foreach (Point corner in new[] { Point.Empty, new Point(window.Right, window.Bottom) })
                    {
                        Rectangle menu = layout.MenuAt(corner);
                        if (!window.Contains(menu) || menu.Height != 6 * layout.RowHeight)
                            throw new InvalidDataException("The menu was clipped at " + size + " px.");
                        foreach (bool cycle in new[] { false, true })
                        foreach (bool bubbleVisible in new[] { false, true })
                        {
                            string[] labels = { "换个动作", cycle ? "停止轮播" : "轮播预览", "智能伴随",
                                "尺寸：" + size + "px（切换）", bubbleVisible ? "关闭常驻气泡" : "常驻显示气泡", "退出兜学姐" };
                            layout.DrawMenu(g, menu, -1, labels, true);
                            foreach (string label in labels)
                            {
                                SizeF text = g.MeasureString(label, font);
                                if (text.Width > menu.Width - 14 || text.Height > layout.RowHeight)
                                    throw new InvalidDataException("A menu label was clipped at " + size + " px: " + label);
                            }
                        }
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
            VerifyStatusMetadata(directory);
            Console.WriteLine("Preferences: atomic replacement, defaults, corrupt files, feet anchor and clamp verified.");
        }

        private static void VerifyStatusMetadata(string directory)
        {
            string isolated = Path.Combine(directory, "status-metadata");
            Directory.CreateDirectory(isolated);
            string path = Path.Combine(isolated, "status.json");
            var now = new DateTimeOffset(2026, 11, 17, 9, 18, 30, TimeSpan.Zero);
            var reader = new StatusFile(isolated, TimeSpan.FromSeconds(120));
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            var data = new System.Collections.Generic.Dictionary<string, object>
            {
                { "schemaVersion", 1 }, { "state", "working" }, { "message", "测试状态" },
                { "updatedAt", "2026-11-17T09:18:30Z" }, { "source", "self-test" }
            };
            try
            {
                File.WriteAllText(path, serializer.Serialize(data));
                ExpectStatusMetadata(reader.Read(now), null, null);
                foreach (object invalid in new object[] { null, 42, false, new object[0], " ", "\u0001" })
                {
                    data["taskTitle"] = invalid;
                    data["toolName"] = invalid;
                    File.WriteAllText(path, serializer.Serialize(data));
                    ExpectStatusMetadata(reader.Read(now), null, null);
                }
                data["taskTitle"] = new string('字', 41);
                data["toolName"] = "Read";
                File.WriteAllText(path, serializer.Serialize(data));
                ExpectStatusMetadata(reader.Read(now), null, "Read");
                data["taskTitle"] = "润色子女战略工作总结";
                data["toolName"] = new string('x', 65);
                File.WriteAllText(path, serializer.Serialize(data));
                ExpectStatusMetadata(reader.Read(now), "润色子女战略工作总结", null);
                data["taskTitle"] = new string('字', 40);
                data["toolName"] = new string('x', 64);
                File.WriteAllText(path, serializer.Serialize(data));
                ExpectStatusMetadata(reader.Read(now), (string)data["taskTitle"], (string)data["toolName"]);
                PetStatus stale = reader.Read(now.AddSeconds(120));
                if (stale.State != "stale" || stale.TaskTitle != null || stale.ToolName != null)
                    throw new InvalidDataException("Stale status retained optional task metadata.");
            }
            finally
            {
                File.Delete(path);
                Directory.Delete(isolated);
            }
            Console.WriteLine("Status metadata: missing, null, invalid, valid and stale optional fields verified.");
        }

        private static void ExpectStatusMetadata(PetStatus status, string taskTitle, string toolName)
        {
            if (status.State != "working" || status.Message != "测试状态" || status.TaskTitle != taskTitle ||
                status.ToolName != toolName)
                throw new InvalidDataException("Optional task metadata changed or invalidated the status.");
        }

        private static void ExpectDefaults(PetPreferences actual)
        {
            if (actual.DisplaySize != 192 || !actual.BubbleVisible || actual.Location.HasValue)
                throw new InvalidDataException("Missing or damaged preferences did not restore defaults.");
        }
    }
}
