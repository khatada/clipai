using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.Json.Serialization;

internal sealed record AiVersion(int Number, string Text, string? Instruction = null, DateTimeOffset? Created = null, string? Name = null);

internal sealed record WorkspaceItem(
    string Title, string? Source, string Instruction, string Result, bool HasResult, Guid? ImageId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AiVersion[]? AiVersions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FilePath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FileEncoding = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FileNewLine = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long FileLastWriteUtc = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long FileLength = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FileDirty = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NoteRtf = null);

internal sealed record WorkspaceSnapshot(
    int SelectedIndex, int NextItemNumber, List<WorkspaceItem> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DarkMode = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool TransparentBackground = false);

internal sealed class WorkspaceStore : IDisposable
{
    internal const string SnapshotFileName = "workspace.json";

    private readonly string directory;
    private readonly string snapshotPath;
    private readonly FileStream lease;

    public WorkspaceStore(string directory)
    {
        this.directory = directory;
        Directory.CreateDirectory(directory);
        snapshotPath = Path.Combine(directory, SnapshotFileName);
        // Prevent another ClipAI window from overwriting this session.
        lease = File.Open(Path.Combine(directory, "workspace.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    public WorkspaceSnapshot? Load()
    {
        if (!File.Exists(snapshotPath))
            return null;

        using var file = File.OpenRead(snapshotPath);
        var snapshot = JsonSerializer.Deserialize<WorkspaceSnapshot>(file);
        if (snapshot?.Items is null || snapshot.NextItemNumber < 1 ||
            snapshot.Items.Any(item => item is null || item.Title is null ||
                (item.ImageId is null && (item.Source is null || item.Instruction is null || item.Result is null ||
                    (item.AiVersions?.Any(version => version is null || version.Text is null) ?? false)))))
            throw new InvalidDataException("Invalid workspace snapshot.");

        return snapshot;
    }

    internal Bitmap LoadThumbnail(Guid id)
    {
        using var stream = File.OpenRead(ImagePath(id));
        using var image = Image.FromStream(stream);
        var ratio = Math.Min(1d, Math.Min(235d / image.Width, 135d / image.Height));
        using var small = image.GetThumbnailImage(Math.Max(1, (int)(ratio * image.Width)),
            Math.Max(1, (int)(ratio * image.Height)), null, IntPtr.Zero);
        return new Bitmap(small);
    }

    public Bitmap LoadImage(Guid id)
    {
        using var stream = File.OpenRead(ImagePath(id));
        using var decoded = Image.FromStream(stream);
        return new Bitmap(decoded);
    }

    public void SaveImage(Guid id, Image image)
    {
        var path = ImagePath(id);
        if (!File.Exists(path))
            WriteAtomic(path, file => image.Save(file, ImageFormat.Png));
    }

    public void Save(WorkspaceSnapshot snapshot, Guid[]? retained = null)
    {
        WriteAtomic(snapshotPath, file => JsonSerializer.Serialize(file, snapshot));

        var imageIds = snapshot.Items.Select(item => item.ImageId).OfType<Guid>().ToHashSet();
        if (retained is not null)
            imageIds.UnionWith(retained);
        // Only collect image files once the new snapshot is committed.
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.png"))
            {
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id) && !imageIds.Contains(id))
                    File.Delete(file);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string ImagePath(Guid id) => Path.Combine(directory, $"{id:N}.png");

    internal static void WriteAtomic(string destination, Action<FileStream> write)
    {
        var temporary = destination + ".tmp";
        try
        {
            using (var file = File.Create(temporary))
            {
                write(file);
                file.Flush(flushToDisk: true);
            }

            if (File.Exists(destination))
                File.Replace(temporary, destination, destinationBackupFileName: null);
            else
                File.Move(temporary, destination);
        }
        finally
        {
            // A killed process can leave a temporary file. The next write replaces it.
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public void Dispose() => lease.Dispose();
}
