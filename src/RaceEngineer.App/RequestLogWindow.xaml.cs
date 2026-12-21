using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using RaceEngineer.Core;

namespace RaceEngineer.App;

public partial class RequestLogWindow : Window
{
    private readonly ModelExchangeTraceStore _store;
    private readonly ObservableCollection<ModelExchangeTrace> _entries = [];
    private readonly bool _english;

    public RequestLogWindow(ModelExchangeTraceStore store, string language)
    {
        InitializeComponent();
        _store = store;
        _english = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        EntriesGrid.ItemsSource = _entries;
        PathText.Text = (_english ? "Local log file: " : "本机 Log 文件：") + store.Path;
        if (!_english)
        {
            Title = "AI 请求 Log";
            HeadingText.Text = "AI 请求 LOG";
            HelpText.Text = "显示安全的请求 DTO 与模型回复；不记录 API Key、Token 或原始音频。";
            TimeColumn.Header = "本地时间";
            RefreshButton.Content = "刷新";
            CopyLogButton.Content = "复制 LOG";
            ClearViewButton.Content = "清除画面";
        }
        Loaded += async (_, _) => await RefreshAsync();
    }

    public void Add(ModelExchangeTrace trace)
    {
        _entries.Insert(0, trace);
        while (_entries.Count > 200) _entries.RemoveAt(_entries.Count - 1);
        EntriesGrid.SelectedItem = trace;
        EntriesGrid.ScrollIntoView(trace);
    }

    private async Task RefreshAsync()
    {
        var selectedTimestamp = (EntriesGrid.SelectedItem as ModelExchangeTrace)?.TimestampUtc;
        var traces = await _store.ReadRecentAsync();
        _entries.Clear();
        foreach (var trace in traces.OrderByDescending(trace => trace.TimestampUtc)) _entries.Add(trace);
        EntriesGrid.SelectedItem = selectedTimestamp is null
            ? _entries.FirstOrDefault()
            : _entries.FirstOrDefault(entry => entry.TimestampUtc == selectedTimestamp) ?? _entries.FirstOrDefault();
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void ClearViewClick(object sender, RoutedEventArgs e)
    {
        _entries.Clear();
        DetailText.Clear();
        CopyLogButton.IsEnabled = false;
        ResetCopyButtonText();
    }

    private void CopyLogClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(DetailText.Text)) return;
        try
        {
            Clipboard.SetText(DetailText.Text);
            CopyLogButton.Content = _english ? "COPIED" : "已复制";
        }
        catch
        {
            CopyLogButton.Content = _english ? "COPY FAILED" : "复制失败";
        }
    }

    private void EntrySelected(object sender, SelectionChangedEventArgs e)
    {
        ResetCopyButtonText();
        if (EntriesGrid.SelectedItem is not ModelExchangeTrace trace)
        {
            DetailText.Clear();
            CopyLogButton.IsEnabled = false;
            return;
        }
        var localTimestamp = trace.TimestampUtc.ToLocalTime();
        DetailText.Text = $"Local time: {localTimestamp:yyyy-MM-dd HH:mm:ss.fff zzz}\nInteraction: {trace.InteractionMode}\nStage: {trace.Stage}\nProvider: {trace.Provider}\nOutcome: {trace.Outcome}\nElapsed: {trace.ElapsedMilliseconds:0.0} ms\n\nREQUEST\n{Pretty(trace.RequestJson)}\n\nRESPONSE / ERROR\n{trace.ResponseText ?? "(none)"}";
        CopyLogButton.IsEnabled = true;
    }

    private void ResetCopyButtonText() => CopyLogButton.Content = _english ? "COPY LOG" : "复制 LOG";

    private static string Pretty(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(document.RootElement, new JsonSerializerOptions { WriteIndented = true });
        }
        catch { return json; }
    }
}
