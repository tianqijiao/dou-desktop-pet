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
                case "responded":
                    id = IndexOf("07-high-five") >= 0 ? "07-high-five" : "08-memo";
                    break;
                case "stale": id = "02-stretch"; break;
                case "error":
                case "invalid":
                case "unreadable":
                case "disconnected": id = "06-listen"; break;
                default: id = "01-knee-blink"; break;
            }
            int index = IndexOf(id);
            return index >= 0 ? index : Math.Max(0, IndexOf("01-knee-blink"));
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
        private enum FollowStage
        {
            None,
            SessionGreeting,
            CompletionFirst,
            CompletionSecond,
            StaleStretch
        }

        private readonly MotionPack pack;
        private readonly Random random;
        private readonly int calmIndex;
        private readonly int waveIndex;
        private readonly int runIndex;
        private readonly int memoIndex;
        private readonly int[] clickIndices;
        private readonly List<int> idleChoices;
        private readonly int[] workIndices;
        private int baseIndex;
        private long baseStartedAt;
        private int requestedIndex = -1;
        private string requestedState;
        private bool requestedConcurrentWork;
        private DateTimeOffset? greetingStamp;
        private DateTimeOffset? respondedStamp;
        private long greetingDeadline;
        private FollowStage followStage;
        private bool completionMemoFirst;
        private int completionSecondIndex = -1;
        private long completionStartedAt = -1;
        private bool workActivityChanged;
        private bool calmEligible;
        private bool idleAutonomous;
        private bool idleActivityStarted;
        private int idleLoops;
        private int lastIdleIndex = -1;
        private long nextIdleAt = -1;
        private int nextClick;
        private int interactionIndex = -1;
        private long interactionStartedAt;
        private long interactionPauseStartedAt;
        internal bool Interacting { get { return interactionIndex >= 0; } }
        internal bool Dragging { get; private set; }
        internal bool IsIdleAutonomous { get { return idleAutonomous; } }
        internal string Mode { get; private set; }
        internal int ActionIndex { get { return Interacting ? interactionIndex : baseIndex; } }
        internal MotionAction Action { get { return pack.Actions[ActionIndex]; } }

        internal MotionPlayback(MotionPack pack) : this(pack, new Random())
        {
        }

        internal MotionPlayback(MotionPack pack, int randomSeed) : this(pack, new Random(randomSeed))
        {
        }

        private MotionPlayback(MotionPack pack, Random random)
        {
            this.pack = pack;
            this.random = random;
            calmIndex = Math.Max(0, pack.IndexOf("01-knee-blink"));
            waveIndex = pack.IndexOf("07-high-five");
            runIndex = pack.IndexOf("05-run");
            memoIndex = pack.IndexOf("08-memo");
            clickIndices = AvailableIndices("07-high-five", "02-stretch", "06-listen", "08-memo");
            idleChoices = new List<int>();
            foreach (int index in AvailableIndices("06-listen", "03-thinking", "07-high-five", "02-stretch"))
            {
                int weight = pack.Actions[index].Id == "02-stretch" ? 2 : 3;
                for (int choice = 0; choice < weight; choice++)
                    idleChoices.Add(index);
            }
            workIndices = AvailableIndices("03-thinking", "04-notes", "05-run");
            baseIndex = calmIndex;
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
            bool freshGreeting = status.IsGreetingAt(utcNow);
            bool greeting = index == waveIndex && freshGreeting;
            DateTimeOffset? stamp = freshGreeting ? status.UpdatedAt : null;
            DateTimeOffset? replyStamp = status.State == "responded" ? status.UpdatedAt : null;
            bool concurrentWork = IsWorkState(status.State) &&
                (status.ActiveSessionCount > 1 || status.ActiveToolCount >= 2);
            calmEligible = status.State == "idle" || status.State == "missing" ||
                status.State == "stale" || status.State == "responded";
            if (status.State == "responded" && (followStage == FollowStage.CompletionFirst ||
                followStage == FollowStage.CompletionSecond) && completionStartedAt >= 0 &&
                nowMs - completionStartedAt < 5000)
            {
                respondedStamp = replyStamp;
                requestedIndex = index;
                requestedState = status.State;
                return false;
            }
            // A completed finite sequence must not restart on an unchanged poll.
            if (requestedIndex == index && requestedState == status.State && greetingStamp == stamp &&
                respondedStamp == replyStamp && requestedConcurrentWork == concurrentWork)
                return false;
            if (IsWorkState(requestedState) && IsWorkState(status.State) && followStage == FollowStage.None)
            {
                requestedIndex = index;
                requestedState = status.State;
                requestedConcurrentWork = concurrentWork;
                if (concurrentWork && runIndex >= 0 && baseIndex != runIndex)
                {
                    Select(runIndex, SelectionTime(nowMs));
                    workActivityChanged = false;
                    return !Interacting;
                }
                return false;
            }
            int previousRequestedIndex = requestedIndex;
            workActivityChanged = false;
            requestedIndex = index;
            requestedState = status.State;
            requestedConcurrentWork = concurrentWork;
            greetingStamp = stamp;
            respondedStamp = replyStamp;
            followStage = FollowStage.None;
            completionSecondIndex = -1;
            completionStartedAt = -1;
            greetingDeadline = 0;
            if (greeting)
            {
                followStage = FollowStage.SessionGreeting;
                greetingDeadline = nowMs + Math.Max(0,
                    (long)Math.Ceiling((stamp.Value.AddSeconds(10) - utcNow).TotalMilliseconds));
            }
            else if (status.State == "responded")
            {
                completionStartedAt = SelectionTime(nowMs);
                if (waveIndex >= 0 && memoIndex >= 0)
                {
                    index = completionMemoFirst ? memoIndex : waveIndex;
                    completionSecondIndex = completionMemoFirst ? waveIndex : memoIndex;
                    completionMemoFirst = !completionMemoFirst;
                    followStage = FollowStage.CompletionFirst;
                }
                else if (waveIndex >= 0)
                {
                    index = waveIndex;
                    followStage = FollowStage.CompletionFirst;
                }
                else if (memoIndex >= 0)
                {
                    index = memoIndex;
                    followStage = FollowStage.CompletionFirst;
                }
                else
                    index = calmIndex;
            }
            else if (status.State == "stale" && pack.Actions[index].Id == "02-stretch")
                followStage = FollowStage.StaleStretch;

            if (idleAutonomous && calmEligible && followStage == FollowStage.None && !freshGreeting && status.State != "responded")
                return false;
            bool wasAutonomous = idleAutonomous;
            long plannedIdleAt = nextIdleAt;
            idleAutonomous = false;
            idleActivityStarted = false;
            nextIdleAt = -1;
            if (baseIndex == index && followStage == FollowStage.None && !wasAutonomous &&
                previousRequestedIndex == index)
            {
                if (calmEligible && !freshGreeting && plannedIdleAt >= 0)
                    nextIdleAt = plannedIdleAt;
                else
                    PlanIdle(SelectionTime(nowMs));
                return false;
            }
            Select(index, SelectionTime(nowMs));
            PlanIdle(SelectionTime(nowMs));
            return !Interacting;
        }

        internal void Interact(long nowMs)
        {
            CancelIdleActivity(nowMs);
            if (Dragging || clickIndices.Length == 0)
                return;
            BeginInteraction(clickIndices[nextClick], nowMs);
            nextClick = (nextClick + 1) % clickIndices.Length;
        }

        internal void StartDrag(long nowMs)
        {
            if (Dragging)
                return;
            CancelIdleActivity(nowMs);
            BeginInteraction(runIndex >= 0 ? runIndex : calmIndex, nowMs);
            Dragging = true;
        }

        internal void EndDrag(long nowMs)
        {
            if (!Dragging)
                return;
            Dragging = false;
            if (waveIndex >= 0)
                BeginInteraction(waveIndex, nowMs);
            else
                EndInteraction(nowMs);
        }

        private void BeginInteraction(int index, long nowMs)
        {
            if (!Interacting)
                interactionPauseStartedAt = nowMs;
            interactionIndex = index;
            interactionStartedAt = nowMs;
        }

        private void EndInteraction(long nowMs)
        {
            if (!Interacting)
                return;
            long paused = Math.Max(0, nowMs - interactionPauseStartedAt);
            baseStartedAt += paused;
            if (nextIdleAt >= 0)
                nextIdleAt += paused;
            interactionIndex = -1;
            Dragging = false;
        }

        internal void Next(long nowMs)
        {
            EndInteraction(nowMs);
            Mode = "selected";
            ClearFollowActivity();
            Select((baseIndex + 1) % pack.Actions.Length, nowMs);
        }

        internal void ToggleCycle(long nowMs)
        {
            EndInteraction(nowMs);
            Mode = Mode == "cycle" ? "selected" : "cycle";
            ClearFollowActivity();
            baseStartedAt = nowMs;
        }

        internal void Follow(PetStatus status, DateTimeOffset utcNow, long nowMs)
        {
            EndInteraction(nowMs);
            if (status.State == "responded" && requestedState == "responded" &&
                respondedStamp == status.UpdatedAt)
            {
                if (Mode == "follow-state")
                    return;
                Mode = "follow-state";
                calmEligible = true;
                SettleCalm(nowMs);
                return;
            }
            Mode = "follow-state";
            requestedIndex = -1;
            requestedState = null;
            greetingStamp = null;
            respondedStamp = null;
            ClearFollowActivity();
            baseStartedAt = nowMs;
            FollowStatus(status, utcNow, nowMs);
        }

        internal bool Update(long nowMs)
        {
            bool resumed = Interacting;
            if (Interacting)
            {
                if (Dragging || Elapsed(nowMs) < Action.CycleDurationMs)
                    return false;
                EndInteraction(nowMs);
            }
            long elapsed = Elapsed(nowMs);
            if (Mode == "cycle" && elapsed >= Math.Max(4000, Math.Min(12000, Action.CycleDurationMs * 2)))
            {
                Select((baseIndex + 1) % pack.Actions.Length, nowMs);
                return true;
            }
            if (Mode != "follow-state")
                return resumed;
            if (followStage == FollowStage.SessionGreeting && (elapsed >= Action.CycleDurationMs || nowMs >= greetingDeadline))
            {
                SettleCalm(nowMs);
                return true;
            }
            if (followStage == FollowStage.CompletionFirst &&
                elapsed >= (long)CompletionLoopsFor(Action) * Action.CycleDurationMs)
            {
                long nextStartedAt = baseStartedAt + (long)CompletionLoopsFor(Action) * Action.CycleDurationMs;
                if (completionSecondIndex >= 0)
                {
                    followStage = FollowStage.CompletionSecond;
                    Select(completionSecondIndex, nextStartedAt);
                    elapsed = Elapsed(nowMs);
                }
                else
                    SettleCalm(nowMs);
                resumed = true;
            }
            if ((followStage == FollowStage.CompletionSecond &&
                elapsed >= (long)CompletionLoopsFor(Action) * Action.CycleDurationMs) ||
                (followStage == FollowStage.StaleStretch && elapsed >= Action.CycleDurationMs))
            {
                SettleCalm(nowMs);
                return true;
            }
            if (idleAutonomous && elapsed >= (long)idleLoops * Action.CycleDurationMs)
            {
                SettleCalm(nowMs);
                return true;
            }
            if (followStage == FollowStage.None && !Interacting && workIndices.Length >= 2 &&
                IsWorkState(requestedState))
            {
                int cycle = Action.CycleDurationMs;
                int workLoops = WorkLoopsFor(Action);
                if (elapsed >= (long)workLoops * cycle)
                {
                    int previous = Array.IndexOf(workIndices, baseIndex);
                    int choice = random.Next(workIndices.Length - (previous >= 0 ? 1 : 0));
                    if (previous >= 0 && choice >= previous)
                        choice++;
                    Select(workIndices[choice], baseStartedAt + (long)workLoops * cycle);
                    workActivityChanged = true;
                    return true;
                }
            }
            if (calmEligible && followStage == FollowStage.None && !idleAutonomous && baseIndex == calmIndex &&
                nextIdleAt >= 0 && nowMs >= nextIdleAt)
                return StartIdleActivity(nowMs) || resumed;
            return resumed;
        }

        internal bool ConsumeIdleActivityStarted()
        {
            bool started = idleActivityStarted;
            idleActivityStarted = false;
            return started;
        }

        internal bool ConsumeWorkActivityChanged()
        {
            bool changed = workActivityChanged;
            workActivityChanged = false;
            return changed;
        }

        internal void SetNextIdleAtForTest(long nowMs)
        {
            nextIdleAt = nowMs;
        }

        private int[] AvailableIndices(params string[] ids)
        {
            var indices = new List<int>();
            foreach (string id in ids)
            {
                int index = pack.IndexOf(id);
                if (index >= 0)
                    indices.Add(index);
            }
            return indices.ToArray();
        }

        private long SelectionTime(long nowMs)
        {
            return Interacting ? interactionPauseStartedAt : nowMs;
        }

        private static bool IsWorkState(string state)
        {
            return state == "thinking" || state == "working";
        }

        private static int WorkLoopsFor(MotionAction action)
        {
            return Math.Max(2, (int)Math.Ceiling(10500.0 / action.CycleDurationMs));
        }

        private static int CompletionLoopsFor(MotionAction action)
        {
            return Math.Max(2, (int)Math.Ceiling(8800.0 / action.CycleDurationMs));
        }

        private void ClearFollowActivity()
        {
            followStage = FollowStage.None;
            completionSecondIndex = -1;
            completionStartedAt = -1;
            workActivityChanged = false;
            idleAutonomous = false;
            idleActivityStarted = false;
            nextIdleAt = -1;
        }

        private void CancelIdleActivity(long nowMs)
        {
            if (!idleAutonomous)
                return;
            idleAutonomous = false;
            idleActivityStarted = false;
            nextIdleAt = -1;
            Select(calmIndex, SelectionTime(nowMs));
            PlanIdle(SelectionTime(nowMs));
        }

        private void SettleCalm(long nowMs)
        {
            ClearFollowActivity();
            Select(calmIndex, nowMs);
            PlanIdle(nowMs);
        }

        private void PlanIdle(long nowMs)
        {
            if (calmEligible && followStage == FollowStage.None && !idleAutonomous && baseIndex == calmIndex)
                nextIdleAt = nowMs + random.Next(10000, 18001);
        }

        private bool StartIdleActivity(long nowMs)
        {
            if (idleChoices.Count == 0)
            {
                PlanIdle(nowMs);
                return false;
            }
            List<int> choices = idleChoices.FindAll(delegate(int index) { return index != lastIdleIndex; });
            if (choices.Count == 0)
                choices = idleChoices;
            lastIdleIndex = choices[random.Next(choices.Count)];
            Select(lastIdleIndex, nowMs);
            idleLoops = Math.Max(2, (int)Math.Ceiling(6800.0 / Action.CycleDurationMs));
            idleAutonomous = true;
            idleActivityStarted = true;
            nextIdleAt = -1;
            return true;
        }

        private void Select(int index, long nowMs)
        {
            baseIndex = index;
            baseStartedAt = nowMs;
        }
    }
}
