using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Rantix
{
    /// <summary>Windows'un medya oturumları (GSMTC): Spotify, tarayıcılar, Apple Music vb.</summary>
    public class MediaService
    {
        GlobalSystemMediaTransportControlsSessionManager mgr;
        GlobalSystemMediaTransportControlsSession cur;
        Dispatcher ui;
        int loadSeq;
        TimeSpan pos, dur;
        DateTimeOffset upd;

        public event Action Changed;
        public event Action TrackChanged;

        public bool HasSession => cur != null;
        public string Title { get; private set; }
        public string Artist { get; private set; }
        public string Album { get; private set; }
        public string SourceApp { get; private set; }
        /// <summary>Oturumun bildirdiği içerik türü: true video, false müzik, null bilinmiyor.</summary>
        public bool? IsVideo { get; private set; }
        public bool IsPlaying { get; private set; }
        public ImageSource Cover { get; private set; }
        public Color? Accent { get; private set; }
        public TimeSpan Duration => dur;

        public TimeSpan Position
        {
            get
            {
                var p = pos;
                if (IsPlaying) p += DateTimeOffset.Now - upd;
                if (p > dur) p = dur;
                if (p < TimeSpan.Zero) p = TimeSpan.Zero;
                return p;
            }
        }

        public async Task InitAsync(Dispatcher d)
        {
            ui = d;
            try
            {
                mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                mgr.CurrentSessionChanged += (s, e) => Post(Bind);
                mgr.SessionsChanged += (s, e) => Post(Bind);
                Bind();
            }
            catch { }
        }

        void Post(Action a) => ui.BeginInvoke(a);

        void Bind()
        {
            GlobalSystemMediaTransportControlsSession s = null;
            try { s = mgr.GetCurrentSession(); } catch { }
            if (ReferenceEquals(s, cur)) return;

            if (cur != null)
            {
                try
                {
                    cur.MediaPropertiesChanged -= OnProps;
                    cur.PlaybackInfoChanged -= OnPlayback;
                    cur.TimelinePropertiesChanged -= OnTimeline;
                }
                catch { }
            }

            cur = s;
            if (cur == null)
            {
                Title = Artist = Album = SourceApp = null; IsVideo = null;
                Cover = null; Accent = null; IsPlaying = false; dur = TimeSpan.Zero;
                Changed?.Invoke();
                return;
            }

            cur.MediaPropertiesChanged += OnProps;
            cur.PlaybackInfoChanged += OnPlayback;
            cur.TimelinePropertiesChanged += OnTimeline;
            try { SourceApp = cur.SourceAppUserModelId; } catch { }
            ReadPlayback();
            ReadTimeline();
            Changed?.Invoke();
            _ = LoadProps();
        }

        void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs a) =>
            Post(() => { if (ReferenceEquals(s, cur)) _ = LoadProps(); });

        void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs a) =>
            Post(() => { if (ReferenceEquals(s, cur)) { ReadPlayback(); ReadTimeline(); Changed?.Invoke(); } });

        void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs a) =>
            Post(() => { if (ReferenceEquals(s, cur)) { ReadTimeline(); Changed?.Invoke(); } });

        void ReadPlayback()
        {
            try { IsPlaying = cur.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
            catch { IsPlaying = false; }
        }

        void ReadTimeline()
        {
            try
            {
                var t = cur.GetTimelineProperties();
                pos = t.Position - t.StartTime;
                dur = t.EndTime - t.StartTime;
                upd = t.LastUpdatedTime.Year < 2000 ? DateTimeOffset.Now : t.LastUpdatedTime;
            }
            catch { dur = TimeSpan.Zero; }
        }

        async Task LoadProps()
        {
            var s = cur;
            if (s == null) return;
            int seq = ++loadSeq;
            try
            {
                var p = await s.TryGetMediaPropertiesAsync();
                if (seq != loadSeq || p == null) return;
                bool trackChanged = p.Title != Title || p.Artist != Artist;
                Title = p.Title; Artist = p.Artist; Album = p.AlbumTitle;
                try
                {
                    var pt = p.PlaybackType;
                    IsVideo = pt == Windows.Media.MediaPlaybackType.Video ? true : pt == Windows.Media.MediaPlaybackType.Music ? false : null;
                }
                catch { IsVideo = null; }

                ImageSource img = null; Color? acc = null;
                if (p.Thumbnail != null)
                {
                    var bytes = await ReadThumb(p.Thumbnail);
                    if (bytes != null && bytes.Length > 0)
                    {
                        img = Decode(bytes, 256);
                        acc = AverageColor(bytes);
                    }
                }
                if (seq != loadSeq) return;
                Cover = img; Accent = acc;
                Changed?.Invoke();
                if (trackChanged && !string.IsNullOrEmpty(Title)) TrackChanged?.Invoke();
            }
            catch { }
        }

        static async Task<byte[]> ReadThumb(IRandomAccessStreamReference r)
        {
            try
            {
                using var ras = await r.OpenReadAsync();
                using var st = ras.AsStreamForRead();
                using var ms = new MemoryStream();
                await st.CopyToAsync(ms);
                return ms.ToArray();
            }
            catch { return null; }
        }

        static BitmapImage Decode(byte[] bytes, int width)
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = new MemoryStream(bytes);
                bi.DecodePixelWidth = width;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        /// <summary>Kapaktan canlı bir vurgu rengi çıkarır (ekolayzer çubukları vb. için).</summary>
        static Color? AverageColor(byte[] bytes)
        {
            try
            {
                var small = Decode(bytes, 12);
                if (small == null) return null;
                var conv = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                var px = new byte[w * h * 4];
                conv.CopyPixels(px, w * 4, 0);
                double r = 0, g = 0, b = 0, wsum = 0;
                for (int i = 0; i < px.Length; i += 4)
                {
                    double B = px[i], G = px[i + 1], R = px[i + 2];
                    double max = Math.Max(R, Math.Max(G, B)), min = Math.Min(R, Math.Min(G, B));
                    double weight = 0.15 + (max - min) / 255.0 * (max / 255.0); // doygun pikseller ağır basar
                    r += R * weight; g += G * weight; b += B * weight; wsum += weight;
                }
                r /= wsum; g /= wsum; b /= wsum;
                double m = Math.Max(r, Math.Max(g, b));
                if (m < 1) return Color.FromRgb(200, 200, 200);
                double k = 235 / m; // parlaklığı yükselt, siyah çentik üstünde okunur olsun
                return Color.FromRgb((byte)Math.Min(255, r * k), (byte)Math.Min(255, g * k), (byte)Math.Min(255, b * k));
            }
            catch { return null; }
        }

        public async void PlayPause() { try { if (cur != null) await cur.TryTogglePlayPauseAsync(); } catch { } }
        public async void Next() { try { if (cur != null) await cur.TrySkipNextAsync(); } catch { } }
        public async void Previous() { try { if (cur != null) await cur.TrySkipPreviousAsync(); } catch { } }
        public async void Seek(TimeSpan t) { try { if (cur != null) await cur.TryChangePlaybackPositionAsync(t.Ticks); } catch { } }
    }
}
