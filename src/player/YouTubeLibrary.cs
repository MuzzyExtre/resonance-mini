using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.VisualBasic.FileIO;

sealed class YouTubeTrack
{
    public string Id = "", Title = "", Artist = "", Cover = "";
    public bool IsClip;
}

sealed class YouTubePlaylist
{
    public string Name = "";
    public List<string> Ids = new List<string>();
}

sealed class YouTubeLibrary
{
    public List<YouTubeTrack> Tracks = new List<YouTubeTrack>();
    public List<YouTubePlaylist> Playlists = new List<YouTubePlaylist>();
    const int MaxCsvBytes = 16 * 1024 * 1024;
    const int MaxTracks = 25000;

    static string FilePath { get { return Path.Combine(Library.Home ?? Station.Dir, "youtube-library.json"); } }
    static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = MaxCsvBytes }; }

    public static YouTubeLibrary Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Json().Deserialize<YouTubeLibrary>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new YouTubeLibrary();
        }
        catch (Exception e) { Station.Log("YouTube: медиатека — " + e.GetType().Name); }
        return new YouTubeLibrary();
    }

    public static YouTubeLibrary Import(string source)
    {
        var incoming = new YouTubeLibrary();
        if (string.Equals(Path.GetExtension(source), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            using (ZipArchive archive = ZipFile.OpenRead(source))
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (!entry.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || entry.Length > MaxCsvBytes) continue;
                    bool playlist = entry.FullName.Split('/', '\\').Any(name =>
                        string.Equals(name, "playlists", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "плейлисты", StringComparison.OrdinalIgnoreCase));
                    if (!playlist && !IsSongsFile(entry.Name)) continue;
                    using (Stream input = entry.Open()) incoming.ReadCsv(input, entry.Name, playlist);
                }
        }
        else
        {
            using (FileStream input = File.OpenRead(source))
            {
                if (input.Length > MaxCsvBytes) throw new InvalidDataException("Список YouTube слишком большой.");
                incoming.ReadCsv(input, Path.GetFileName(source), !IsSongsFile(source));
            }
        }
        if (incoming.Tracks.Count == 0) throw new InvalidDataException("В файле не найдено треков YouTube. Выберите экспорт песен или плейлистов.");
        YouTubeLibrary combined = Load();
        combined.Merge(incoming.Tracks, incoming.Playlists);
        combined.Save();
        return combined;
    }

    static bool IsSongsFile(string filename)
    {
        string name = Key(Path.GetFileNameWithoutExtension(filename));
        return name.Contains("music library") || name.Contains("music-library") || name.Contains("фонотек") ||
            name.Contains("песни из") || name.Contains("треки из");
    }

    static string Key(string value) { return (value ?? "").Trim().TrimStart('\ufeff').Replace('_', ' ').ToLowerInvariant(); }

    static int Find(string[] columns, params string[] aliases)
    {
        return Array.FindIndex(columns, name => Array.IndexOf(aliases, Key(name)) >= 0);
    }

    void ReadCsv(Stream input, string name, bool playlist)
    {
        using (var csv = new TextFieldParser(input, Encoding.UTF8, true, true))
        {
            csv.SetDelimiters(",");
            if (csv.EndOfData) return;
            string[] header = csv.ReadFields();
            int id = Find(header, "video id", "videoid", "playlist video id", "id видео", "идентификатор видео");
            if (id < 0 && !csv.EndOfData && header.Any(c => Key(c) == "playlist id"))
            {
                // Некоторые старые exports содержат метаданные плейлиста перед заголовком его треков.
                csv.ReadFields();
                if (csv.EndOfData) return;
                header = csv.ReadFields();
                id = Find(header, "video id", "videoid", "id видео", "идентификатор видео");
            }
            if (id < 0) return;
            int title = Find(header, "song title", "track title", "track name", "video title", "title", "название песни", "название трека", "название видео");
            int artist = Find(header, "artist name", "artist", "исполнитель", "имя исполнителя");
            if (Find(header, "song title", "название песни", "название трека") >= 0) playlist = false;
            var rows = new List<YouTubeTrack>();
            while (!csv.EndOfData && rows.Count < MaxTracks)
            {
                string[] fields;
                try { fields = csv.ReadFields(); }
                catch (MalformedLineException) { continue; }
                string video = Field(fields, id);
                if (!YouTubeMusic.IsVideoId(video)) continue;
                string display = Field(fields, title);
                rows.Add(new YouTubeTrack { Id = video, Title = display.Length == 0 ? video : display, Artist = Field(fields, artist) });
            }
            var lists = new List<YouTubePlaylist>();
            if (playlist && rows.Count > 0)
            {
                string label = Path.GetFileNameWithoutExtension(name);
                foreach (string suffix in new[] { "-videos", " - videos", " videos", "-видео", " видео" })
                    if (label.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { label = label.Substring(0, label.Length - suffix.Length).Trim(); break; }
                lists.Add(new YouTubePlaylist { Name = label, Ids = rows.Select(t => t.Id).ToList() });
            }
            Merge(rows, lists);
        }
    }

    static string Field(string[] values, int index)
    {
        if (values == null || index < 0 || index >= values.Length) return "";
        string text = (values[index] ?? "").Trim();
        return text.Length <= 400 ? text : text.Substring(0, 400);
    }

    void Merge(IEnumerable<YouTubeTrack> tracks, IEnumerable<YouTubePlaylist> lists)
    {
        var known = new Dictionary<string, YouTubeTrack>(StringComparer.Ordinal);
        foreach (YouTubeTrack track in Tracks)
            if (track != null && YouTubeMusic.IsVideoId(track.Id)) known[track.Id] = track;

        foreach (YouTubeTrack track in tracks)
        {
            YouTubeTrack original;
            if (known.TryGetValue(track.Id, out original))
            {
                if (track.Title != track.Id) original.Title = track.Title;
                if (track.Artist.Length > 0) original.Artist = track.Artist;
            }
            else if (Tracks.Count < MaxTracks) { Tracks.Add(track); known.Add(track.Id, track); }
        }
        foreach (YouTubePlaylist playlist in lists)
        {
            if (string.IsNullOrWhiteSpace(playlist.Name)) continue;
            YouTubePlaylist existing = Playlists.Find(list => string.Equals(list.Name, playlist.Name, StringComparison.OrdinalIgnoreCase));
            if (existing == null) { existing = new YouTubePlaylist { Name = playlist.Name }; Playlists.Add(existing); }
            existing.Ids = playlist.Ids.Where(known.ContainsKey).ToList();
        }
    }

    void Save()
    {
        string path = FilePath;
        string fresh = path + "." + Guid.NewGuid().ToString("N") + ".new";
        try
        {
            File.WriteAllText(fresh, Json().Serialize(this), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(fresh, path, null);
            else File.Move(fresh, path);
        }
        finally { if (File.Exists(fresh)) File.Delete(fresh); }
    }
}
