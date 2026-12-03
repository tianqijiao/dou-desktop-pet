using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace DouDesktopPet
{
    internal sealed class PetPreferences
    {
        internal const int DefaultSize = 192;
        internal int DisplaySize = DefaultSize;
        internal bool BubbleVisible = true;
        internal Point? Location;

        internal static bool SupportsSize(int size)
        {
            return size == 128 || size == 192 || size == 256;
        }

        internal static PetPreferences Load(string directory)
        {
            try
            {
                using (var input = new FileStream(Path.Combine(directory, "preferences.json"), FileMode.Open,
                    FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(input, new UTF8Encoding(false, true)))
                {
                    if (input.Length > 4096)
                        return new PetPreferences();
                    var serializer = new JavaScriptSerializer { MaxJsonLength = 4096, RecursionLimit = 4 };
                    var data = serializer.DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
                    object version, x, y, size, bubble;
                    if (data != null && data.TryGetValue("schemaVersion", out version) && version is int &&
                        (int)version == 1 && data.TryGetValue("windowX", out x) && x is int &&
                        data.TryGetValue("windowY", out y) && y is int && data.TryGetValue("displaySize", out size) &&
                        size is int && SupportsSize((int)size) && data.TryGetValue("bubbleVisible", out bubble) && bubble is bool)
                        return new PetPreferences { Location = new Point((int)x, (int)y),
                            DisplaySize = (int)size, BubbleVisible = (bool)bubble };
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (FormatException) { }
            catch (OverflowException) { }
            return new PetPreferences();
        }

        internal bool Save(string directory)
        {
            return Location.HasValue && AtomicJson.Write(Path.Combine(directory, "preferences.json"), new
            {
                schemaVersion = 1, windowX = Location.Value.X, windowY = Location.Value.Y,
                displaySize = DisplaySize, bubbleVisible = BubbleVisible
            });
        }
    }

    internal static class AtomicJson
    {
        internal static bool Write(string path, object value)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(value), new UTF8Encoding(false));
                if (File.Exists(path))
                    File.Replace(temporary, path, null, true);
                else
                    File.Move(temporary, path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
