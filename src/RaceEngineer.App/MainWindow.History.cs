using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RaceEngineer.Core;

namespace RaceEngineer.App;

public partial class MainWindow
{
    private async void HistoryClick(object sender, RoutedEventArgs args)
    {
        var list=new ListBox { MinHeight=150,Margin=new Thickness(0,12,0,12) };
        var export=new Button { Content=Stage("匯出","Export"), IsEnabled=false };
        var remove=new Button { Content=Stage("刪除","Delete"), IsEnabled=false, Margin=new Thickness(10,0,0,0) };
        var note=new TextBlock
        {
            Text=Stage("僅可管理已結束的場次。匯出包含車號與匿名車手代號，不包含姓名或 API 密鑰。",
                "Closed sessions only. Exports include car numbers and pseudonymous drivers, not driver names or keys."),
            TextWrapping=TextWrapping.Wrap
        };
        var dialog=new Window
        {
            Owner=this,Title=Stage("賽事歷史","Race history"),Width=590,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground,
            Content=new StackPanel { Margin=new Thickness(18),Children={ note,list,
                new StackPanel { Orientation=Orientation.Horizontal, Children={export,remove} } } }
        };
        list.MaxHeight=360;
        async Task Refresh()
        {
            list.Items.Clear();
            foreach (var entry in await _archives.ListAsync())
                list.Items.Add(new ListBoxItem { Tag=entry, Content=
                    $"{entry.Modified:g}   {entry.Source}   {entry.Id[..8]}   {entry.Bytes/1048576d:0.0} MiB   "+
                    (entry.Busy ? Stage("使用中","In use") : "") });
            if (list.Items.Count==0) list.Items.Add(Stage("尚無紀錄","No recorded sessions"));
        }
        list.SelectionChanged+=(_,_)=>export.IsEnabled=remove.IsEnabled=
            list.SelectedItem is ListBoxItem { Tag: RaceArchive { Busy:false } };
        async void Manage(object source,RoutedEventArgs e)
        {
            if (list.SelectedItem is not ListBoxItem { Tag: RaceArchive archive }) return;
            export.IsEnabled=remove.IsEnabled=list.IsEnabled=false;
            try
            {
                if (source==export)
                {
                    var save=new SaveFileDialog { Filter="SQLite|*.db", FileName=$"{archive.Source}-{archive.Id[..8]}.db" };
                    if (save.ShowDialog(dialog)==true) await _archives.ExportAsync(archive,save.FileName);
                }
                else if (MessageBox.Show(dialog,Stage("永久刪除此場紀錄？","Permanently delete this session?")+
                    $"\n{archive.Source} · {archive.Modified:g} · {archive.Id[..8]}",dialog.Title,
                    MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
                    await _archives.RemoveAsync(archive);
                await Refresh();
            }
            catch (Exception) { note.Text=Stage("操作失敗。請確認檔案未被佔用，並匯出到新檔案。",
                "Operation failed. Check file access and export to a new file."); }
            finally { list.IsEnabled=true; }
        }
        export.Click+=Manage;
        remove.Click+=Manage;
        try { await Refresh(); dialog.ShowDialog(); }
        catch (Exception) { RadioStatus.Text=Stage("無法讀取賽事歷史。","Race history unavailable."); }
    }
}
