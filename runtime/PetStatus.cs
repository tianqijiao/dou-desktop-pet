using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace DouDesktopPet
{
    internal sealed class PetStatus
    {
        internal readonly string State;
        internal readonly string Message;
        internal readonly DateTimeOffset? UpdatedAt;
        internal readonly string Event;
        internal readonly int ActiveSessionCount;
        internal readonly int ActiveToolCount;
        internal readonly string TaskTitle;
        internal readonly string ToolName;

        internal PetStatus(string state, string message, DateTimeOffset? updatedAt = null, string eventName = null,
            int activeSessionCount = 0, int activeToolCount = 0, string taskTitle = null, string toolName = null)
        {
            State = state;
            Message = message;
            UpdatedAt = updatedAt;
            Event = eventName;
            ActiveSessionCount = activeSessionCount;
            ActiveToolCount = activeToolCount;
            TaskTitle = taskTitle;
            ToolName = toolName;
        }

        internal bool IsGreetingAt(DateTimeOffset now)
        {
            if (State != "idle" || Event != "SessionStart" || !UpdatedAt.HasValue)
                return false;
            TimeSpan age = now - UpdatedAt.Value;
            return age >= TimeSpan.Zero && age <= TimeSpan.FromSeconds(10);
        }
    }

    internal sealed class StatusFile
    {
        private const int MaxBytes = 16384;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly HashSet<string> States = new HashSet<string>(StringComparer.Ordinal)
        {
            "idle", "thinking", "working", "waiting_user", "responded", "disconnected", "error"
        };
        private static readonly string[] TimestampFormats =
        {
            "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
            "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"
        };
        private static readonly PetStatus Missing = new PetStatus("missing", PetDialogue.QuietIdle);
        private static readonly PetStatus Invalid = new PetStatus("invalid", "状态有点迷糊，歇会儿等你叫我~");
        private static readonly PetStatus Unreadable = new PetStatus("unreadable", "状态文件正忙，等会儿再看~");

        private readonly string path;
        private readonly TimeSpan staleAfter;
        private readonly byte[] buffer = new byte[MaxBytes + 1];
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer
        {
            MaxJsonLength = MaxBytes,
            RecursionLimit = 12
        };

        internal StatusFile(string stateDirectory, TimeSpan staleAfter)
        {
            path = Path.Combine(stateDirectory, "status.json");
            this.staleAfter = staleAfter;
        }

        internal PetStatus Read(DateTimeOffset now)
        {
            try
            {
                int length = 0;
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    while (length < buffer.Length)
                    {
                        int read = file.Read(buffer, length, buffer.Length - length);
                        if (read == 0)
                            break;
                        length += read;
                    }
                }
                if (length == 0 || length > MaxBytes)
                    return Invalid;

                int offset = length >= 3 && buffer[0] == 0xef && buffer[1] == 0xbb && buffer[2] == 0xbf ? 3 : 0;
                return Parse(Utf8.GetString(buffer, offset, length - offset), now);
            }
            catch (FileNotFoundException) { return Missing; }
            catch (DirectoryNotFoundException) { return Missing; }
            catch (IOException) { return Unreadable; }
            catch (UnauthorizedAccessException) { return Unreadable; }
            catch (ArgumentException) { return Invalid; }
            catch (InvalidOperationException) { return Invalid; }
            catch (FormatException) { return Invalid; }
            catch (OverflowException) { return Invalid; }
        }

        private PetStatus Parse(string content, DateTimeOffset now)
        {
            var data = serializer.DeserializeObject(content) as Dictionary<string, object>;
            object version;
            if (data == null || !data.TryGetValue("schemaVersion", out version) || !(version is int) || (int)version != 1)
                return Invalid;

            string state = ReadShortText(data, "state", 32);
            string message = ReadShortText(data, "message", 80);
            string source = ReadShortText(data, "source", 32);
            string eventName = ReadShortText(data, "event", 80);
            string time = ReadShortText(data, "updatedAt", 40);
            DateTimeOffset updatedAt;
            if (!States.Contains(state) || message == null || (data.ContainsKey("event") && eventName == null) ||
                (source != "workbuddy-hook" && source != "self-test") ||
                !DateTimeOffset.TryParseExact(time, TimestampFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out updatedAt) ||
                updatedAt.Offset != TimeSpan.Zero || updatedAt - now > TimeSpan.FromSeconds(30))
                return Invalid;

            int sessions = ReadCount(data, "activeSessionCount");
            int tools = ReadCount(data, "activeToolCount");
            string taskTitle = ReadShortText(data, "taskTitle", 40);
            string toolName = ReadShortText(data, "toolName", 64);
            if (now - updatedAt >= staleAfter)
                return new PetStatus("stale", "歇一会儿，随时等你发号施令~", updatedAt, eventName, sessions, tools);
            return new PetStatus(state, message, updatedAt, eventName, sessions, tools, taskTitle, toolName);
        }

        private static int ReadCount(Dictionary<string, object> data, string name)
        {
            object value;
            return data.TryGetValue(name, out value) && value is int ? Math.Max(0, (int)value) : 0;
        }

        private static string ReadShortText(Dictionary<string, object> data, string name, int maxLength)
        {
            object value;
            if (!data.TryGetValue(name, out value))
                return null;
            string text = value as string;
            if (String.IsNullOrWhiteSpace(text) || text.Length > maxLength)
                return null;
            foreach (char c in text)
            {
                if (Char.IsControl(c))
                    return null;
            }
            return text;
        }
    }
}
