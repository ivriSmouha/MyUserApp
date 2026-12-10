// File: MyUserApp/Converters/PathToBitmapImageConverter.cs
using MyUserApp.Services;
using System.Globalization;
using System.Windows.Data;

namespace MyUserApp.Converters
{
    /// <summary>
    /// A picture path → a <see cref="Thumbnail"/> that loads in the background (R4-M5): use it as an Image's
    /// DataContext and bind Source to Image. The file is never kept open, network paths are never touched (R2-M4).
    /// </summary>
    public class PathToBitmapImageConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string path && !string.IsNullOrEmpty(path) ? new Thumbnail(path) : null;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
