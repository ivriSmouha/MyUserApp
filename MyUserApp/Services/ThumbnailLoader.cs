using SkiaSharp;
using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyUserApp.Services
{
    /// <summary>
    /// Small thumbnails, made off the UI thread (R4-M5): a DICOM picture is rendered once and scaled down to 256 px
    /// wide (instead of a 61 MB full-size bitmap per tile), photos are decoded at that size. Results are cached by file
    /// and its last change time. Network paths from the report file are never opened (R2-M4).
    /// </summary>
    public static class ThumbnailLoader
    {
        public const int Width = 256;
        private static readonly ConcurrentDictionary<string, (DateTime Stamp, ImageSource Image)> Cache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The thumbnail, or null when the picture can't be shown. Never throws.</summary>
        public static Task<ImageSource> LoadAsync(string path) => Task.Run(() => Load(path));

        public static ImageSource Load(string path)
        {
            try
            {
                if (!AppPaths.LocalFileExists(path)) return null;
                var stamp = File.GetLastWriteTimeUtc(path);
                if (Cache.TryGetValue(path, out var hit) && hit.Stamp == stamp) return hit.Image;
                var image = PictureRenderer.IsDicom(path) ? FromDicom(path) : FromPhoto(path);
                if (image != null) Cache[path] = (stamp, image);
                return image;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Thumbnail of {path} not made", ex);
                return null;
            }
        }

        private static ImageSource FromPhoto(string path)
        {
            var bmp = new BitmapImage();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;       // the file is not kept open (it can be deleted)
            bmp.DecodePixelWidth = Width;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        private static ImageSource FromDicom(string path)
        {
            using var full = PictureRenderer.Load(path);
            int h = Math.Max(1, (int)Math.Round((double)full.Height * Width / full.Width));
            using var small = full.Resize(new SKImageInfo(Width, h, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Medium);
            if (small == null) return null;
            var wb = BitmapSource.Create(small.Width, small.Height, 96, 96, PixelFormats.Pbgra32, null,
                                         small.GetPixels(), small.ByteCount, small.RowBytes);
            wb.Freeze();
            return wb;
        }
    }

    /// <summary>A thumbnail that appears when it is ready (bind an Image's Source to <see cref="Image"/>).</summary>
    public sealed class Thumbnail : System.ComponentModel.INotifyPropertyChanged
    {
        private ImageSource _image;
        public ImageSource Image
        {
            get => _image;
            private set { _image = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Image))); }
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        public Thumbnail(string path)
        {
            var dispatcher = Application.Current?.Dispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;
            ThumbnailLoader.LoadAsync(path).ContinueWith(t =>
            {
                var img = t.Result;
                if (img != null) dispatcher.BeginInvoke(new Action(() => Image = img));
            }, TaskScheduler.Default);
        }
    }
}
