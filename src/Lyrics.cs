using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TaskbarLyrics
{
    sealed class Track
    {
        public readonly string Title, Artist, Album, Key;
        public double Duration;

        public Track(string title, string artist, string album)
        {
            Title = (title ?? "").Trim();
            Artist = (artist ?? "").Trim();
            Album = (album ?? "").Trim();
            Key = KeyFor(Title + "\n" + Artist + "\n" + Album);
        }

        static string KeyFor(string metadata)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(metadata))).Replace("-", "");
        }
    }

    sealed class Lyrics
    {
        sealed class Line
        {
            public double Time;
            public string Text;
            public string MatchText;
        }

        static readonly Regex Timestamp = new Regex(@"\G\s*\[(\d+):(\d{2})(?:[.:](\d{1,3}))?\]");
        static readonly Regex Offset = new Regex(@"(?im)^\s*\[offset:\s*([+-]?\d+)\s*\]");
        static readonly Regex WordTimestamp = new Regex(@"<\d+:\d{2}(?:[.:]\d{1,3})?>");
        static readonly Regex LyricSeparators = new Regex(@"[^\p{L}\p{N}]+");
        readonly Line[] lines;

        Lyrics(Line[] lines) { this.lines = lines; }

        public static Lyrics Parse(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) return null;
            var entries = new List<Line>();
            int milliseconds;
            var offset = Offset.Match(input);
            if (!int.TryParse(offset.Groups[1].Value, out milliseconds)) milliseconds = 0;

            foreach (var row in input.TrimStart('\uFEFF').Split('\n'))
            {
                var times = new List<double>();
                int end = 0;
                for (var stamp = Timestamp.Match(row); stamp.Success; stamp = stamp.NextMatch())
                {
                    end = stamp.Index + stamp.Length;
                    double minutes, seconds, fraction;
                    if (!double.TryParse(stamp.Groups[1].Value, out minutes) ||
                        !double.TryParse(stamp.Groups[2].Value, out seconds) || seconds >= 60) continue;
                    var digits = stamp.Groups[3].Value;
                    if (!double.TryParse("0." + digits, NumberStyles.Float, CultureInfo.InvariantCulture, out fraction))
                        fraction = 0;
                    times.Add(Math.Max(0, minutes * 60 + seconds + fraction - milliseconds / 1000.0));
                }
                var words = WordTimestamp.Replace(row.Substring(end).Trim(), "");
                var matchText = LyricSeparators.Replace(words.ToLowerInvariant(), "");
                foreach (var time in times) entries.Add(new Line { Time = time, Text = words, MatchText = matchText });
            }

            var sorted = entries.OrderBy(line => line.Time).GroupBy(line => line.Time)
                .Select(group => group.FirstOrDefault(line => line.Text.Length > 0) ?? group.First()).ToArray();
            return sorted.Any(line => line.Text.Length > 0) ? new Lyrics(sorted) : null;
        }

        public string At(double seconds)
        {
            string next;
            return At(seconds, out next);
        }

        public string At(double seconds, out string next, bool bridgeShortGaps = false)
        {
            int low = 0, high = lines.Length;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (lines[middle].Time <= seconds) low = middle + 1;
                else high = middle;
            }
            next = low < lines.Length ? lines[low].Text : "";
            if (bridgeShortGaps && low > 0 && low < lines.Length && lines[low - 1].Text.Length == 0)
            {
                int previous = low - 2, upcoming = low;
                while (previous >= 0 && lines[previous].Text.Length == 0) previous--;
                while (upcoming < lines.Length && lines[upcoming].Text.Length == 0) upcoming++;
                if (previous >= 0 && upcoming < lines.Length && lines[upcoming].Time - lines[previous + 1].Time <= 8)
                {
                    next = lines[upcoming].Text;
                    return lines[previous].Text;
                }
            }
            return low == 0 ? "" : lines[low - 1].Text;
        }

        public bool AgreesWith(Lyrics other)
        {
            var first = lines.Where(line => line.MatchText.Length > 0).ToArray();
            var second = other.lines.Where(line => line.MatchText.Length > 0).ToArray();
            int i = 0, j = 0, matched = 0;
            while (i < first.Length && j < second.Length)
            {
                var difference = first[i].Time - second[j].Time;
                if (Math.Abs(difference) <= 1.0 && first[i].MatchText == second[j].MatchText)
                {
                    matched++;
                    i++;
                    j++;
                }
                else if (difference < 0) i++;
                else j++;
            }
            return matched >= 5 && matched >= Math.Max(first.Length, second.Length) * 0.85;
        }
    }

    sealed class LyricResult
    {
        public int id { get; set; }
        public string trackName { get; set; }
        public string artistName { get; set; }
        public string albumName { get; set; }
        public double duration { get; set; }
        public string syncedLyrics { get; set; }

        public string Label
        {
            get { return trackName + " · " + artistName + " · " + albumName + " · " +
                TimeSpan.FromSeconds(Math.Min(86400, Math.Max(0, duration))).ToString(@"m\:ss"); }
        }
    }

    sealed class LyricService : IDisposable
    {
        static readonly Regex NonWord = new Regex(@"[^\p{L}\p{N}]+");
        static readonly Regex AlbumEdition = new Regex(
            @"\s*[\[(]\s*(?:(?:japan(?:ese)?(?: tour)?|tour|deluxe|expanded|special)\s+(?:edition|version)|deluxe|expanded)\s*[\])]\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex ArtistSeparator = new Regex(
            @"[,;]|\s+(?:feat(?:uring)?\.?|ft\.?|with|&|×|x)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

        public LyricService()
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TaskbarLyrics/" + typeof(LyricService).Assembly.GetName().Version.ToString(3));
        }

        public async Task<LyricResult> FindAsync(Track track, CancellationToken cancel)
        {
            using (var exactLookup = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                exactLookup.CancelAfter(TimeSpan.FromSeconds(3.5));
                try
                {
                    var exact = await ExactAsync(track, exactLookup.Token);
                    var selected = exact == null ? null : Choose(track, new[] { exact });
                    if (selected != null) return selected;
                }
                catch (OperationCanceledException)
                {
                    // A slow exact lookup must not prevent the standard search fallback.
                    cancel.ThrowIfCancellationRequested();
                }
            }
            return Choose(track, await SearchAsync(track, cancel));
        }

        public async Task<LyricResult> ExactAsync(Track track, CancellationToken cancel)
        {
            if (track.Duration <= 0) return null;
            var query = "/api/get-cached?track_name=" + Uri.EscapeDataString(track.Title) +
                "&artist_name=" + Uri.EscapeDataString(track.Artist) + "&album_name=" + Uri.EscapeDataString(track.Album) +
                "&duration=" + Math.Round(track.Duration).ToString(CultureInfo.InvariantCulture);
            var data = await GetAsync(query, cancel);
            return data == null ? null : new JavaScriptSerializer().Deserialize<LyricResult>(data);
        }

        public async Task<LyricResult[]> SearchAsync(Track track, CancellationToken cancel)
        {
            var results = await SearchQueryAsync("/api/search?track_name=" + Uri.EscapeDataString(track.Title) +
                "&artist_name=" + Uri.EscapeDataString(track.Artist), cancel);
            if (Choose(track, results) == null)
            {
                try
                {
                    var more = await SearchQueryAsync("/api/search?q=" + Uri.EscapeDataString(track.Title), cancel);
                    results = results.Concat(more).GroupBy(result => result.id).Select(group => group.First()).ToArray();
                }
                catch (OperationCanceledException)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (results.Length == 0) throw;
                }
                catch (HttpRequestException)
                {
                    if (results.Length == 0) throw;
                }
            }
            return results.OrderByDescending(result => MatchScore(track, result)).Take(20).ToArray();
        }

        async Task<LyricResult[]> SearchQueryAsync(string query, CancellationToken cancel)
        {
            var data = await GetAsync(query, cancel);
            return data == null ? new LyricResult[0] : new JavaScriptSerializer().Deserialize<LyricResult[]>(data)
                .Where(result => result != null && Lyrics.Parse(result.syncedLyrics) != null).ToArray();
        }

        public static LyricResult Choose(Track track, IEnumerable<LyricResult> results)
        {
            var ranked = results.Where(result => result != null && Key(result.trackName) == Key(track.Title) &&
                ArtistScore(track.Artist, result.artistName) > 0 &&
                (track.Duration <= 0 || (result.duration > 0 && Math.Abs(track.Duration - result.duration) <= 3)))
                .Select(result => new { Result = result, Timed = Lyrics.Parse(result.syncedLyrics), Score = MatchScore(track, result) })
                .Where(candidate => candidate.Timed != null).OrderByDescending(candidate => candidate.Score).ToArray();
            if (ranked.Length == 0) return null;
            var first = ranked[0];
            if (track.Duration <= 0 && AlbumScore(track.Album, first.Result.albumName) != 10)
                return null;
            var leaders = ranked.TakeWhile(candidate => first.Score - candidate.Score < 0.25).ToArray();
            if (leaders.All(candidate => candidate.Result.syncedLyrics == first.Result.syncedLyrics ||
                candidate.Timed.AgreesWith(first.Timed))) return first.Result;

            // Different database records often carry the same timing. Use agreement across releases to break a tie.
            var votes = leaders.Select(candidate => new {
                Candidate = candidate,
                Releases = ranked.Where(other => other.Result.syncedLyrics == candidate.Result.syncedLyrics ||
                    other.Timed.AgreesWith(candidate.Timed)).Select(other => Key(other.Result.albumName))
                    .Where(album => album.Length > 0).Distinct().Count()
            }).OrderByDescending(vote => vote.Releases).ToArray();
            var winner = votes[0];
            return winner.Releases >= 3 && votes.All(vote => vote.Releases <= winner.Releases - 2 ||
                vote.Candidate.Result.syncedLyrics == winner.Candidate.Result.syncedLyrics ||
                vote.Candidate.Timed.AgreesWith(winner.Candidate.Timed)) ? winner.Candidate.Result : null;
        }

        static double MatchScore(Track track, LyricResult result)
        {
            return (Key(track.Title) == Key(result.trackName) ? 40 : 0) +
                ArtistScore(track.Artist, result.artistName) +
                AlbumScore(track.Album, result.albumName) +
                (track.Duration > 0 && result.duration > 0 ? Math.Max(-20, 5 - Math.Abs(track.Duration - result.duration)) : 0);
        }

        static int ArtistScore(string expected, string actual)
        {
            var exact = Key(expected);
            if (exact.Length == 0) return 0;
            if (exact == Key(actual)) return 30;
            var primary = Key(ArtistSeparator.Split(expected ?? "", 2)[0]);
            return primary.Length > 0 && primary == Key(ArtistSeparator.Split(actual ?? "", 2)[0]) ? 26 : 0;
        }

        static int AlbumScore(string expected, string actual)
        {
            if (String.IsNullOrWhiteSpace(expected) || String.IsNullOrWhiteSpace(actual)) return 0;
            if (Key(expected) == Key(actual)) return 10;
            var baseAlbum = Key(AlbumEdition.Replace(expected, ""));
            return baseAlbum.Length > 0 && baseAlbum == Key(AlbumEdition.Replace(actual, "")) ? 6 : 0;
        }

        static string Key(string value) { return NonWord.Replace((value ?? "").ToLowerInvariant(), ""); }

        async Task<string> GetAsync(string path, CancellationToken cancel)
        {
            using (var response = await http.GetAsync("https://lrclib.net" + path, cancel))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync();
            }
        }

        public void Dispose() { http.Dispose(); }
    }

    enum SideMode { Edge, Inside, Hover }

    sealed class Settings
    {
        public const int DefaultWidth = 256;
        public const int DefaultInset = 158;
        public int PlayerOffset { get; set; }
        public int Width { get; set; }
        public int Inset { get; set; }
        public bool Left { get; set; }
        public bool AutoVertical { get; set; }
        public SideMode SideDisplay { get; set; }
        public bool FromTop { get; set; }
        public int VerticalInset { get; set; }
        public int VerticalHeight { get; set; }
        public bool Offline { get; set; }
        public int? TextColor { get; set; }
        public Dictionary<string, int> TrackOffsets { get; set; }

        public Settings()
        {
            Width = DefaultWidth;
            Inset = DefaultInset;
            Left = true;
            AutoVertical = true;
            VerticalInset = 300;
            VerticalHeight = 220;
            TrackOffsets = new Dictionary<string, int>();
        }
    }

    sealed class LocalStore
    {
        public readonly Settings Settings;
        readonly string directory, settingsPath;
        readonly JavaScriptSerializer json = new JavaScriptSerializer();

        public LocalStore(string directory)
        {
            this.directory = directory;
            settingsPath = Path.Combine(directory, "settings.json");
            try
            {
                Settings = File.Exists(settingsPath) ? json.Deserialize<Settings>(File.ReadAllText(settingsPath)) : null;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            Settings = Settings ?? new Settings();
            if (!Settings.Left && Settings.Width == 320 && Settings.Inset == 218)
            {
                Settings.Left = true;
                Settings.Width = TaskbarLyrics.Settings.DefaultWidth;
                Settings.Inset = TaskbarLyrics.Settings.DefaultInset;
            }
            Settings.TrackOffsets = Settings.TrackOffsets ?? new Dictionary<string, int>();
            Settings.Width = Math.Max(140, Math.Min(650, Settings.Width));
            Settings.Inset = Math.Max(0, Math.Min(800, Settings.Inset));
            Settings.VerticalHeight = Math.Max(60, Math.Min(650, Settings.VerticalHeight));
            Settings.VerticalInset = Math.Max(0, Math.Min(4000, Settings.VerticalInset));
            if (!Enum.IsDefined(typeof(SideMode), Settings.SideDisplay)) Settings.SideDisplay = SideMode.Edge;
            Settings.PlayerOffset = ClampOffset(Settings.PlayerOffset);
            if (Settings.TextColor < 0 || Settings.TextColor > 0xFFFFFF) Settings.TextColor = null;
        }

        public int TrackOffset(Track track)
        {
            int offset;
            return track != null && Settings.TrackOffsets.TryGetValue(track.Key, out offset) ? ClampOffset(offset) : 0;
        }

        public void Save() { Write(settingsPath, json.Serialize(Settings)); }
        public static int ClampOffset(int value) { return Math.Max(-30000, Math.Min(30000, value)); }

        string PathFor(Track track) { return Path.Combine(directory, "lyrics", track.Key + ".lrc"); }

        public Lyrics ReadLyrics(Track track)
        {
            var file = PathFor(track);
            try { return File.Exists(file) ? Lyrics.Parse(File.ReadAllText(file)) : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        public void SaveLyrics(Track track, string raw) { Write(PathFor(track), raw); }

        static void Write(string path, string contents)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temporary = path + ".tmp";
            try
            {
                File.WriteAllText(temporary, contents, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
