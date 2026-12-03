namespace Team7Books.Api.Services;

// Best-effort cleanup after SQLite has loaded/committed successfully. Never reads
// JSON, touches deprecated configured paths, or overwrites an existing archive.
internal static class LegacyDemoArchive
{
    public static void TryArchive(string directory, Action<string> warn)
    {
        var source = Path.Combine(directory, "bookstore-state.json");
        try
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(source); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("Legacy source is not a regular file.");
            // Cooperate with older API processes. If one owns the legacy store,
            // leave its file untouched instead of moving a live persistence file.
            using var ownership = new FileStream(source + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var archive = Path.Combine(directory, "legacy");
            Directory.CreateDirectory(archive);
            if ((File.GetAttributes(archive) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Archive directory is a link.");
            var destination = Path.Combine(archive, "bookstore-state.json");
            if (File.Exists(destination) || Directory.Exists(destination))
                destination = Path.Combine(archive, "bookstore-state-" + Guid.NewGuid().ToString("N") + ".json");
            File.Move(source, destination, overwrite: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            warn("Legacy demo JSON could not be archived; it was left untouched. SQLite remains active. Close older API processes or check archive permissions.");
        }
    }
}
