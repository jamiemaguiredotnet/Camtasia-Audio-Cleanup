using System.Globalization;
using System.Text;
using System.Windows.Data;

namespace CamtasiaCleanup.App.Services;

/// <summary>
/// Upper-cases text and adds a little tracking (about 0.06 em) for panel headings. WPF text has no letter-spacing, so a
/// hair space (U+200A, roughly a twentieth of an em in Segoe UI) is inserted between letters.
/// </summary>
public sealed class SpacedUpperConverter : IValueConverter
{
    private const char HairSpace = ' ';

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string text = (value?.ToString() ?? "").ToUpper(culture);
        var sb = new StringBuilder(text.Length * 2);
        for (int i = 0; i < text.Length; i++)
        {
            sb.Append(text[i]);
            if (i + 1 < text.Length && text[i] != ' ' && text[i + 1] != ' ') sb.Append(HairSpace);
        }
        return sb.ToString();
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
