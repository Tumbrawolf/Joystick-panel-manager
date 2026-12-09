using System.Text;

namespace ClaudFlight.Core.Profiles;

/// <summary>Saving files so a crash or power cut mid-save never leaves a half-written one.</summary>
public static class SafeFile
{
    /// <summary>Writes the text to a temporary file next to path, makes sure it's on the disk, then
    /// swaps it in. Until the swap the old file is untouched; after it the new one is complete.</summary>
    public static void WriteAllText(string path, string text)
    {
        var temp = path + ".saving";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}
