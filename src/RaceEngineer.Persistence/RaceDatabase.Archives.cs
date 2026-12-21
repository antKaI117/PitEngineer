using RaceEngineer.Core;

namespace RaceEngineer.Persistence;

public sealed partial class RaceDatabase
{
    private bool Busy(string path)
    {
        lock (_gate)
            return _run?.Path==path || _writing==path || _mounted?.Path==path;
    }

    private static readonly string[] Sources=["demo","live","replay"];
    private static bool IsFolder(string path) => Directory.Exists(path) &&
        !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    private static bool IsKey(string key)=>key.Length is 24 or 32 && key.All(char.IsAsciiHexDigit);

    public Task<RaceArchive[]> ListAsync()=>Task.Run(()=>
    {
        List<RaceArchive> items=[];
        foreach (string source in Sources)
        {
            string dir=Path.Combine(_root,source);
            if (!IsFolder(dir)) continue;
            foreach (string folder in Directory.EnumerateDirectories(dir))
            {
                string id=Path.GetFileName(folder);
                if (!IsKey(id) || !IsFolder(folder)) continue;
                var file=new FileInfo(Path.Combine(folder,"race.db"));
                if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                long size=Directory.EnumerateFiles(folder,"race.db*").Sum(x=>new FileInfo(x).Length);
                lock (_archiveGate) items.Add(new(source,id,file.LastWriteTime,size,Busy(file.FullName)));
            }
        }
        return items.OrderByDescending(x=>x.Modified).ToArray();
    });

    private string RequireClosed(RaceArchive item)
    {
        if (!Sources.Contains(item.Source) || !IsKey(item.Id)) throw new InvalidDataException();
        var dir=Path.Combine(_root,item.Source);
        var folder=Path.Combine(dir,item.Id);
        var file=Path.Combine(folder,"race.db");
        if (!IsFolder(dir) || !IsFolder(folder) || !File.Exists(file) ||
            File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) || Busy(file))
            throw new IOException("History is not available.");
        return file;
    }

    public Task ExportAsync(RaceArchive item,string destination)=>Task.Run(()=>
    {
        string path;
        lock (_archiveGate) path=RequireClosed(item);
        if (File.Exists(destination)) throw new IOException("Choose a new file.");
        // Export the committed view, not a copy of an uncheckpointed main file.
        using var source=new Sqlite(new Uri(path).AbsoluteUri+"?mode=ro");
        if (source.UserVersion()!=1) throw new InvalidDataException();
        source.Execute($"VACUUM INTO {Sqlite.Value(Path.GetFullPath(destination))}");
    });

    public Task RemoveAsync(RaceArchive item)=>Task.Run(()=>
    {
        lock (_archiveGate)
        {
            var path=RequireClosed(item);
            if (File.GetLastWriteTime(path)!=item.Modified) throw new IOException("History was modified.");
            // Do not recursively delete a directory. Only remove files owned by this schema.
            using (var source=new Sqlite(path))
                if (source.UserVersion()!=1) throw new InvalidDataException();
            File.Delete(path);
            foreach (string suffix in new[]{"-wal","-shm","-journal"}) File.Delete(path+suffix);
        }
    });
}
