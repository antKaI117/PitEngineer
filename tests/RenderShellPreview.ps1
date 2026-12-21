param(
    [int]$Width = 1320,
    [int]$Height = 810,
    [ValidateSet("radio", "replay", "empty", "settings", "voice", "provider", "diagnostics")]
    [string]$Page = "radio",
    [switch]$Chinese,
    [switch]$LongHistory,
    [switch]$ExpandedDetails,
    [string]$OutputDirectory
)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
$taskRoot = Split-Path $PSScriptRoot -Parent
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $taskRoot ".local-data/ui-preview" }
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null

# Load presentation only: no MainWindow constructor, telemetry, keys, microphone or network.
[xml]$document = Get-Content (Join-Path $taskRoot "src/RaceEngineer.App/MainWindow.xaml") -Raw -Encoding UTF8
$eventAttributes = @("Click", "SelectionChanged", "Checked", "Unchecked", "KeyDown", "KeyUp", "ValueChanged", "SizeChanged",
    "PreviewMouseLeftButtonDown", "PreviewMouseLeftButtonUp", "MouseLeave")
foreach ($element in $document.SelectNodes("//*")) {
    foreach ($attribute in @($element.Attributes)) {
        if (($attribute.LocalName -eq "Class" -and $attribute.NamespaceURI -like "*xaml") -or
            $attribute.LocalName -in $eventAttributes) {
            $element.RemoveAttributeNode($attribute) | Out-Null
        }
    }
    if ($element.LocalName -eq "ResourceDictionary" -and $element.HasAttribute("Source")) {
        $element.SetAttribute("Source", (Join-Path $taskRoot "src/RaceEngineer.App/Themes/Pitwall.xaml"))
    }
}
$reader = [Xml.XmlNodeReader]::new($document)
$shell = [Windows.Markup.XamlReader]::Load($reader)
$reader.Close()
function Control([string]$name) { $shell.FindName($name) }
function Label([string]$name, [string]$text) { (Control $name).Text = $text }
foreach ($pair in @(
    @("LapValue", "12"), @("FuelValue", "41.2 L"), @("LastLapValue", "1:36.183"),
    @("PositionValue", "P4"), @("TrackValue", "DRY"), @("AgeValue", "17 ms")
)) { Label $pair[0] $pair[1] }
Label "ConnectionText" "Preview fixture"
Label "VoiceProgressText" "Ready for your next call"
Label "RadioStatus" "Local voice ready · F9 to speak"
Label "VoiceProgressTiming" ""
Label "QuestionBox" "What pace is the car ahead running?"
(Control "ConnectionDot").Fill = [Windows.Media.Brushes]::DarkGray
(Control "VoiceProgressBar").Value = 0
(Control "LanguageBox").SelectedIndex = 1
(Control "ProviderBox").SelectedIndex = 0
(Control "LocalSttEngineBox").SelectedIndex = 0
(Control "SttLanguageBox").SelectedIndex = 0
(Control "TtsLanguageBox").SelectedIndex = 0
(Control "LocalWhisperModelBox").SelectedIndex = 0
(Control "LocalWhisperBeamSizeBox").SelectedIndex = 0
(Control "CornerReferenceBox").SelectedIndex = 0
if ($Chinese) {
    Label "RadioControlTitle" "車隊無線電"
    Label "RadioControlHint" "按住、說話、放開。"
    Label "RadioHistoryCaption" "與工程師的每一次通話。"
    Label "DriverRadioLabel" "無線電紀錄"
    Label "RadioEmptyTitle" "頻道已清空"
    Label "RadioEmptyHint" "按住 F9，與你的工程師通話。"
    Label "VoiceProgressText" "準備就緒"
    Label "RadioStatus" "本機語音已就緒 · 按住 F9 說話"
    Label "QuestionBox" "前車上一圈的配速和我的差距？"
    (Control "SettingsButton").Content = "⚙  設定"
    (Control "ReportButton").Content = "戰況報告  [F10]"
    (Control "PttButton").Content = "按住說話  [F9]"
    (Control "ClearConversationButton").Content = "清除"
    (Control "SendTextButton").Content = "發送文字"
}
if ($Page -ne "empty") {
    $table = [Data.DataTable]::new()
    foreach ($column in @("Speaker", "Text", "TimeText")) { $table.Columns.Add($column, [string]) | Out-Null }
    $table.Columns.Add("IsDriver", [bool]) | Out-Null
    if ($Chinese) {
        $table.Rows.Add("車手", "前車上一圈的配速和我的差距？", "14:32:08", $true) | Out-Null
        $table.Rows.Add("工程師", "前車上一圈 1:36.050，比你快 0.133 秒。目前差距 2.8 秒。", "14:32:10", $false) | Out-Null
        $table.Rows.Add("車手", "我說的是 P1。", "14:32:19", $true) | Out-Null
        $table.Rows.Add("工程師", "P1 上一圈 1:35.824。", "14:32:21", $false) | Out-Null
    } else {
        $table.Rows.Add("YOU", "What pace is the car ahead running?", "14:32:08", $true) | Out-Null
        $table.Rows.Add("ENGINEER", "Car ahead just did a 1:36.050. That's 0.133 seconds quicker than us. Gap is 2.8 seconds.", "14:32:10", $false) | Out-Null
        $table.Rows.Add("YOU", "I meant P1.", "14:32:19", $true) | Out-Null
        $table.Rows.Add("ENGINEER", "P1's last lap was 1:35.824.", "14:32:21", $false) | Out-Null
    }
    if ($LongHistory) {
        for ($index = 0; $index -lt 80; $index++) {
            $table.Rows.Add("ENGINEER", ("Long radio message for wrapping and scrolling. " * 6), "14:33:00", $false) | Out-Null
        }
    }
    (Control "ConversationHistoryList").ItemsSource = $table.DefaultView
    (Control "HistoryCountText").Text = [string]$table.Rows.Count
}
if ($Page -in @("settings", "voice", "provider", "diagnostics")) {
    (Control "DrivePage").Visibility = "Collapsed"
    (Control "SettingsPage").Visibility = "Visible"
    (Control "SettingsTabs").SelectedIndex = @{ settings=0; voice=1; provider=2; diagnostics=4 }[$Page]
}
if ($Page -eq "replay") {
    (Control "ReplayBar").Visibility = "Visible"
    (Control "ReplayTimeline").Maximum = 5247
    (Control "ReplayTimeline").Value = 1700
    Label "ReplayTimeText" "00:28:20 / 01:27:27"
    Label "ReplayClockText" "Recorded replay · 1x"
    Label "ConnectionText" "Recorded replay · 1x"
}
if ($Height -lt 740) {
    (Control "RadioMotif").Visibility = "Collapsed"
    (Control "RadioControlHint").Visibility = "Collapsed"
}
if ($ExpandedDetails) {
    (Control "LatestDetailsExpander").IsExpanded = $true
    Label "EvidenceText" ("Presentation-only diagnostic fixture. No real provider or microphone was used. " * 20)
}
$content = $shell.Content
$shell.Content = $null
$frame = [Windows.Controls.Border]::new()
$frame.Background = [Windows.Media.BrushConverter]::new().ConvertFromString("#101113")
$frame.Child = $content
$frame.Resources = $shell.Resources
$frame.SetValue([Windows.Controls.TextBlock]::ForegroundProperty, [Windows.Media.Brushes]::White)
$frame.SetValue([Windows.Controls.TextBlock]::FontFamilyProperty, [Windows.Media.FontFamily]::new("Segoe UI"))
$frame.Measure([Windows.Size]::new($Width, $Height))
$frame.Arrange([Windows.Rect]::new(0, 0, $Width, $Height))
$frame.UpdateLayout()
if ($LongHistory) {
    $list = Control "ConversationHistoryList"
    $list.ScrollIntoView($list.Items[$list.Items.Count - 1])
    $frame.UpdateLayout()
    $scroll = $list.Template.FindName("PART_ScrollViewer", $list)
    $scroll.ScrollToEnd()
    $frame.UpdateLayout()
    if ($scroll.VerticalOffset -le 0) { throw "Long radio history did not scroll." }
}
$frame.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Render)
$bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($Width, $Height, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
$bitmap.Render($frame)
$encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
$language = if ($Chinese) { "zh" } else { "en" }
$variant = if ($LongHistory -or $ExpandedDetails) { "-stress" } else { "" }
$path = Join-Path $OutputDirectory "$Page-$Width-$language$variant.png"
$stream = [IO.File]::Create($path)
try { $encoder.Save($stream) } finally { $stream.Dispose() }
$required = if ($Page -eq "replay") { @("PttButton", "ReportButton", "QuestionBox", "ReplayTimeline", "ReplayPauseButton") } elseif ($Page -in @("radio", "empty")) { @("PttButton", "ReportButton", "QuestionBox", "SendTextButton", "SettingsButton") } else { @("CloseSettingsButton", "SettingsTabs") }
foreach ($name in $required) {
    $control = Control $name
    $point = $control.TranslatePoint([Windows.Point]::new(0,0), $frame)
    if ($control.ActualWidth -le 0 -or $control.ActualHeight -le 0 -or $point.X -lt 0 -or $point.Y -lt 0 -or
        $point.X + $control.ActualWidth -gt $Width + 1 -or $point.Y + $control.ActualHeight -gt $Height + 1) {
        throw "$name is clipped or not laid out."
    }
}
"PASS layout: $path (synthetic presentation fixture, not a live race screenshot)"
