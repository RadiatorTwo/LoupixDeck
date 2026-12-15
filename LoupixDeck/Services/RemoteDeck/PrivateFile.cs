namespace LoupixDeck.Services.RemoteDeck;

/// <summary>Writes files that hold secrets or pairings.</summary>
internal static class PrivateFile
{
    /// <summary>Replaces <paramref name="path"/> in one step, so a crash never leaves half a file.
    /// Only the user can read it: by file mode on Unix, by the profile folder's permissions on Windows.</summary>
    public static void Write(string path, byte[] content)
    {
        string temporary = path + ".tmp";
        File.Delete(temporary);

        FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        using (FileStream stream = new(temporary, options))
        {
            stream.Write(content);
            stream.Flush(true);
        }

        File.Move(temporary, path, true);
    }
}
