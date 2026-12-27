using System.Windows;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.App.Views;

public partial class CustomApiWidget : WidgetWindowBase
{
    public string ApiConfigId { get; }

    public CustomApiWidget(string apiConfigId, string title) : base($"api:{apiConfigId}")
    {
        ApiConfigId = apiConfigId;
        InitializeComponent();
        TitleText.Text = title;
    }

    public void UpdateSnapshot(CustomApiSnapshot snapshot)
    {
        TitleText.Text = snapshot.Title;
        UpdatedText.Text = snapshot.UpdatedAtUtc.ToLocalTime().ToString("HH:mm");
        StaleDot.Visibility = snapshot.IsStale ? Visibility.Visible : Visibility.Collapsed;
        StaleDot.ToolTip = string.IsNullOrWhiteSpace(snapshot.LastError)
            ? "当前显示缓存数据"
            : $"拉取失败（显示缓存）：{snapshot.LastError}";
        FieldsList.ItemsSource = snapshot.Values;
    }
}
