using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace DailyTodo
{
    public class QuickNoteWindow : ThemedWindow
    {
        readonly JournalStore journal;
        readonly TextBox editor;
        readonly TextBlock status;
        readonly DispatcherTimer autosave;

        public QuickNoteWindow(Window owner, JournalStore journal) : base(owner, "速记", 380, 340)
        {
            this.journal = journal;
            Body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var surface = new Grid();
            editor = new TextBox
            {
                Text = journal.Data.Draft ?? "",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontSize = 14,
                Padding = new Thickness(12),
                Style = (Style)owner.Resources["InlineEditStyle"],
                VerticalContentAlignment = VerticalAlignment.Top
            };
            AutomationProperties.SetName(editor, "速记内容");
            var hint = new TextBlock
            {
                Text = "随手记下此刻的想法…",
                Foreground = Color("#778277"),
                FontSize = 13,
                Margin = new Thickness(14, 13, 14, 0),
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false
            };
            surface.Children.Add(editor);
            surface.Children.Add(hint);
            Body.Children.Add(surface);

            status = new TextBlock { FontSize = 11, Foreground = Color("#67756C"), Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
            if (!string.IsNullOrEmpty(journal.Error)) { status.Text = journal.Error; status.Foreground = Color("#93665E"); }
            Grid.SetRow(status, 1);
            Body.Children.Add(status);

            var actions = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            actions.ColumnDefinitions.Add(new ColumnDefinition());
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var close = Button("关闭", "关闭速记");
            close.Click += delegate { Close(); };
            var archive = Button("归档为日志", "归档为日志");
            archive.Background = Color("#3F7059");
            archive.Foreground = Brushes.White;
            archive.Margin = new Thickness(8, 0, 0, 0);
            archive.Click += delegate
            {
                if (journal.Archive())
                {
                    editor.Text = "";
                    status.Text = "已归档到历史记录";
                    status.Foreground = Color("#67756C");
                }
                else
                {
                    status.Text = journal.Error ?? "没有可归档的内容";
                    status.Foreground = Color("#93665E");
                }
            };
            Grid.SetColumn(close, 1);
            Grid.SetColumn(archive, 2);
            actions.Children.Add(close);
            actions.Children.Add(archive);
            Grid.SetRow(actions, 2);
            Body.Children.Add(actions);

            Action refresh = delegate
            {
                hint.Visibility = editor.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                archive.IsEnabled = editor.Text.Trim().Length > 0 && !journal.Unreadable;
            };
            editor.TextChanged += delegate { refresh(); autosave.Stop(); autosave.Start(); };
            refresh();

            autosave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            autosave.Tick += delegate
            {
                autosave.Stop();
                journal.Data.Draft = editor.Text;
                if (journal.Save()) status.Text = "草稿自动保存 · 仅保存在本机";
                else { status.Text = journal.Error; status.Foreground = Color("#93665E"); }
            };
            Closing += delegate
            {
                autosave.Stop();
                journal.Data.Draft = editor.Text;
                journal.Save();
            };
            Loaded += delegate { editor.Focus(); editor.CaretIndex = editor.Text.Length; };
        }
    }
}
