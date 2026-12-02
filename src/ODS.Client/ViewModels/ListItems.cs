using CommunityToolkit.Mvvm.ComponentModel;

namespace ODS.Client.ViewModels;

/// <summary>제어 패널의 클래스 필터 체크박스 한 개.</summary>
public sealed partial class ClassFilterItem : ObservableObject
{
    [ObservableProperty]
    private bool _isEnabled;

    public ClassFilterItem(string name, bool isEnabled)
    {
        Name = name;
        IsEnabled = isEnabled;
    }

    public string Name { get; }
}

/// <summary>통계 패널의 클래스별 누적 수 (고유 trackId 기준).</summary>
public sealed partial class ClassCountItem : ObservableObject
{
    [ObservableProperty]
    private int _count;

    public ClassCountItem(string name)
    {
        Name = name;
    }

    public string Name { get; }
}
