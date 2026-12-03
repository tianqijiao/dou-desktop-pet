using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DouDesktopPet
{
    internal sealed class MotionAction : IDisposable
    {
        internal readonly string Id;
        internal readonly string Name;
        internal readonly string Cue;
        internal readonly int[] FrameIndices;
        internal readonly int[] DurationsMs;
        internal readonly int CycleDurationMs;
        internal readonly Bitmap[] Frames;

        internal MotionAction(string id, string name, string cue, Bitmap[] frames, int[] indices, int[] durations)
        {
            Id = id;
            Name = name;
            Cue = cue;
            Frames = frames;
            FrameIndices = indices;
            DurationsMs = durations;
            foreach (int duration in durations)
                CycleDurationMs += duration;
        }

        internal int SequenceAt(long elapsedMs)
        {
            long withinCycle = Math.Max(0, elapsedMs) % CycleDurationMs;
            for (int i = 0; i < DurationsMs.Length; i++)
            {
                if (withinCycle < DurationsMs[i])
                    return i;
                withinCycle -= DurationsMs[i];
            }
            return 0;
        }

        internal Bitmap FrameAt(long elapsedMs)
        {
            return Frames[FrameIndices[SequenceAt(elapsedMs)]];
        }

        public void Dispose()
        {
            foreach (Bitmap frame in Frames)
                frame.Dispose();
        }
    }

    internal sealed class MotionPack : IDisposable
    {
        private const int MaxManifestBytes = 262144;
        private const int MaxAtlasFrames = 64;
        private const int MaxLoadedFrames = 512;
        internal readonly string DirectoryPath;
        internal readonly MotionAction[] Actions;

        private MotionPack(string directory, MotionAction[] actions)
        {
            DirectoryPath = directory;
            Actions = actions;
        }

        internal static MotionPack Load(string directory)
        {
            string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string path = Path.Combine(root, "motions.json");
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0 || bytes.Length > MaxManifestBytes)
                throw new InvalidDataException("motions.json is empty or exceeds 256 KiB.");
            int offset = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
            var serializer = new JavaScriptSerializer { MaxJsonLength = MaxManifestBytes, RecursionLimit = 16 };
            var data = serializer.DeserializeObject(new UTF8Encoding(false, true).GetString(bytes, offset,
                bytes.Length - offset)) as Dictionary<string, object>;
            if (data == null || ReadInt(data, "schemaVersion") != 1 ||
                ReadInt(data, "frameSize") != PetArtwork.TargetSize)
                throw new InvalidDataException("The motion pack requires schemaVersion 1 and frameSize 256.");
            object value;
            object[] definitions = data.TryGetValue("actions", out value) ? value as object[] : null;
            if (definitions == null || definitions.Length == 0 || definitions.Length > 32)
                throw new InvalidDataException("A motion pack must contain 1 to 32 actions.");

            var actions = new List<MotionAction>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int loadedFrames = 0;
            try
            {
                foreach (object definition in definitions)
                {
                    var action = definition as Dictionary<string, object>;
                    if (action == null)
                        throw new InvalidDataException("Each motion action must be an object.");
                    string id = ReadText(action, "id", 64);
                    if (!Regex.IsMatch(id, "^[a-z0-9][a-z0-9-]*$") || !ids.Add(id))
                        throw new InvalidDataException("Motion action IDs must be unique lowercase IDs.");
                    string name = ReadText(action, "name", 40);
                    string cue = ReadText(action, "cue", 40);
                    int[] indices = ReadIntegers(action, "frames");
                    int[] durations = ReadIntegers(action, "durationsMs");
                    if (indices.Length == 0 || indices.Length > 256 || indices.Length != durations.Length)
                        throw new InvalidDataException("Each motion needs matching frames and durationsMs arrays.");
                    int cycle = 0;
                    foreach (int duration in durations)
                    {
                        if (duration < 30 || duration > 60000)
                            throw new InvalidDataException("Motion frame durations must be 30 to 60000 ms.");
                        cycle += duration;
                    }
                    if (cycle > 300000)
                        throw new InvalidDataException("A motion cycle may not exceed five minutes.");
                    string atlas = ReadText(action, "atlas", 240);
                    string atlasPath = Path.GetFullPath(Path.Combine(root, atlas));
                    if (Path.IsPathRooted(atlas) || !atlasPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("A motion atlas must be inside its motion pack directory.");
                    Bitmap[] frames = LoadAtlas(atlasPath, indices, ref loadedFrames);
                    actions.Add(new MotionAction(id, name, cue, frames, indices, durations));
                }
                return new MotionPack(root.TrimEnd(Path.DirectorySeparatorChar), actions.ToArray());
            }
            catch
            {
                foreach (MotionAction action in actions)
                    action.Dispose();
                throw;
            }
        }

        private static Bitmap[] LoadAtlas(string path, int[] indices, ref int loadedFrames)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var image = Image.FromStream(stream, true, true))
            {
                const int size = PetArtwork.TargetSize;
                if (image.RawFormat.Guid != ImageFormat.Png.Guid || image.Height != size ||
                    image.Width % size != 0 || image.Width < size || image.Width > size * MaxAtlasFrames)
                    throw new InvalidDataException("Motion atlases must be horizontal PNG strips of 256 x 256 frames.");
                int count = image.Width / size;
                if (loadedFrames + count > MaxLoadedFrames)
                    throw new InvalidDataException("A motion pack may contain at most " + MaxLoadedFrames + " atlas frames.");
                foreach (int index in indices)
                    if (index < 0 || index >= count)
                        throw new InvalidDataException("A motion frame index is outside its atlas.");

                var frames = new Bitmap[count];
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        frames[i] = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                        using (Graphics graphics = Graphics.FromImage(frames[i]))
                        {
                            graphics.CompositingMode = CompositingMode.SourceCopy;
                            graphics.DrawImage(image, new Rectangle(0, 0, size, size),
                                new Rectangle(i * size, 0, size, size), GraphicsUnit.Pixel);
                        }
                        AlphaPixels alpha = AlphaPixels.Measure(frames[i]);
                        if (alpha.Clear + alpha.Partial == 0 || alpha.Partial + alpha.Opaque == 0 ||
                            alpha.InvalidPremultiply != 0)
                            throw new InvalidDataException("Every atlas frame needs visible pixels and alpha transparency.");
                    }
                    loadedFrames += count;
                    return frames;
                }
                catch
                {
                    foreach (Bitmap frame in frames)
                        if (frame != null)
                            frame.Dispose();
                    throw;
                }
            }
        }

        internal int ActionForState(string state)
        {
            return ActionForState(new PetStatus(state, ""), DateTimeOffset.UtcNow);
        }

        internal int ActionForState(PetStatus status, DateTimeOffset utcNow)
        {
            string id;
            switch (status.State)
            {
                case "thinking": id = "03-thinking"; break;
                case "working":
                    id = status.ActiveSessionCount > 1 || status.ActiveToolCount >= 2 ? "05-run" : "04-notes";
                    break;
                case "idle":
                    id = status.IsGreetingAt(utcNow) ? "07-high-five" : "01-knee-blink";
                    break;
                case "waiting_user": id = "06-listen"; break;
                case "responded": id = "08-memo"; break;
                case "stale": id = "02-stretch"; break;
                case "error":
                case "invalid":
                case "unreadable":
                case "disconnected": id = "06-listen"; break;
                default: id = "01-knee-blink"; break;
            }
            return Math.Max(0, IndexOf(id));
        }

        internal int IndexOf(string id)
        {
            for (int i = 0; i < Actions.Length; i++)
                if (Actions[i].Id == id)
                    return i;
            return -1;
        }

        private static int ReadInt(Dictionary<string, object> data, string name)
        {
            object value;
            if (!data.TryGetValue(name, out value) || !(value is int))
                throw new InvalidDataException("Motion field '" + name + "' must be a whole number.");
            return (int)value;
        }

        private static int[] ReadIntegers(Dictionary<string, object> data, string name)
        {
            object value;
            object[] values = data.TryGetValue(name, out value) ? value as object[] : null;
            if (values == null || values.Length > 256)
                throw new InvalidDataException("Motion field '" + name + "' must be an integer array.");
            var result = new int[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                if (!(values[i] is int))
                    throw new InvalidDataException("Motion field '" + name + "' must contain whole numbers.");
                result[i] = (int)values[i];
            }
            return result;
        }

        private static string ReadText(Dictionary<string, object> data, string name, int maxLength)
        {
            object value;
            string text = data.TryGetValue(name, out value) ? value as string : null;
            if (String.IsNullOrWhiteSpace(text) || text.Length > maxLength)
                throw new InvalidDataException("Motion field '" + name + "' is missing or too long.");
            foreach (char c in text)
                if (Char.IsControl(c))
                    throw new InvalidDataException("Motion text may not contain control characters.");
            return text;
        }

        public void Dispose()
        {
            foreach (MotionAction action in Actions)
                action.Dispose();
        }
    }

    internal sealed class MotionPlayback
    {
        private readonly MotionPack pack;
        private int baseIndex;
        private long baseStartedAt;
        private int requestedIndex = -1;
        private DateTimeOffset? greetingStamp;
        private long greetingDeadline;
        private int followLoops;
        private readonly int waveIndex;
        private long interactionStartedAt;
        internal bool Interacting { get; private set; }
        internal string Mode { get; private set; }
        internal int ActionIndex { get { return Interacting ? waveIndex : baseIndex; } }
        internal MotionAction Action { get { return pack.Actions[ActionIndex]; } }

        internal MotionPlayback(MotionPack pack)
        {
            this.pack = pack;
            waveIndex = pack.IndexOf("07-high-five");
            Mode = "follow-state";
        }

        internal long Elapsed(long nowMs)
        {
            return Math.Max(0, nowMs - (Interacting ? interactionStartedAt : baseStartedAt));
        }

        internal bool FollowStatus(PetStatus status, DateTimeOffset utcNow, long nowMs)
        {
            if (Mode != "follow-state")
                return false;
            int index = pack.ActionForState(status, utcNow);
            bool greeting = index == waveIndex && status.IsGreetingAt(utcNow);
            DateTimeOffset? stamp = greeting ? status.UpdatedAt : null;
            // Remember the request even after a finite action has returned to idle.
            if (requestedIndex == index && greetingStamp == stamp)
                return false;
            requestedIndex = index;
            greetingStamp = stamp;
            followLoops = 0;
            if (greeting)
            {
                followLoops = 1;
                greetingDeadline = nowMs + (long)(stamp.Value.AddSeconds(10) - utcNow).TotalMilliseconds;
            }
            else if (status.State == "responded" && pack.Actions[index].Id == "08-memo")
                followLoops = 2;
            // Repeated idle polls after a greeting must also preserve the idle animation's phase.
            if (baseIndex == index && followLoops == 0)
                return false;
            Select(index, Interacting ? interactionStartedAt : nowMs);
            return !Interacting;
        }

        internal void Interact(long nowMs)
        {
            if (waveIndex < 0)
                return;
            EndInteraction(nowMs);
            interactionStartedAt = nowMs;
            Interacting = true;
        }

        private void EndInteraction(long nowMs)
        {
            if (!Interacting)
                return;
            baseStartedAt += nowMs - interactionStartedAt;
            Interacting = false;
        }

        internal void Next(long nowMs)
        {
            EndInteraction(nowMs);
            Mode = "selected";
            Select((baseIndex + 1) % pack.Actions.Length, nowMs);
        }

        internal void ToggleCycle(long nowMs)
        {
            EndInteraction(nowMs);
            Mode = Mode == "cycle" ? "selected" : "cycle";
            baseStartedAt = nowMs;
        }

        internal void Follow(PetStatus status, DateTimeOffset utcNow, long nowMs)
        {
            EndInteraction(nowMs);
            Mode = "follow-state";
            requestedIndex = -1;
            baseStartedAt = nowMs;
            FollowStatus(status, utcNow, nowMs);
        }

        internal bool Update(long nowMs)
        {
            bool resumed = Interacting;
            if (Interacting)
            {
                if (Elapsed(nowMs) < Action.CycleDurationMs)
                    return false;
                EndInteraction(nowMs);
            }
            long elapsed = Elapsed(nowMs);
            if (Mode == "cycle" && elapsed >= Math.Max(4000, Math.Min(12000, Action.CycleDurationMs * 2)))
            {
                Select((baseIndex + 1) % pack.Actions.Length, nowMs);
                return true;
            }
            if (Mode == "follow-state" && followLoops > 0 &&
                (elapsed >= (long)followLoops * Action.CycleDurationMs || (greetingStamp.HasValue && nowMs > greetingDeadline)))
            {
                followLoops = 0;
                Select(Math.Max(0, pack.IndexOf("01-knee-blink")), nowMs);
                return true;
            }
            return resumed;
        }

        private void Select(int index, long nowMs)
        {
            baseIndex = index;
            baseStartedAt = nowMs;
        }
    }
}
