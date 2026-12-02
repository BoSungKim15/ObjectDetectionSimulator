using System.Globalization;
using System.Windows.Data;

namespace ODS.Client.Converters;

/// <summary>
/// 정규화 좌표(0~1)에 ConverterParameter를 곱해 픽셀 좌표로 바꾼다.
/// 라이브 뷰는 1600×900 가상 캔버스를 Viewbox로 확대·축소하므로
/// 창 크기와 관계없이 같은 배율을 쓸 수 있다.
/// </summary>
[ValueConversion(typeof(double), typeof(double))]
public sealed class ScaleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double normalized)
        {
            return 0d;
        }

        double scale = parameter switch
        {
            double d => d,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => 1d,
        };

        return normalized * scale;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
