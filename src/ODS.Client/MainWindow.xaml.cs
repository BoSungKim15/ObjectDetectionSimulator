using System.Collections.Specialized;
using System.Windows;

namespace ODS.Client;

/// <summary>
/// 코드 비하인드에는 View 전용 동작(로그 자동 스크롤)만 둔다.
/// 데이터와 명령은 모두 MainViewModel 바인딩으로 처리한다.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        ((INotifyCollectionChanged)LogList.Items).CollectionChanged += OnLogItemsChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as IDisposable)?.Dispose();
        base.OnClosed(e);
    }

    private void OnLogItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && LogList.Items.Count > 0)
        {
            LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
        }
    }
}
