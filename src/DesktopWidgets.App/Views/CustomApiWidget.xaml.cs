using System.Windows;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.App.Views;

public partial class CustomApiWidget : WidgetWindowBase
{
    private AppLanguage _language = AppLanguage.ZhCN;
    private CustomApiSnapshot? _lastSnapshot;

    public string ApiConfigId { get; }

    public CustomApiWidget(string apiConfigId, string title) : base($"api:{apiConfigId}")
    {
        ApiConfigId = apiConfigId;
        InitializeComponent();
        TitleText.Text = title;
    }

    public void ApplyLanguage(AppLanguage language)
    {
        _language = language;
        if (_lastSnapshot is not null)
        {
            UpdateSnapshot(_lastSnapshot);
        }
    }

    public void UpdateSnapshot(CustomApiSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        var s = AppStrings.For(_language);
        TitleText.Text = snapshot.Title;
        UpdatedText.Text = snapshot.UpdatedAtUtc.ToLocalTime().ToString("HH:mm");
        StaleDot.Visibility = snapshot.IsStale ? Visibility.Visible : Visibility.Collapsed;
        StaleDot.ToolTip = string.IsNullOrWhiteSpace(snapshot.LastError)
            ? s.ApiStaleTooltip
            : string.Format(s.ApiErrorTooltipFormat, snapshot.LastError);
        FieldsList.ItemsSource = snapshot.Values;
    }
}
