using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace RaceEngineer.App;

public partial class MainWindow
{
    private bool _updatingRadioHotkeys;

    private string ReplaceRadioKeyHints(string text) => Regex.Replace(text, @"\bF(?:10|9)\b", match =>
        RadioHotkeys.Label(match.Value == "F9" ? _settings.PttVirtualKey : _settings.ReportVirtualKey));

    private void PopulateRadioHotkeys()
    {
        _updatingRadioHotkeys = true;
        try
        {
            PttHotkeyBox.ItemsSource = RadioHotkeys.Options;
            ReportHotkeyBox.ItemsSource = RadioHotkeys.Options;
            PttHotkeyBox.SelectedValue = _settings.PttVirtualKey;
            ReportHotkeyBox.SelectedValue = _settings.ReportVirtualKey;
        }
        finally { _updatingRadioHotkeys = false; }
    }

    private void RadioHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingRadioHotkeys || !IsLoaded || PttHotkeyBox.SelectedValue is not int ptt ||
            ReportHotkeyBox.SelectedValue is not int report) return;
        ApplyRadioHotkeys(ptt, report);
    }

    private void ResetRadioHotkeysClick(object sender, RoutedEventArgs e) => ApplyRadioHotkeys(0x78, 0x79);

    private void ApplyRadioHotkeys(int ptt, int report)
    {
        if (_driverInteractions.IsPttDown || _pttHook?.IsDown == true || _reportHook?.IsDown == true)
        {
            RadioHotkeysStatus.Text = IsEnglishUi ? "Release the radio keys before changing them." : "请先松开无线电按键，再修改绑定。";
            PopulateRadioHotkeys();
            return;
        }
        if (!RadioHotkeys.IsValidPair(ptt, report))
        {
            RadioHotkeysStatus.Text = IsEnglishUi ? "PTT and report must use different supported keys." : "语音和报告必须使用不同的有效按键。";
            PopulateRadioHotkeys();
            return;
        }
        _settings.PttVirtualKey = ptt;
        _settings.ReportVirtualKey = report;
        if (_pttHook is not null) _pttHook.VirtualKey = ptt;
        if (_reportHook is not null) _reportHook.VirtualKey = report;
        _settingsStore.Save(_settings);
        PopulateRadioHotkeys();
        ApplyLanguage();
        RadioHotkeysStatus.Text = IsEnglishUi ? "Saved and applied." : "已保存并立即生效。";
    }
}
